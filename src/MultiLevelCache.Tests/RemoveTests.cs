using MultiLevelCaching.Memory;
using System;
using System.Threading.Tasks;

namespace MultiLevelCaching.Tests
{
    /// <summary>
    /// Until a Remove has cleared L2, a request that misses L1 can still read the item from L2 and copy it
    /// back to L1. Remove clears L1 again after L2, and that is when it publishes the removal.
    /// </summary>
    [TestClass]
    public class RemoveTests
    {
        [TestMethod]
        public async Task Remove_ItemCopiedFromL2WhileL2IsBeingCleared_IsRemovedFromL1()
        {
            var l2Provider = new InMemoryL2CacheProvider();
            var cache = new TestCache<int, string>(CreateSettings(l2Provider));
            await cache.Set(1, "old");
            var removeStarted = TestHelpers.NewSignal();
            var removeCanFinish = TestHelpers.NewSignal();
            l2Provider.BeforeRemove = async () =>
            {
                removeStarted.SetResult(true);
                await removeCanFinish.Task;
            };

            var removeTask = cache.Remove(1);
            await removeStarted.Task.WithTimeout();
            // L1 has been cleared and L2 hasn't yet, so this request copies the item from L2 back to L1.
            Assert.AreEqual("old", await cache.Get(1));
            removeCanFinish.SetResult(true);
            await removeTask;

            Assert.IsNull(await cache.Get(1));
        }

        [TestMethod]
        public async Task Remove_L2Enabled_PublishesOnceAfterL2IsCleared()
        {
            var l2Provider = new InMemoryL2CacheProvider();
            var publisherFactory = new RecordingPublisherFactory();
            var cache = new TestCache<int, string>(CreateSettings(l2Provider, publisherFactory));
            await cache.Set(1, "old");
            var removeStarted = TestHelpers.NewSignal();
            var removeCanFinish = TestHelpers.NewSignal();
            l2Provider.BeforeRemove = async () =>
            {
                removeStarted.SetResult(true);
                await removeCanFinish.Task;
            };

            var removeTask = cache.Remove(1);
            await removeStarted.Task.WithTimeout();
            Assert.AreEqual(0, publisherFactory.PublishRemoveCount);
            removeCanFinish.SetResult(true);
            await removeTask;

            Assert.AreEqual(1, publisherFactory.PublishRemoveCount);
        }

        [TestMethod]
        public async Task Remove_L2Disabled_PublishesOnce()
        {
            var publisherFactory = new RecordingPublisherFactory();
            var cache = new TestCache<int, string>(CreateSettings(l2Provider: null, publisherFactory));
            await cache.Set(1, "old");

            await cache.Remove(1);
            await cache.Remove(new[] { 2, 3 });

            Assert.AreEqual(3, publisherFactory.PublishRemoveCount);
            Assert.IsNull(await cache.Get(1));
        }

        private static MultiLevelCacheSettings CreateSettings(IL2CacheProvider l2Provider, ICacheItemPublisherFactory publisherFactory = null)
        {
            var settings = new MultiLevelCacheSettings
            {
                L1Settings = new L1CacheSettings
                {
                    Provider = new MemoryL1CacheProvider(),
                    SoftDuration = new TimeSpan(0, 1, 0)
                }
            };
            if (publisherFactory != null)
            {
                settings.L1Settings.PublishSettings = new CacheItemPublishSettings
                {
                    PublisherFactory = publisherFactory,
                    PublishMode = CacheItemPublishMode.PublishAndSubscribe,
                    Serializer = new JsonCacheItemSerializer()
                };
            }
            if (l2Provider != null)
            {
                settings.L2Settings.Add(new L2CacheSettings
                {
                    Provider = l2Provider,
                    Serializer = new JsonCacheItemSerializer(),
                    SoftDuration = new TimeSpan(0, 2, 0)
                });
            }
            return settings;
        }
    }
}
