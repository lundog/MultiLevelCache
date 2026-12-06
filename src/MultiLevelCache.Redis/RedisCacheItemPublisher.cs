using Microsoft.Extensions.Logging;
using StackExchange.Redis;
using System;
using System.Threading.Tasks;

namespace MultiLevelCaching.Redis
{
    internal class RedisCacheItemPublisher<T> : ICacheItemPublisher<T>
    {
        private readonly IL1CacheProvider _cache;
        private readonly RedisChannel _channel;
        private readonly ILogger<RedisCacheItemPublisher<T>> _logger;
        // Redis delivers a publisher's messages to its own subscription too. The sender id lets it ignore them.
        private readonly string _senderId = Guid.NewGuid().ToString("N");
        private readonly ICacheItemSerializer _serializer;
        private readonly Func<Task<ISubscriber>> _subscriberFactory;
        private Lazy<Task<ISubscriber>> _subscriberLazy;

        private static readonly TimeSpan InitialSubscribeRetryDelay = TimeSpan.FromSeconds(1);
        private static readonly TimeSpan MaxSubscribeRetryDelay = TimeSpan.FromMinutes(1);

        public RedisCacheItemPublisher(
            Func<Task<ISubscriber>> subscriberFactory,
            string channel,
            CacheItemPublishMode publishMode,
            IL1CacheProvider cache,
            ICacheItemSerializer serializer,
            ILogger<RedisCacheItemPublisher<T>> logger = null)
        {
            if (string.IsNullOrEmpty(channel))
            {
                throw new ArgumentNullException(nameof(channel));
            }

            _subscriberFactory = subscriberFactory ?? throw new ArgumentNullException(nameof(subscriberFactory));
            _channel = RedisChannel.Literal(channel);
            _cache = cache ?? throw new ArgumentNullException(nameof(cache));
            _serializer = serializer ?? throw new ArgumentNullException(nameof(serializer));
            _logger = logger;

            InitializeSubscriberLazy();

            if (publishMode.IsSubscribeEnabled())
            {
                _ = SubscribeWithRetry();
            }
        }

        public void PublishRemove(string key)
        {
            try
            {
                if (key is null)
                {
                    throw new ArgumentNullException(nameof(key));
                }

                var bytes = _serializer.SerializeRemoveMessage<T>(key, _senderId);
                if (bytes == null)
                {
                    return;
                }

                PublishInner(bytes);
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "An error occurred while publishing a cache invalidation to Redis. Channel={Channel}, Key={Key}", _channel, key);
            }
        }

        public void PublishSet(string key, T value, DateTime softExpiration, DateTime hardExpiration)
        {
            try
            {
                if (key is null)
                {
                    throw new ArgumentNullException(nameof(key));
                }

                var bytes = _serializer.SerializeSetMessage(
                    key,
                    value,
                    softExpiration: softExpiration,
                    hardExpiration: hardExpiration,
                    senderId: _senderId
                );
                if (bytes == null)
                {
                    return;
                }

                PublishInner(bytes);
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "An error occurred while publishing a cache item to Redis. Channel={Channel}, Key={Key}", _channel, key);
            }
        }

        private void InitializeSubscriberLazy()
        {
            _subscriberLazy = new Lazy<Task<ISubscriber>>(async () =>
            {
                try
                {
                    return await _subscriberFactory().ConfigureAwait(false);
                }
                catch
                {
                    InitializeSubscriberLazy();
                    throw;
                }
            });
        }

        private Task<ISubscriber> GetSubscriber()
            => _subscriberLazy.Value;

        /// <summary>
        /// Subscribes to cache messages, retrying until it succeeds. Without the retry, a failed first attempt
        /// (Redis unavailable at startup, for example) would leave this cache ignoring messages from other
        /// instances for the lifetime of the process.
        /// </summary>
        private async Task SubscribeWithRetry()
        {
            var retryDelay = InitialSubscribeRetryDelay;

            while (true)
            {
                try
                {
                    var subscriber = await GetSubscriber().ConfigureAwait(false);
                    await subscriber.SubscribeAsync(_channel, (channel, value) => HandleMessage(value)).ConfigureAwait(false);
                    _logger?.LogInformation("Subscribed to Redis cache messages. Channel={Channel}", _channel);
                    return;
                }
                catch (Exception ex)
                {
                    _logger?.LogError(ex, "An error occurred while subscribing to Redis cache messages. Retrying in {RetryDelay}. Channel={Channel}", retryDelay, _channel);
                }

                await Task.Delay(retryDelay).ConfigureAwait(false);
                retryDelay = TimeSpan.FromTicks(Math.Min(retryDelay.Ticks * 2, MaxSubscribeRetryDelay.Ticks));
            }
        }

        private void HandleMessage(byte[] bytes)
        {
            if (bytes == null)
            {
                return;
            }

            try
            {
                var message = _serializer.DeserializeMessage<T>(bytes);
                if (message?.Key == null)
                {
                    return;
                }

                // This instance has already applied its own messages to L1.
                if (message.SenderId == _senderId)
                {
                    return;
                }

                if (message.CacheItem != null)
                {
                    _cache.Set(
                        message.Key,
                        message.CacheItem.Value,
                        softExpiration: message.CacheItem.SoftExpiration,
                        hardExpiration: message.CacheItem.HardExpiration
                    );
                }
                else
                {
                    _cache.Remove(message.Key);
                }
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "An error occurred while processing a Redis cache message. Channel={Channel}", _channel);
            }
        }

        private void PublishInner(byte[] bytes)
        {
            try
            {
                if (bytes is null)
                {
                    throw new ArgumentNullException(nameof(bytes));
                }

                Task.Run(async () =>
                {
                    try
                    {
                        var subscriber = await GetSubscriber().ConfigureAwait(false);
                        await subscriber.PublishAsync(_channel, bytes, CommandFlags.FireAndForget).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        _logger?.LogError(ex, "An error occurred while publishing a cache item or message to Redis. Channel={Channel}", _channel);
                    }
                });
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "An error occurred while publishing a cache item or message to Redis. Channel={Channel}", _channel);
            }
        }
    }
}
