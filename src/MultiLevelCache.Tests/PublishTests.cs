using MultiLevelCaching.Memory;
using System;
using System.Threading.Tasks;

namespace MultiLevelCaching.Tests
{
    [TestClass]
    public class PublishTests
    {
        [TestMethod]
        public void Constructor_CacheNameArgument_IsUsedForPublishing()
        {
            var publisherFactory = new RecordingPublisherFactory();

            var cache = new NamedCache(CreateSettings(publisherFactory), "my-cache");

            Assert.AreEqual("my-cache", publisherFactory.CacheName);
            Assert.AreEqual("my-cache:1", cache.ToCacheKey(1));
        }

        [TestMethod]
        public void Constructor_NoCacheNameArgument_UsesTypeName()
        {
            var publisherFactory = new RecordingPublisherFactory();

            new TestCache<int, string>(CreateSettings(publisherFactory));

            Assert.AreEqual(typeof(TestCache<int, string>).FullName, publisherFactory.CacheName);
        }

        [TestMethod]
        public void Constructor_NullOrEmptyCacheNameArgument_ThrowsArgumentException()
        {
            Assert.ThrowsException<ArgumentException>(() => new NamedCache(CreateSettings(new RecordingPublisherFactory()), null));
            Assert.ThrowsException<ArgumentException>(() => new NamedCache(CreateSettings(new RecordingPublisherFactory()), ""));
        }

        [TestMethod]
        public async Task Get_ItemCopiedFromL2_IsPublishedByDefault()
        {
            var publisherFactory = new RecordingPublisherFactory();

            await GetItemThatIsOnlyInL2(CreateSettings(publisherFactory));

            Assert.AreEqual(1, publisherFactory.PublishSetCount);
        }

        [TestMethod]
        public async Task Get_ItemCopiedFromL2_IsNotPublishedIfPublishCopiesFromL2IsDisabled()
        {
            var publisherFactory = new RecordingPublisherFactory();
            var settings = CreateSettings(publisherFactory);
            settings.L1Settings.PublishSettings.PublishCopiesFromL2 = false;

            await GetItemThatIsOnlyInL2(settings);

            Assert.AreEqual(0, publisherFactory.PublishSetCount);
        }

        [TestMethod]
        public async Task GetOrAdd_FetchedItem_IsPublishedIfPublishCopiesFromL2IsDisabled()
        {
            var publisherFactory = new RecordingPublisherFactory();
            var settings = CreateSettings(publisherFactory);
            settings.L1Settings.PublishSettings.PublishCopiesFromL2 = false;
            var cache = new TestCache<int, string>(settings);

            await cache.GetOrAdd(1, key => Task.FromResult("1"));

            Assert.AreEqual(1, publisherFactory.PublishSetCount);
        }

        private static async Task GetItemThatIsOnlyInL2(MultiLevelCacheSettings settings)
        {
            // Another instance of the cache, with its own L1, puts the item in the L2 that they share.
            var l2Settings = new L2CacheSettings
            {
                Provider = new InMemoryL2CacheProvider(),
                Serializer = new JsonCacheItemSerializer(),
                SoftDuration = new TimeSpan(0, 2, 0)
            };
            var otherSettings = new MultiLevelCacheSettings();
            otherSettings.L2Settings.Add(l2Settings);
            await new TestCache<int, string>(otherSettings).Set(1, "1");

            settings.L2Settings.Add(l2Settings);
            var cache = new TestCache<int, string>(settings);

            Assert.AreEqual("1", await cache.Get(1));
        }

        private static MultiLevelCacheSettings CreateSettings(ICacheItemPublisherFactory publisherFactory)
            => new MultiLevelCacheSettings
            {
                L1Settings = new L1CacheSettings
                {
                    Provider = new MemoryL1CacheProvider(),
                    SoftDuration = new TimeSpan(0, 1, 0),
                    PublishSettings = new CacheItemPublishSettings
                    {
                        PublisherFactory = publisherFactory,
                        PublishMode = CacheItemPublishMode.PublishAndSubscribe,
                        Serializer = new JsonCacheItemSerializer()
                    }
                }
            };

        private class NamedCache : MultiLevelCache<int, string>
        {
            public NamedCache(MultiLevelCacheSettings settings, string cacheName)
                : base(settings, cacheName)
            { }

            public string ToCacheKey(int key)
                => FormatKey(key);

            protected override string FormatKey(int key)
                => $"{CacheName}:{key}";
        }
    }
}
