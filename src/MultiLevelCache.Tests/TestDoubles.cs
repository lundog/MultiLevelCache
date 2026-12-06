using Microsoft.Extensions.Logging;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace MultiLevelCaching.Tests
{
    internal class TestCache<TKey, T> : MultiLevelCache<TKey, T>
    {
        public TestCache(
            MultiLevelCacheSettings settings,
            ILoggerFactory loggerFactory = null)
            : base(settings, loggerFactory)
        { }

        public string ToCacheKey(TKey key)
            => FormatKey(key);

        protected override string FormatKey(TKey key)
            => $"{CacheName}:{key}";
    }

    /// <summary>
    /// An L2 provider that keeps its items in memory.
    /// </summary>
    internal class InMemoryL2CacheProvider : IL2CacheProvider
    {
        private readonly ConcurrentDictionary<string, byte[]> _items = new ConcurrentDictionary<string, byte[]>();

        /// <summary>
        /// Awaited by a Remove before it removes its keys, so that a test can hold it in flight.
        /// </summary>
        public Func<Task> BeforeRemove { get; set; }

        /// <summary>
        /// If set, a read returns this item after the items for its keys, which is one item too many.
        /// </summary>
        public byte[] ExtraItem { get; set; }

        public bool ContainsKey(string key)
            => _items.ContainsKey(key);

        public async Task<byte[]> Get(string key)
            => (await Get(new[] { key })).First();

        public Task<IList<byte[]>> Get(IEnumerable<string> keys)
        {
            var values = keys
                .Select(key => _items.TryGetValue(key, out var value) ? value : null)
                .ToList();
            if (ExtraItem != null)
            {
                values.Add(ExtraItem);
            }

            return Task.FromResult<IList<byte[]>>(values);
        }

        public Task Remove(string key)
            => Remove(new[] { key });

        public async Task Remove(IEnumerable<string> keys)
        {
            if (BeforeRemove != null)
            {
                await BeforeRemove();
            }

            foreach (var key in keys)
            {
                _items.TryRemove(key, out _);
            }
        }

        public Task Set(string key, byte[] value, TimeSpan duration)
            => Set(new[] { new KeyValuePair<string, byte[]>(key, value) }, duration);

        public Task Set(IEnumerable<KeyValuePair<string, byte[]>> values, TimeSpan duration)
        {
            foreach (var valuePair in values)
            {
                _items[valuePair.Key] = valuePair.Value;
            }
            return Task.CompletedTask;
        }
    }

    internal class JsonCacheItemSerializer : ICacheItemSerializer
    {
        public ICacheItem<T> Deserialize<T>(byte[] bytes)
            => JsonSerializer.Deserialize<CacheItem<T>>(bytes);

        public ICacheItemMessage<T> DeserializeMessage<T>(byte[] bytes)
            => JsonSerializer.Deserialize<CacheItemMessage<T>>(bytes);

        public byte[] Serialize<T>(T value, DateTime softExpiration, DateTime hardExpiration)
            => JsonSerializer.SerializeToUtf8Bytes(new CacheItem<T> { Value = value, SoftExpiration = softExpiration, HardExpiration = hardExpiration });

        public byte[] SerializeRemoveMessage<T>(string key, string senderId)
            => JsonSerializer.SerializeToUtf8Bytes(new CacheItemMessage<T> { Key = key, SenderId = senderId });

        public byte[] SerializeSetMessage<T>(string key, T value, DateTime softExpiration, DateTime hardExpiration, string senderId)
            => JsonSerializer.SerializeToUtf8Bytes(new CacheItemMessage<T>
            {
                Key = key,
                SenderId = senderId,
                Item = new CacheItem<T> { Value = value, SoftExpiration = softExpiration, HardExpiration = hardExpiration }
            });

        public class CacheItem<T> : ICacheItem<T>
        {
            public T Value { get; set; }
            public DateTime SoftExpiration { get; set; }
            public DateTime HardExpiration { get; set; }
        }

        public class CacheItemMessage<T> : ICacheItemMessage<T>
        {
            public string Key { get; set; }
            public string SenderId { get; set; }
            public CacheItem<T> Item { get; set; }
            ICacheItem<T> ICacheItemMessage<T>.CacheItem => Item;
        }
    }

    /// <summary>
    /// Records what a cache publishes.
    /// </summary>
    internal class RecordingPublisherFactory : ICacheItemPublisherFactory
    {
        public string CacheName { get; private set; }

        private int _publishRemoveCount;
        public int PublishRemoveCount => _publishRemoveCount;

        private int _publishSetCount;
        public int PublishSetCount => _publishSetCount;

        public ICacheItemPublisher<T> NewPublisher<T>(string cacheName, CacheItemPublishMode publishMode, IL1CacheProvider cache, ICacheItemSerializer serializer)
        {
            CacheName = cacheName;
            return new Publisher<T>(this);
        }

        private class Publisher<T> : ICacheItemPublisher<T>
        {
            private readonly RecordingPublisherFactory _factory;

            public Publisher(RecordingPublisherFactory factory)
            {
                _factory = factory;
            }

            public void PublishRemove(string key)
                => Interlocked.Increment(ref _factory._publishRemoveCount);

            public void PublishSet(string key, T value, DateTime softExpiration, DateTime hardExpiration)
                => Interlocked.Increment(ref _factory._publishSetCount);
        }
    }

    internal static class TestHelpers
    {
        public static TaskCompletionSource<bool> NewSignal()
            => new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        public static async Task<TResult> WithTimeout<TResult>(this Task<TResult> task)
        {
            if (await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(10))) != task)
            {
                Assert.Fail("The task did not complete within 10 seconds.");
            }
            return await task;
        }
    }
}
