using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using MultiLevelCaching.Integration.Tests.FakeRedis;
using MultiLevelCaching.Memory;
using MultiLevelCaching.ProtoBuf;
using MultiLevelCaching.Redis;
using MultiLevelCaching.Sql;
using StackExchange.Redis;
using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Threading.Tasks;

namespace MultiLevelCaching.Integration.Tests
{
    [TestClass]
    public class SqlTests
    {
        /// <summary>
        /// Loaded from user secrets.
        /// </summary>
        private static string DbHost { get; }

        /// <summary>
        /// Loaded from user secrets.
        /// </summary>
        private static string DbName { get; }

        /// <summary>
        /// Loaded from user secrets.
        /// </summary>
        private static string DbPassword { get; }

        /// <summary>
        /// Loaded from user secrets.
        /// </summary>
        private static string DbUsername { get; }

        static SqlTests()
        {
            var configuration = new ConfigurationBuilder()
                .AddUserSecrets<SqlTests>()
                .Build();
            DbHost = configuration[nameof(DbHost)];
            DbName = configuration[nameof(DbName)];
            DbPassword = configuration[nameof(DbPassword)];
            DbUsername = configuration[nameof(DbUsername)];
        }

        [TestMethod]
        public async Task GetOrAdd_ManyRequests_Succeeds()
        {
            var loggerFactory = LoggerFactory.Create(builder => builder.AddConsole());
            var l1Provider = new MemoryL1CacheProvider();
            var subscriber = new FakeRedisSubscriber();
            var publisherFactory = new RedisCacheItemPublisherFactory(() => Task.FromResult((ISubscriber)subscriber), loggerFactory);
            var connectionString = CreateConnectionString();
            var l2Provider = new SqlL2CacheProvider(new() { DbFactory = () => new SqlConnection(connectionString) });
            var serializer = new ProtoBufCacheItemSerializer(logger: loggerFactory.CreateLogger<ProtoBufCacheItemSerializer>());

            var settings = new MultiLevelCacheSettings
            {
                L1Settings = new L1CacheSettings
                {
                    Provider = l1Provider,
                    SoftDuration = new TimeSpan(0, 0, 10),
                    PublishSettings = new CacheItemPublishSettings
                    {
                        PublisherFactory = publisherFactory,
                        PublishMode = CacheItemPublishMode.PublishAndSubscribe,
                        Serializer = serializer
                    }
                },
                L2Settings = new L2CacheSettings[]
                {
                    new()
                    {
                        Provider = l2Provider,
                        Serializer = serializer,
                        SoftDuration = new TimeSpan(0, 0, 20)
                    }
                },
                BackgroundFetchThreshold = new TimeSpan(0, 0, 5)
            };
            var cache = new TestCache<int, string>(settings, loggerFactory);

            var db = new Dictionary<int, string>(Enumerable.Range(0, 1000)
                .Select(key => new KeyValuePair<int, string>(key, key.ToString()))
            );

            Enumerable.Range(0, 10)
                .InvokeThreads(threadIdObject =>
                {
                    int key;
                    string value;

                    for (int i = 0; i < 1000; i++)
                    {
                        key = Random.Shared.Next(db.Count);
                        value = cache.GetOrAdd(key, k => Fetch(k, db, millisecondsDelay: 10)).Result;
                        Assert.AreEqual(key.ToString(), value);
                    }
                });

            await Task.Delay(1000);

            Enumerable.Range(0, 10)
                .InvokeThreads(threadIdObject =>
                {
                    int key;

                    for (int i = 0; i < 100; i++)
                    {
                        key = ((int)threadIdObject * 100) + i;
                        cache.Remove(key).Wait();
                    }
                });

            await Task.Delay(1000);
        }

