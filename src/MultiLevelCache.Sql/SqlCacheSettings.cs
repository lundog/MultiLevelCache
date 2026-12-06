using System.Data;
using System;

namespace MultiLevelCaching.Sql
{
    public class SqlCacheSettings
    {
        public Func<IDbConnection> DbFactory { get; set; }

        /// <summary>
        /// How often the items that have expired are deleted from the table. The deletion runs in the background
        /// after a cache operation, at most once per interval. Defaults to 30 minutes. Set it to null to turn the
        /// deletion off, for example if a scheduled job deletes expired items instead.
        /// </summary>
        public TimeSpan? ExpiredItemsDeletionInterval { get; set; } = TimeSpan.FromMinutes(30);

        public string Schema {  get; set; }

        public string Table { get; set; }

        public string TableType { get; set; }
    }
}
