namespace MultiLevelCaching
{
    public class CacheItemPublishSettings
    {
        public ICacheItemPublisherFactory PublisherFactory { get; set; }

        public CacheItemPublishMode PublishMode { get; set; }

        /// <summary>
        /// Whether an item that is copied from L2 into L1 is also published to the other cache instances.
        /// Publishing saves the other instances a read from L2, at the cost of a message to every instance
        /// whether it needs the item or not. Defaults to true.
        /// </summary>
        public bool PublishCopiesFromL2 { get; set; } = true;

        public ICacheItemSerializer Serializer { get; set; }
    }
}
