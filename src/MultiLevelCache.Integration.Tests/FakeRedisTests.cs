using Microsoft.Extensions.Logging;
using MultiLevelCaching.Integration.Tests.FakeRedis;
using MultiLevelCaching.Memory;
using MultiLevelCaching.ProtoBuf;
using MultiLevelCaching.Redis;
using StackExchange.Redis;
using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace MultiLevelCaching.Integration.Tests
{
    [TestClass]
    public class FakeRedisTests
    {
        [TestMethod]
        public async Task GetOrAdd_ManyRequests_Succeeds()
        {
            var loggerFactory = LoggerFactory.Create(builder => builder.AddConsole());
            var l1Provider = new MemoryL1CacheProvider();
            var subscriber = new FakeRedisSubscriber();
            var publisherFactory = new RedisCacheItemPublisherFactory(() => Task.FromResult((ISubscriber)subscriber), loggerFactory);
            var redisDb = new FakeRedisDatabase(millisecondsDelay: 1);
            var l2Provider = new RedisL2CacheProvider(() => Task.FromResult<IDatabaseAsync>(redisDb));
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
            var redisDb = new FakeRedisDatabase(millisecondsDelay: 1);
            var l2Provider = new RedisL2CacheProvider(() => Task.FromResult<IDatabaseAsync>(redisDb));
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
        public async Task Subscribe_FirstAttemptFails_RetriesAndReceivesMessages()
        {
            var loggerFactory = LoggerFactory.Create(builder => builder.AddConsole());
            var subscriber = new FakeRedisSubscriber();
            var serializer = new ProtoBufCacheItemSerializer(logger: loggerFactory.CreateLogger<ProtoBufCacheItemSerializer>());

            // Redis is unavailable when the receiving cache is created, so its first attempt to subscribe fails.
            int subscriberRequestCount = 0;
            var failingOncePublisherFactory = new RedisCacheItemPublisherFactory(
                () => Interlocked.Increment(ref subscriberRequestCount) == 1
                    ? Task.FromException<ISubscriber>(new InvalidOperationException("Simulated failure: Redis is unavailable."))
                    : Task.FromResult<ISubscriber>(subscriber),
                loggerFactory
            );
            var receivingCache = new TestCache<int, string>(CreateL1Settings(failingOncePublisherFactory, serializer), loggerFactory);

            var publisherFactory = new RedisCacheItemPublisherFactory(() => Task.FromResult<ISubscriber>(subscriber), loggerFactory);
            var publishingCache = new TestCache<int, string>(CreateL1Settings(publisherFactory, serializer), loggerFactory);

            // Keep publishing until the receiving cache has subscribed and received the item.
            string value = null;
            for (int i = 0; i < 100 && value == null; i++)
            {
                await publishingCache.Set(1, "1");
                await Task.Delay(100);
                value = await receivingCache.Get(1);
            }

            Assert.AreEqual("1", value);
        }

        [TestMethod]
        public async Task Publish_OwnMessages_AreNotAppliedToOwnL1()
        {
            var subscriber = new FakeRedisSubscriber();
            var publisherFactory = new RedisCacheItemPublisherFactory(() => Task.FromResult<ISubscriber>(subscriber));
            var serializer = new ProtoBufCacheItemSerializer();
            var l1Provider = new CountingL1CacheProvider();
            var otherL1Provider = new CountingL1CacheProvider();
            var cache = new TestCache<int, string>(CreateL1Settings(publisherFactory, serializer, l1Provider));
            var otherCache = new TestCache<int, string>(CreateL1Settings(publisherFactory, serializer, otherL1Provider));

            await cache.Set(1, "1");
            await WaitUntil(() => otherL1Provider.SetCount == 1);
            await cache.Remove(1);
            await WaitUntil(() => otherL1Provider.RemoveCount == 1);
            // The subscriber delivers each message to both caches, so the first cache has been sent its own by now.
            await Task.Delay(100);

            // The other cache applied both messages.
            Assert.AreEqual(1, otherL1Provider.SetCount);
            Assert.AreEqual(1, otherL1Provider.RemoveCount);
            // The first cache set and removed the item once itself, and ignored its own messages.
            Assert.AreEqual(1, l1Provider.SetCount);
            Assert.AreEqual(1, l1Provider.RemoveCount);
        }

        [TestMethod]
        public async Task L2Provider_MultiKeyCommandsRejected_UsesSingleKeyCommands()
        {
            var redisDb = new FakeRedisDatabase { RejectMultiKeyCommands = true };
            var l2Provider = new RedisL2CacheProvider(() => Task.FromResult<IDatabaseAsync>(redisDb));
            await l2Provider.Set(
                new KeyValuePair<string, byte[]>[]
                {
                    new("key1", new byte[] { 1 }),
                    new("key2", new byte[] { 2 })
                },
                new TimeSpan(0, 1, 0)
            );

            var values = await l2Provider.Get(new[] { "key1", "missing", "key2" });
            Assert.AreEqual(3, values.Count);
            CollectionAssert.AreEqual(new byte[] { 1 }, values[0]);
            Assert.IsNull(values[1]);
            CollectionAssert.AreEqual(new byte[] { 2 }, values[2]);

            await l2Provider.Remove(new[] { "key1", "key2" });

            values = await l2Provider.Get(new[] { "key1", "key2" });
            Assert.AreEqual(2, values.Count);
            Assert.IsNull(values[0]);
            Assert.IsNull(values[1]);
            // Only the first command that took several keys was tried.
            Assert.AreEqual(1, redisDb.MultiKeyCommandCount);
        }

        private static async Task WaitUntil(Func<bool> condition)
        {
            for (int i = 0; i < 100 && !condition(); i++)
            {
                await Task.Delay(50);
            }
        }

        private static MultiLevelCacheSettings CreateL1Settings(ICacheItemPublisherFactory publisherFactory, ICacheItemSerializer serializer, IL1CacheProvider l1Provider = null)
            => new MultiLevelCacheSettings
            {
                L1Settings = new L1CacheSettings
                {
                    Provider = l1Provider ?? new MemoryL1CacheProvider(),
                    SoftDuration = new TimeSpan(0, 0, 10),
                    PublishSettings = new CacheItemPublishSettings
                    {
                        PublisherFactory = publisherFactory,
                        PublishMode = CacheItemPublishMode.PublishAndSubscribe,
                        Serializer = serializer
                    }
                }
            };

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

        private class CountingL1CacheProvider : IL1CacheProvider
        {
            private readonly MemoryL1CacheProvider _provider = new MemoryL1CacheProvider();
            private int _removeCount;
            private int _setCount;

            public int RemoveCount => _removeCount;
            public int SetCount => _setCount;

            public ICacheItem<T> Get<T>(string key)
                => _provider.Get<T>(key);

            public void Remove(string key)
            {
                Interlocked.Increment(ref _removeCount);
                _provider.Remove(key);
            }

            public void Set<T>(string key, T value, DateTime softExpiration, DateTime hardExpiration)
            {
                Interlocked.Increment(ref _setCount);
                _provider.Set(key, value, softExpiration, hardExpiration);
            }
        }
    }
}
