using Microsoft.Extensions.Logging;
using MultiLevelCaching.Memory;
using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace MultiLevelCaching.Tests
{
    [TestClass]
    public class CacheTests
    {
        [TestMethod]
        public async Task GetOrAdd_ManyRequests_Succeeds()
        {
            var loggerFactory = LoggerFactory.Create(builder => builder.AddConsole());
            var l1Provider = new MemoryL1CacheProvider();

            var settings = new MultiLevelCacheSettings
            {
                L1Settings = new L1CacheSettings
                {
                    Provider = l1Provider,
                    SoftDuration = new TimeSpan(0, 0, 1)
                },
                BackgroundFetchThreshold = new TimeSpan(0, 0, 0, 0, 500)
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
                        value = cache.GetOrAdd(key, (_key, fetchContext) => Fetch(_key, fetchContext, db, millisecondsDelay: 10)).Result;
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

            var settings = new MultiLevelCacheSettings
            {
                L1Settings = new L1CacheSettings
                {
                    Provider = l1Provider,
                    SoftDuration = new TimeSpan(0, 0, 1)
                },
                BackgroundFetchThreshold = new TimeSpan(0, 0, 0, 0, 500)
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
                        var values = cache.GetOrAdd(keys, (_keys, fetchContext) => Fetch(_keys, fetchContext, db, millisecondsDelay: 20)).Result;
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
        public void GetOrAdd_ConcurrentRequests_SetsCacheOnce()
        {
            var l1Provider = new CountingL1CacheProvider();
            var settings = new MultiLevelCacheSettings
            {
                L1Settings = new L1CacheSettings
                {
                    Provider = l1Provider,
                    SoftDuration = new TimeSpan(0, 1, 0)
                }
            };
            var cache = new TestCache<int, string>(settings);
            int fetchCount = 0;

            Enumerable.Range(0, 10)
                .InvokeThreads(threadIdObject =>
                {
                    var value = cache.GetOrAdd(1, async key =>
                    {
                        Interlocked.Increment(ref fetchCount);
                        await Task.Delay(500);
                        return key.ToString();
                    }).Result;
                    Assert.AreEqual("1", value);
                });

            // All ten requests share one fetch, and only the fetch writes to the cache.
            Assert.AreEqual(1, fetchCount);
            Assert.AreEqual(1, l1Provider.SetCount);
        }

        [TestMethod]
        public void GetOrAddMany_ConcurrentRequests_SetsCacheOncePerKey()
        {
            var l1Provider = new CountingL1CacheProvider();
            var settings = new MultiLevelCacheSettings
            {
                L1Settings = new L1CacheSettings
                {
                    Provider = l1Provider,
                    SoftDuration = new TimeSpan(0, 1, 0)
                }
            };
            var cache = new TestCache<int, string>(settings);
            int fetchedKeyCount = 0;

            Enumerable.Range(0, 10)
                .InvokeThreads(threadIdObject =>
                {
                    var values = cache.GetOrAdd(new[] { 1, 2, 3 }, async keys =>
                    {
                        Interlocked.Add(ref fetchedKeyCount, keys.Count);
                        await Task.Delay(500);
                        return (IDictionary<int, string>)keys.ToDictionary(key => key, key => key.ToString());
                    }).Result;
                    Assert.AreEqual(3, values.Count);
                });

            // Each key is fetched once, and only the fetch that returned it writes it to the cache.
            Assert.AreEqual(3, fetchedKeyCount);
            Assert.AreEqual(3, l1Provider.SetCount);
        }

        [TestMethod]
        public async Task GetOrAddMany_NegativeCaching_CachesKeysTheFetchLeavesOut()
        {
            var settings = new MultiLevelCacheSettings
            {
                EnableNegativeCaching = true,
                L1Settings = new L1CacheSettings
                {
                    Provider = new MemoryL1CacheProvider(),
                    SoftDuration = new TimeSpan(0, 1, 0)
                }
            };
            var cache = new TestCache<int, string>(settings);
            int fetchCount = 0;
            Func<ICollection<int>, Task<IDictionary<int, string>>> fetch = keys =>
            {
                Interlocked.Increment(ref fetchCount);
                // Key 2 is not found.
                return Task.FromResult<IDictionary<int, string>>(keys.Where(key => key != 2).ToDictionary(key => key, key => key.ToString()));
            };

            var fetchedValues = await cache.GetOrAdd(new[] { 1, 2 }, fetch);
            var cachedValues = await cache.GetOrAdd(new[] { 1, 2 }, fetch);

            // The key that was not found is returned with a default value, whether it was fetched or cached.
            Assert.AreEqual(1, fetchCount);
            foreach (var values in new[] { fetchedValues, cachedValues })
            {
                Assert.AreEqual(2, values.Count);
                Assert.AreEqual("1", values[1]);
                Assert.IsTrue(values.ContainsKey(2));
                Assert.IsNull(values[2]);
            }
        }

        [TestMethod]
        public async Task GetOrAddMany_NoNegativeCaching_OmitsKeysTheFetchLeavesOut()
        {
            var settings = new MultiLevelCacheSettings
            {
                L1Settings = new L1CacheSettings
                {
                    Provider = new MemoryL1CacheProvider(),
                    SoftDuration = new TimeSpan(0, 1, 0)
                }
            };
            var cache = new TestCache<int, string>(settings);
            int fetchCount = 0;
            Func<ICollection<int>, Task<IDictionary<int, string>>> fetch = keys =>
            {
                Interlocked.Increment(ref fetchCount);
                return Task.FromResult<IDictionary<int, string>>(keys.Where(key => key != 2).ToDictionary(key => key, key => key.ToString()));
            };

            var fetchedValues = await cache.GetOrAdd(new[] { 1, 2 }, fetch);
            var cachedValues = await cache.GetOrAdd(new[] { 1, 2 }, fetch);

            // Key 2 is fetched again, because it wasn't cached.
            Assert.AreEqual(2, fetchCount);
            foreach (var values in new[] { fetchedValues, cachedValues })
            {
                Assert.AreEqual(1, values.Count);
                Assert.AreEqual("1", values[1]);
            }
        }

        [TestMethod]
        public async Task GetOrAddMany_ProviderReturnsTooManyItems_TreatsKeysAsMisses()
        {
            var serializer = new JsonCacheItemSerializer();
            var l2Provider = new InMemoryL2CacheProvider
            {
                ExtraItem = serializer.Serialize("extra", DateTime.UtcNow.AddMinutes(1), DateTime.UtcNow.AddMinutes(2))
            };
            var settings = new MultiLevelCacheSettings();
            settings.L2Settings.Add(new L2CacheSettings
            {
                Provider = l2Provider,
                Serializer = serializer,
                SoftDuration = new TimeSpan(0, 1, 0)
            });
            var cache = new TestCache<int, string>(settings);

            var values = await cache.GetOrAdd(new[] { 1, 2 }, keys => Task.FromResult<IDictionary<int, string>>(keys.ToDictionary(key => key, key => key.ToString())));

            Assert.AreEqual(2, values.Count);
            Assert.AreEqual("1", values[1]);
            Assert.AreEqual("2", values[2]);
        }

        private static async Task<T> Fetch<TKey, T>(TKey key, FetchContext fetchContext, IReadOnlyDictionary<TKey, T> db, ILogger logger = null, int millisecondsDelay = 0)
        {
            if (millisecondsDelay > 0)
            {
                await Task.Delay(millisecondsDelay);
            }

            logger?.LogInformation("Fetch Key={Key}, IsBackground={IsBackground}, IsRecoverable={IsRecoverable}", key, fetchContext.IsBackground, fetchContext.IsRecoverable);

            return db.GetValueOrDefault(key);
        }

        private static async Task<IDictionary<TKey, T>> Fetch<TKey, T>(ICollection<TKey> keys, FetchContext fetchContext, IReadOnlyDictionary<TKey, T> db, ILogger logger = null, int millisecondsDelay = 0)
        {
            if (millisecondsDelay > 0)
            {
                await Task.Delay(millisecondsDelay);
            }

            logger?.LogInformation("Fetch KeyCount={KeyCount}, IsBackground={IsBackground}, IsRecoverable={IsRecoverable}", keys.Count, fetchContext.IsBackground, fetchContext.IsRecoverable);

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
            private int _setCount;

            public int SetCount => _setCount;

            public ICacheItem<T> Get<T>(string key)
                => _provider.Get<T>(key);

            public void Remove(string key)
                => _provider.Remove(key);

            public void Set<T>(string key, T value, DateTime softExpiration, DateTime hardExpiration)
            {
                Interlocked.Increment(ref _setCount);
                _provider.Set(key, value, softExpiration, hardExpiration);
            }
        }
    }
}