        [TestMethod]
        public async Task GetOrAddMany_ManyRequests_Succeeds()
        {
            var loggerFactory = LoggerFactory.Create(builder => builder.AddConsole());
            var l1Provider = new MemoryL1CacheProvider();
            var subscriber = new FakeRedisSubscriber();
            var publisherFactory = new RedisCacheItemPublisherFactory(() => Task.FromResult<ISubscriber>(subscriber), loggerFactory);
            var connectionString = CreateConnectionString();
            var l2Provider = new SqlL2CacheProvider(new() { DbFactory = () => new SqlConnection(connectionString) });
            var serializer = new ProtoBufCacheItemSerializer(logger: loggerFactory.CreateLogger<ProtoBufCacheItemSerializer>());

            var settings = new MultiLevelCacheSettings
            {
                L1Settings = new L1CacheSettings
                {
                    Provider = l1Provider,
                    SoftDuration = new TimeSpan(0, 0, 10),
                    PublishSettings = new CacheItemPublishSettings
                    {
                        PublisherFactory = publisherFactory,
                        PublishMode = CacheItemPublishMode.PublishAndSubscribe,
                        Serializer = serializer
                    }
                },
                L2Settings = new L2CacheSettings[]
                {
                    new()
                    {
                        Provider = l2Provider,
                        Serializer = serializer,
                        SoftDuration = new TimeSpan(0, 0, 20)
                    }
                },
                BackgroundFetchThreshold = new TimeSpan(0, 0, 5)
            };
            var cache = new TestCache<int, string>(settings, loggerFactory);

            var db = new Dictionary<int, string>(Enumerable.Range(0, 1000)
                .Select(key => new KeyValuePair<int, string>(key, key.ToString()))
            );

            Enumerable.Range(0, 10)
                .InvokeThreads(threadIdObject =>
                {
                    for (int i = 0; i < 1000; i++)
                    {
                        var keys = Enumerable.Range(0, Random.Shared.Next(100))
                            .Select(_ => Random.Shared.Next(db.Count))
                            .Distinct()
                            .ToList();
                        var values = cache.GetOrAdd(keys, k => Fetch(k, db, millisecondsDelay: 10)).Result;
                        Assert.IsNotNull(values);
                        Assert.AreEqual(keys.Count, values.Count);
                        foreach (var key in keys)
                        {
                            Assert.IsTrue(values.TryGetValue(key, out var value));
                            Assert.AreEqual(key.ToString(), value);
                        }
                    }
                });

            await Task.Delay(1000);

            await cache.Remove(Enumerable.Range(0, 1000));
        }

        [TestMethod]
        public async Task SetGetRemove_DuplicateKeys_Succeeds()
        {
            var connectionString = CreateConnectionString();
            var l2Provider = new SqlL2CacheProvider(new() { DbFactory = () => new SqlConnection(connectionString) });
            var key1 = $"{nameof(SetGetRemove_DuplicateKeys_Succeeds)}:{Guid.NewGuid()}";
            var key2 = $"{nameof(SetGetRemove_DuplicateKeys_Succeeds)}:{Guid.NewGuid()}";

            await l2Provider.Set(
                new KeyValuePair<string, byte[]>[]
                {
                    new(key1, new byte[] { 1 }),
                    new(key2, new byte[] { 2 }),
                    new(key1, new byte[] { 3 })
                },
                new TimeSpan(0, 1, 0)
            );

            // The last value set for a key wins, and values are returned in the order of the keys requested.
            var values = await l2Provider.Get(new[] { key1, key2, key1 });
            Assert.AreEqual(3, values.Count);
            CollectionAssert.AreEqual(new byte[] { 3 }, values[0]);
            CollectionAssert.AreEqual(new byte[] { 2 }, values[1]);
            CollectionAssert.AreEqual(new byte[] { 3 }, values[2]);

            await l2Provider.Remove(new[] { key1, key2, key1 });

            values = await l2Provider.Get(new[] { key1, key2 });
            Assert.AreEqual(2, values.Count);
            Assert.IsNull(values[0]);
            Assert.IsNull(values[1]);
        }

