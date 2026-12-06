# MultiLevelCache
A multi-level cache for .NET. Each cache has an optional in-process level (L1) and any number of shared levels (L2), such as Redis or SQL Server. A request is served from L1 if it can be, then from L2, and only then by fetching from the source. Concurrent requests for the same key share one fetch, and items that are about to expire can be refreshed in the background.

| Package | Contains |
|---|---|
| [MultiLevelCache](https://www.nuget.org/packages/MultiLevelCache/) | The cache, and an L1 provider built on `MemoryCache` |
| [MultiLevelCache.Redis](https://www.nuget.org/packages/MultiLevelCache.Redis/) | A Redis L2 provider, and a Redis pub/sub publisher that keeps the L1 of every instance in step |
| [MultiLevelCache.Sql](https://www.nuget.org/packages/MultiLevelCache.Sql/) | A SQL Server L2 provider |
| [MultiLevelCache.ProtoBuf](https://www.nuget.org/packages/MultiLevelCache.ProtoBuf/) | A Protocol Buffers serializer for L2 items and published messages |

All packages target .NET Standard 2.0.

## Getting started

A cache is a class that derives from `MultiLevelCache<TKey, T>` and says how a key becomes a string.

```csharp
public class ProductCache : MultiLevelCache<int, Product>
{
    public ProductCache(MultiLevelCacheSettings settings, ILoggerFactory loggerFactory = null)
        : base(settings, loggerFactory)
    { }

    protected override string FormatKey(int key)
        => $"product:{key}";
}
```

The settings choose the levels. This cache keeps items in memory for a minute and in Redis for five, and publishes changes to the other instances of the application.

```csharp
var redis = await ConnectionMultiplexer.ConnectAsync("localhost");
var serializer = new ProtoBufCacheItemSerializer();

var settings = new MultiLevelCacheSettings
{
    L1Settings = new L1CacheSettings
    {
        Provider = new MemoryL1CacheProvider(),
        SoftDuration = TimeSpan.FromMinutes(1),
        PublishSettings = new CacheItemPublishSettings
        {
            PublisherFactory = new RedisCacheItemPublisherFactory(() => Task.FromResult(redis.GetSubscriber())),
            PublishMode = CacheItemPublishMode.PublishAndSubscribe,
            Serializer = serializer
        }
    },
    L2Settings =
    {
        new L2CacheSettings
        {
            Provider = new RedisL2CacheProvider(() => Task.FromResult<IDatabaseAsync>(redis.GetDatabase())),
            Serializer = serializer,
            SoftDuration = TimeSpan.FromMinutes(5)
        }
    },
    BackgroundFetchThreshold = TimeSpan.FromSeconds(10)
};

var cache = new ProductCache(settings);

var product = await cache.GetOrAdd(42, id => db.GetProduct(id));
var products = await cache.GetOrAdd(new[] { 1, 2, 3 }, ids => db.GetProducts(ids));

await cache.Remove(42);
```

`Get` reads the cache without fetching, `Set` writes a value to every level, and `Remove` removes a key from every level. Each has a single-key and a many-key form.

## How it behaves

### Soft and hard expiration
Every level has a `SoftDuration` and a `HardDuration`. The hard duration defaults to twice the soft duration. An item is served until its soft expiration. After that it counts as a miss and is fetched again, but it is kept until its hard expiration, so that it can still be returned if the fetch fails. When that happens the failure is logged as a warning and the caller gets the older item. A fetch can tell whether it has that safety net from `FetchContext.IsRecoverable`, by using the `GetOrAdd` overload whose fetch takes a `FetchContext`.

For many keys, the older items are returned only if every key that had to be fetched has one. If any of them doesn't, the failure is thrown, because a partial result would make a key that failed look like a key that was not found.

### Background refresh
If `BackgroundFetchThreshold` is set, a hit on an item that is within that time of its soft expiration is returned at once, and the item is also fetched again in the background. A busy key is then refreshed before it expires, and no request waits for it. `FetchContext.IsBackground` is true for these fetches. The threshold must be less than the soft duration of at least one level.

### Shared fetches
With `EnableFetchMultiplexer` on, which is the default, concurrent requests for a key share one fetch, including the fetch of a background refresh. With it off, every request that misses runs its own fetch, and every hit on an item that is due to a refresh starts its own background fetch.

### Values that are not found
A fetch that returns `null`, or the default value of `T`, is not cached unless `EnableNegativeCaching` is on. With it on, a key that a many-key fetch leaves out of its result is cached too, and is returned with a default value, the same as a key the fetch returned a default value for.

### Removing and setting
`Remove` clears L1, then L2, then L1 again, and tells the other instances once L2 has been cleared. The second pass is there because, until L2 has been cleared, a request can still read the item from L2 and copy it back to L1.

A fetch that is already running when `Remove` or `Set` is called is not stopped. It can cache the value it read, and that value then stays until it expires or is removed again. If that matters, keep the soft durations short.

### Keeping instances in step
With `PublishSettings`, an instance publishes the items it sets and the keys it removes, and the other instances apply them to their own L1. `PublishMode` can limit an instance to publishing or to subscribing.

An item that is copied from L2 into L1 is published too, which saves the other instances a read from L2. Every instance receives it whether it needs it or not, so a large deployment with many different keys may prefer to set `PublishCopiesFromL2` to false.

Instances are matched by the cache's name, which is the full name of its type. To use another name, pass it to the constructor: `base(settings, "products", loggerFactory)`.

### Memory limits
`MemoryL1CacheProvider` accepts `MemoryCacheOptions`. Every item counts as 1, so `SizeLimit` is the maximum number of items.

## Redis
`RedisL2CacheProvider` stores each item under its key with a time to live of the hard duration. On a Redis Cluster, commands that take several keys are refused when the keys are in different slots. The provider notices the first refusal and uses one command per key from then on.

`RedisCacheItemPublisherFactory` publishes on a channel per cache name. If the first attempt to subscribe fails, for example because Redis is not reachable when the application starts, the publisher keeps trying, waiting from one second up to one minute between attempts, and logs each failure.

## SQL Server
`SqlL2CacheProvider` needs a table and a table type. These are the default names. Others can be given in `SqlCacheSettings`.

```sql
CREATE TABLE [dbo].[CacheItems] (
    [Key] nvarchar(450) COLLATE SQL_Latin1_General_CP1_CS_AS NOT NULL,
    [Value] varbinary(max) NOT NULL,
    [Expiration] datetime2(7) NOT NULL,
    CONSTRAINT [PK_CacheItems] PRIMARY KEY CLUSTERED ([Key])
);

CREATE NONCLUSTERED INDEX [IX_CacheItems_Expiration] ON [dbo].[CacheItems] ([Expiration]);

CREATE TYPE [dbo].[CacheItemsTable] AS TABLE (
    [Key] nvarchar(450) COLLATE SQL_Latin1_General_CP1_CS_AS NOT NULL,
    [Value] varbinary(max) NULL,
    [Expiration] datetime2(7) NULL
);
```

The key columns need a case-sensitive collation, as above. Cache keys are case-sensitive, and with a case-insensitive collation two keys that differ only by case would share a row.

Items that have expired are deleted in the background, in batches, after a cache operation and at most once per `ExpiredItemsDeletionInterval`, which defaults to 30 minutes. The index on `Expiration` lets the deletion find them without reading the whole table. To delete them some other way, set the interval to null. `DeleteExpiredItems` can then be called from a scheduled job.

## Writing a provider or serializer
`IL1CacheProvider`, `IL2CacheProvider`, `ICacheItemSerializer` and `ICacheItemPublisherFactory` can all be implemented. Two things are easy to get wrong. `IL2CacheProvider.Get` for many keys must return exactly one item per key, in the order of the keys, with null for a key that was not found. Expirations are UTC, and a serializer should return them with `DateTimeKind.Utc`.

## Upgrading from 2.x
Upgrade all of the packages together. The 2.x Redis and ProtoBuf packages do not work with version 3 of MultiLevelCache. Instances on 2.x and 3.x can read each other's published messages while a deployment is rolling out.

- The packages target .NET Standard 2.0 only. .NET Framework 4.6.2 and later can still use them.
- `CacheName` can no longer be overridden. Pass the name to the `MultiLevelCache` constructor instead.
- `ICacheItemSerializer.SerializeSetMessage` and `SerializeRemoveMessage` take a sender id, and `ICacheItemMessage` has a `SenderId`. A publisher uses it to ignore its own messages.
- With `EnableNegativeCaching` on, a many-key `GetOrAdd` returns the keys its fetch left out, with default values.
- `SqlL2CacheProvider` deletes expired items by default. See `ExpiredItemsDeletionInterval`.
