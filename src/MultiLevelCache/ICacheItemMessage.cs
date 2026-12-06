namespace MultiLevelCaching
{
    public interface ICacheItemMessage<T>
    {
        string Key { get; }

        /// <summary>
        /// Identifies the publisher that sent the message, so that a publisher can ignore its own messages.
        /// Null if the message was sent by a version that doesn't set it.
        /// </summary>
        string SenderId { get; }

        ICacheItem<T> CacheItem { get; }
    }
}
