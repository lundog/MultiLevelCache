using Dapper;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace MultiLevelCaching.Sql
{
    public class SqlL2CacheProvider : IL2CacheProvider
    {
        protected string Schema { get; }
        protected string Table { get; }
        protected string TableType { get; }

        private const string DefaultSchema = "dbo";
        private const string DefaultTable = "CacheItems";
        private const string DefaultTableType = "CacheItemsTable";
        private const int ExpiredItemsDeletionBatchSize = 1000;

        private readonly Func<IDbConnection> _dbFactory;
        private readonly TimeSpan? _expiredItemsDeletionInterval;
        private readonly ILogger<SqlL2CacheProvider> _logger;
        private long _nextExpiredItemsDeletionTicks;
        private readonly string _setItemSql;
        private readonly string _tableName;
        private readonly string _tableTypeName;

        public SqlL2CacheProvider(
            SqlCacheSettings settings,
            ILogger<SqlL2CacheProvider> logger = null)
        {
            if (settings is null)
            {
                throw new ArgumentNullException(nameof(settings));
            }
            if (settings.ExpiredItemsDeletionInterval <= TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(settings.ExpiredItemsDeletionInterval), $"{nameof(settings.ExpiredItemsDeletionInterval)} must be greater than zero, or null to turn the deletion off.");
            }

            _expiredItemsDeletionInterval = settings.ExpiredItemsDeletionInterval;
            _logger = logger;

            _dbFactory = settings.DbFactory ?? throw new ArgumentException($"{nameof(settings.DbFactory)} is required.", nameof(settings.DbFactory));
            Schema = string.IsNullOrEmpty(settings.Schema) ? DefaultSchema : settings.Schema;
            Table = string.IsNullOrEmpty(settings.Table) ? DefaultTable : settings.Table;
            TableType = string.IsNullOrEmpty(settings.TableType) ? DefaultTableType : settings.TableType;

            _tableName = $"{QuoteName(Schema)}.{QuoteName(Table)}";
            _tableTypeName = $"{QuoteName(Schema)}.{QuoteName(TableType)}";

            // Sets the item in @Key, @Value and @Expiration. The item is updated if it exists, and inserted if not.
            // The locks on the insert make a second connection that is inserting the same key wait, so that it
            // finds the row and inserts nothing instead of failing on the primary key. It then updates the row.
            _setItemSql = $@"
UPDATE {_tableName}
SET [Value] = @Value, [Expiration] = @Expiration
WHERE [Key] = @Key;

IF @@ROWCOUNT = 0
BEGIN
	INSERT {_tableName} ([Key], [Value], [Expiration])
	SELECT @Key, @Value, @Expiration
	WHERE NOT EXISTS (SELECT 1 FROM {_tableName} WITH (UPDLOCK, HOLDLOCK) WHERE [Key] = @Key);

	IF @@ROWCOUNT = 0
	BEGIN
		UPDATE {_tableName}
		SET [Value] = @Value, [Expiration] = @Expiration
		WHERE [Key] = @Key;
	END
END
";
        }

        public async Task<byte[]> Get(string key)
        {
            DeleteExpiredItemsIfDue();

            using (var db = Db())
            {
                return await db.QueryFirstOrDefaultAsync<byte[]>($@"
SELECT
	[Value]
FROM {_tableName}
WHERE [Key] = @Key
	AND [Expiration] > GETUTCDATE()
",
                    new { Key = key }
                ).ConfigureAwait(false);
            }
        }

        public async Task<IList<byte[]>> Get(IEnumerable<string> keys)
        {
            DeleteExpiredItemsIfDue();

            var keysList = keys.AsList();
            if (keysList.Count == 0)
            {
                return Array.Empty<byte[]>();
            }

            // A key may only be passed once, or the join would return its row more than once.
            var rows = keysList.Distinct().Select(key => new CacheItemsDataRow
            {
                Key = key
            });

            using (var db = Db())
            using (var itemsTable = ToCacheItemsTable(rows))
            {
                var values = (await db.QueryAsync<CacheItemsDataRow>($@"
SELECT
	C.[Key],
	C.[Value]
FROM {_tableName} C
    JOIN @Items I ON C.[Key] = I.[Key]
WHERE C.[Expiration] > GETUTCDATE()
",
                    new { Items = ToCacheItemsTableParameter(itemsTable) }
                ).ConfigureAwait(false)).ToDictionary(e => e.Key, e => e.Value);

                return keysList
                    .Select(key => values.TryGetValue(key, out var value) ? value : null)
                    .ToList();
            }
        }

        public async Task Remove(string key)
        {
            DeleteExpiredItemsIfDue();

            using (var db = Db())
            {
                await db.ExecuteAsync(
                    $"DELETE {_tableName} WHERE [Key] = @Key",
                    new { Key = key }
                ).ConfigureAwait(false);
            }
        }

        public async Task Remove(IEnumerable<string> keys)
        {
            DeleteExpiredItemsIfDue();

            var rows = keys.Distinct().Select(key => new CacheItemsDataRow
            {
                Key = key
            });

            using (var db = Db())
            using (var itemsTable = ToCacheItemsTable(rows))
            {
                // Each key is removed by its own statement, for the same reason that each item is set by its own.
                await db.ExecuteAsync($@"
SET NOCOUNT ON;

DECLARE @Key nvarchar(4000);

DECLARE ItemsCursor CURSOR LOCAL FAST_FORWARD FOR
	SELECT [Key] FROM @Items;

OPEN ItemsCursor;
FETCH NEXT FROM ItemsCursor INTO @Key;

WHILE @@FETCH_STATUS = 0
BEGIN
	DELETE {_tableName} WHERE [Key] = @Key;

	FETCH NEXT FROM ItemsCursor INTO @Key;
END

CLOSE ItemsCursor;
DEALLOCATE ItemsCursor;
",
                    new { Items = ToCacheItemsTableParameter(itemsTable) }
                ).ConfigureAwait(false);
            }
        }

        public async Task Set(string key, byte[] value, TimeSpan duration)
        {
            DeleteExpiredItemsIfDue();

            var expiration = ToExpiration(duration);

            using (var db = Db())
            {
                await db.ExecuteAsync(
                    _setItemSql,
                    new { Key = key, Value = value, Expiration = expiration }
                ).ConfigureAwait(false);
            }
        }

        public async Task Set(IEnumerable<KeyValuePair<string, byte[]>> values, TimeSpan duration)
        {
            DeleteExpiredItemsIfDue();

            var expiration = ToExpiration(duration);

            // The last value for a key wins.
            var rowsByKey = new Dictionary<string, CacheItemsDataRow>();
            foreach (var valuePair in values)
            {
                rowsByKey[valuePair.Key] = new CacheItemsDataRow
                {
                    Key = valuePair.Key,
                    Value = valuePair.Value,
                    Expiration = expiration
                };
            }
            if (rowsByKey.Count == 0)
            {
                return;
            }

            using (var db = Db())
            using (var itemsTable = ToCacheItemsTable(rowsByKey.Values))
            {
                // Each item is set by its own statement, so that no statement holds locks on more than one key.
                // One statement that sets many keys can deadlock with another that locks some of the same keys
                // in a different order.
                await db.ExecuteAsync($@"
SET NOCOUNT ON;

DECLARE @Key nvarchar(4000), @Value varbinary(max), @Expiration datetime2(7);

DECLARE ItemsCursor CURSOR LOCAL FAST_FORWARD FOR
	SELECT [Key], [Value], [Expiration] FROM @Items;

OPEN ItemsCursor;
FETCH NEXT FROM ItemsCursor INTO @Key, @Value, @Expiration;

WHILE @@FETCH_STATUS = 0
BEGIN
{_setItemSql}
	FETCH NEXT FROM ItemsCursor INTO @Key, @Value, @Expiration;
END

CLOSE ItemsCursor;
DEALLOCATE ItemsCursor;
",
                    new { Items = ToCacheItemsTableParameter(itemsTable) }
                ).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Deletes the items that have expired. This runs automatically unless
        /// <see cref="SqlCacheSettings.ExpiredItemsDeletionInterval"/> is null.
        /// </summary>
        /// <returns>The number of items that were deleted.</returns>
        public async Task<int> DeleteExpiredItems()
        {
            int deletedTotal = 0;

            using (var db = Db())
            {
                // Deleted in batches, so that no statement holds a large number of locks.
                int deleted;
                do
                {
                    deleted = await db.ExecuteAsync(
                        $"DELETE TOP (@BatchSize) FROM {_tableName} WHERE [Expiration] < GETUTCDATE()",
                        new { BatchSize = ExpiredItemsDeletionBatchSize }
                    ).ConfigureAwait(false);
                    deletedTotal += deleted;
                }
                while (deleted == ExpiredItemsDeletionBatchSize);
            }

            return deletedTotal;
        }

        private void DeleteExpiredItemsIfDue()
        {
            if (!_expiredItemsDeletionInterval.HasValue)
            {
                return;
            }

            // The first operation is due straight away. After that, only one caller per interval gets past here.
            var nowTicks = DateTime.UtcNow.Ticks;
            var nextTicks = Interlocked.Read(ref _nextExpiredItemsDeletionTicks);
            if (nowTicks < nextTicks
                || Interlocked.CompareExchange(ref _nextExpiredItemsDeletionTicks, nowTicks + _expiredItemsDeletionInterval.Value.Ticks, nextTicks) != nextTicks)
            {
                return;
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    var deleted = await DeleteExpiredItems().ConfigureAwait(false);
                    _logger?.LogDebug("Deleted {Count} expired items from the SQL cache table.", deleted);
                }
                catch (Exception ex)
                {
                    _logger?.LogError(ex, "An error occurred while deleting expired items from the SQL cache table.");
                }
            });
        }

        private IDbConnection Db()
            => _dbFactory();

        private static DataTable ToCacheItemsTable(IEnumerable<CacheItemsDataRow> rows)
        {
            var table = new DataTable();

            table.Columns.Add(new DataColumn("Key", typeof(string)) { AllowDBNull = false });
            table.Columns.Add(new DataColumn("Value", typeof(byte[])));
            table.Columns.Add(new DataColumn("Expiration", typeof(DateTime)));
            
            foreach (var row in rows)
            {
                table.Rows.Add(row.Key, row.Value, row.Expiration);
            }

            return table;
        }

        private SqlMapper.ICustomQueryParameter ToCacheItemsTableParameter(DataTable table)
            => table.AsTableValuedParameter(_tableTypeName);

        /// <summary>
        /// Delimits a schema, table or type name, so that it can't be read as anything else in the SQL text.
        /// </summary>
        private static string QuoteName(string name)
            => $"[{name.Replace("]", "]]")}]";

        private static DateTime ToExpiration(TimeSpan duration)
            => DateTime.UtcNow.Add(duration);

        private class CacheItemsDataRow
        {
            public string Key { get; set; }
            public byte[] Value { get; set; }
            public DateTime? Expiration { get; set; }
        }
    }
}
