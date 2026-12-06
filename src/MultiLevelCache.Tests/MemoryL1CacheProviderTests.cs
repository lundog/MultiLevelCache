using Microsoft.Extensions.Caching.Memory;
using MultiLevelCaching.Memory;
using System;
using System.Threading.Tasks;

namespace MultiLevelCaching.Tests
{
    /// <summary>
    /// Expirations are UTC, but a serializer may hand them back with <see cref="DateTimeKind.Unspecified"/>.
    /// Reading those as local time shifts the expiration by the machine's UTC offset, so each of these tests
    /// can only fail on one side of UTC, and neither can fail on a machine set to UTC.
    /// </summary>
    [TestClass]
    public class MemoryL1CacheProviderTests
    {
        [TestMethod]
        public void Set_UnspecifiedKindExpiration_KeepsItemUntilExpiration()
        {
            var provider = new MemoryL1CacheProvider();
            var softExpiration = DateTime.SpecifyKind(DateTime.UtcNow.AddMinutes(1), DateTimeKind.Unspecified);
            var hardExpiration = DateTime.SpecifyKind(DateTime.UtcNow.AddMinutes(2), DateTimeKind.Unspecified);

            provider.Set("key", "value", softExpiration, hardExpiration);

            // East of UTC, a local-time reading puts the expiration in the past and the item is dropped.
            var cacheItem = provider.Get<string>("key");
            Assert.IsNotNull(cacheItem);
            Assert.AreEqual("value", cacheItem.Value);
        }

        [TestMethod]
        public async Task Set_UnspecifiedKindExpiration_RemovesItemAfterExpiration()
        {
            var provider = new MemoryL1CacheProvider();
            var expiration = DateTime.SpecifyKind(DateTime.UtcNow.AddMilliseconds(200), DateTimeKind.Unspecified);

            provider.Set("key", "value", expiration, expiration);
            await Task.Delay(1000);

            // West of UTC, a local-time reading keeps the item for hours past its expiration.
            Assert.IsNull(provider.Get<string>("key"));
        }

        [TestMethod]
        public void Set_SizeLimit_IsTheMaximumNumberOfItems()
        {
            var provider = new MemoryL1CacheProvider(new MemoryCacheOptions { SizeLimit = 2 });
            var expiration = DateTime.UtcNow.AddMinutes(1);

            provider.Set("key1", "value1", expiration, expiration);
            provider.Set("key2", "value2", expiration, expiration);
            Assert.IsNotNull(provider.Get<string>("key1"));
            Assert.IsNotNull(provider.Get<string>("key2"));

            // The cache is full, so MemoryCache doesn't add the item.
            provider.Set("key3", "value3", expiration, expiration);
            Assert.IsNull(provider.Get<string>("key3"));
        }
    }
}