        [TestMethod]
        public async Task DeleteExpiredItems_DeletesOnlyItemsThatHaveExpired()
        {
            var connectionString = CreateConnectionString();
            var l2Provider = new SqlL2CacheProvider(new()
            {
                DbFactory = () => new SqlConnection(connectionString),
                // Only the call below deletes expired items.
                ExpiredItemsDeletionInterval = null
            });
            var expiredKey = $"{nameof(DeleteExpiredItems_DeletesOnlyItemsThatHaveExpired)}:{Guid.NewGuid()}";
            var currentKey = $"{nameof(DeleteExpiredItems_DeletesOnlyItemsThatHaveExpired)}:{Guid.NewGuid()}";
            await l2Provider.Set(expiredKey, new byte[] { 1 }, new TimeSpan(0, -1, 0));
            await l2Provider.Set(currentKey, new byte[] { 2 }, new TimeSpan(0, 1, 0));
            Assert.AreEqual(1, await CountRows(connectionString, expiredKey));

            var deletedCount = await l2Provider.DeleteExpiredItems();

            Assert.IsTrue(deletedCount >= 1);
            Assert.AreEqual(0, await CountRows(connectionString, expiredKey));
            Assert.AreEqual(1, await CountRows(connectionString, currentKey));

            await l2Provider.Remove(currentKey);
        }

        [TestMethod]
        public async Task Set_ExpiredItemsDeletionIntervalElapsed_DeletesExpiredItems()
        {
            var connectionString = CreateConnectionString();
            var expiredKey = $"{nameof(Set_ExpiredItemsDeletionIntervalElapsed_DeletesExpiredItems)}:{Guid.NewGuid()}";
            var setupProvider = new SqlL2CacheProvider(new()
            {
                DbFactory = () => new SqlConnection(connectionString),
                ExpiredItemsDeletionInterval = null
            });
            await setupProvider.Set(expiredKey, new byte[] { 1 }, new TimeSpan(0, -1, 0));

            // The first operation of a provider starts a deletion in the background.
            var l2Provider = new SqlL2CacheProvider(new() { DbFactory = () => new SqlConnection(connectionString) });
            await l2Provider.Get("no such key");

            for (int i = 0; i < 100 && await CountRows(connectionString, expiredKey) > 0; i++)
            {
                await Task.Delay(100);
            }
            Assert.AreEqual(0, await CountRows(connectionString, expiredKey));
        }

        private static async Task<int> CountRows(string connectionString, string key)
        {
            using (var connection = new SqlConnection(connectionString))
            using (var command = new SqlCommand("SELECT COUNT(*) FROM [dbo].[CacheItems] WHERE [Key] = @Key", connection))
            {
                command.Parameters.AddWithValue("@Key", key);
                await connection.OpenAsync();
                return (int)await command.ExecuteScalarAsync();
            }
        }

        private static async Task<T> Fetch<TKey, T>(TKey key, IReadOnlyDictionary<TKey, T> db, int millisecondsDelay = 0)
        {
            if (millisecondsDelay > 0)
            {
                await Task.Delay(millisecondsDelay);
            }

            return db.GetValueOrDefault(key);
        }

        private static async Task<IDictionary<TKey, T>> Fetch<TKey, T>(ICollection<TKey> keys, IReadOnlyDictionary<TKey, T> db, int millisecondsDelay = 0)
        {
            if (millisecondsDelay > 0)
            {
                await Task.Delay(millisecondsDelay);
            }

            var values = new Dictionary<TKey, T>(keys.Count);
            foreach (var key in keys)
            {
                var value = db.GetValueOrDefault(key);
                values[key] = value;
            }

            return values;
        }

        private class TestCache<TKey, T> : MultiLevelCache<TKey, T>
        {
            public TestCache(
                MultiLevelCacheSettings settings,
                ILoggerFactory loggerFactory = null)
                : base(settings, loggerFactory)
            { }

            protected override string FormatKey(TKey key)
                => $"{CacheName}:{key}";
        }

        private static string CreateConnectionString()
            => new SqlConnectionStringBuilder
            {
                DataSource = DbHost,
                InitialCatalog = DbName,
                UserID = DbUsername,
                Password = DbPassword
            }.ConnectionString;
    }
}
