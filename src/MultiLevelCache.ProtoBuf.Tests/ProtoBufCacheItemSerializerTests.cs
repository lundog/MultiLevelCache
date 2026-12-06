using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProtoBuf;
using System;
using System.Collections.Generic;

namespace MultiLevelCaching.ProtoBuf.Tests
{
    [TestClass]
    public class ProtoBufCacheItemSerializerTests
    {
        [TestMethod]
        public void Serialize_CacheItemString_Succeeds()
        {
            var serializer = new ProtoBufCacheItemSerializer();

            var bytes = serializer.Serialize("Hello World!", DateTime.UtcNow.AddMinutes(10), DateTime.UtcNow.AddMinutes(20));
            Assert.IsNotNull(bytes);
            Assert.AreNotEqual(0, bytes.Length);
        }

        [TestMethod]
        public void Serialize_CacheItemInt_Succeeds()
        {
            var serializer = new ProtoBufCacheItemSerializer();

            var bytes = serializer.Serialize(100, DateTime.UtcNow.AddMinutes(10), DateTime.UtcNow.AddMinutes(20));
            Assert.IsNotNull(bytes);
            Assert.AreNotEqual(0, bytes.Length);
        }

        [TestMethod]
        public void Serialize_CacheItemObject_Succeeds()
        {
            var value = new CustomCacheItem
            {
                Text = "Hello World!"
            };
            var serializer = new ProtoBufCacheItemSerializer();

            var bytes = serializer.Serialize(value, DateTime.UtcNow.AddMinutes(10), DateTime.UtcNow.AddMinutes(20));
            Assert.IsNotNull(bytes);
            Assert.AreNotEqual(0, bytes.Length);
        }

        [TestMethod]
        public void Deserialize_CacheItem_Succeeds()
        {
            var value = new CustomCacheItem
            {
                Text = "Hello World!"
            };
            var serializer = new ProtoBufCacheItemSerializer();

            var bytes = serializer.Serialize(value, DateTime.UtcNow.AddMinutes(10), DateTime.UtcNow.AddMinutes(20));
            Assert.IsNotNull(bytes);
            Assert.AreNotEqual(0, bytes.Length);

            var result = serializer.Deserialize<CustomCacheItem>(bytes);
            Assert.IsNotNull(result);
            Assert.IsNotNull(result.Value);
            Assert.AreEqual(value.Text, result.Value.Text);
        }

        [TestMethod]
        public void Deserialize_EmptyCollectionOnNull_ReturnsEmpty()
        {
            var value = Array.Empty<int>();
            var serializer = new ProtoBufCacheItemSerializer();

            var bytes = serializer.Serialize(value, DateTime.UtcNow.AddMinutes(10), DateTime.UtcNow.AddMinutes(20));
            Assert.IsNotNull(bytes);
            Assert.AreNotEqual(0, bytes.Length);

            var result = serializer.Deserialize<ICollection<int>>(bytes);
            Assert.IsNotNull(result);
            Assert.IsNotNull(result.Value);
            Assert.AreEqual(0, result.Value.Count);
        }

        [TestMethod]
        public void Deserialize_EmptyCollectionOnNullDisabled_ReturnsNull()
        {
            var value = Array.Empty<int>();
            var serializer = new ProtoBufCacheItemSerializer() { EnableEmptyCollectionOnNull = false };

            var bytes = serializer.Serialize(value, DateTime.UtcNow.AddMinutes(10), DateTime.UtcNow.AddMinutes(20));
            Assert.IsNotNull(bytes);
            Assert.AreNotEqual(0, bytes.Length);

            var result = serializer.Deserialize<ICollection<int>>(bytes);
            Assert.IsNotNull(result);
            Assert.IsNull(result.Value);
        }

        [TestMethod]
        public void Deserialize_EmptyCollectionOnNullArray_ReturnsEmpty()
        {
            var value = Array.Empty<int>();
            var serializer = new ProtoBufCacheItemSerializer();

            var bytes = serializer.Serialize(value, DateTime.UtcNow.AddMinutes(10), DateTime.UtcNow.AddMinutes(20));
            Assert.IsNotNull(bytes);
            Assert.AreNotEqual(0, bytes.Length);

            var result = serializer.Deserialize<int[]>(bytes);
            Assert.IsNotNull(result);
            Assert.IsNotNull(result.Value);
            Assert.AreEqual(0, result.Value.Length);
        }

        [TestMethod]
        public void Deserialize_EmptyCollectionOnNullList_ReturnsEmpty()
        {
            var value = Array.Empty<int>();
            var serializer = new ProtoBufCacheItemSerializer();

            var bytes = serializer.Serialize(value, DateTime.UtcNow.AddMinutes(10), DateTime.UtcNow.AddMinutes(20));
            Assert.IsNotNull(bytes);
            Assert.AreNotEqual(0, bytes.Length);

            var result = serializer.Deserialize<List<int>>(bytes);
            Assert.IsNotNull(result);
            Assert.IsNotNull(result.Value);
            Assert.AreEqual(0, result.Value.Count);
        }

        [TestMethod]
        public void Deserialize_EmptyCollectionOnNullString_ReturnsNull()
        {
            var value = Array.Empty<int>();
            var serializer = new ProtoBufCacheItemSerializer();

            var bytes = serializer.Serialize(value, DateTime.UtcNow.AddMinutes(10), DateTime.UtcNow.AddMinutes(20));
            Assert.IsNotNull(bytes);
            Assert.AreNotEqual(0, bytes.Length);

            var result = serializer.Deserialize<ICollection<int>>(bytes);
            Assert.IsNotNull(result);
            Assert.IsNotNull(result.Value);
            Assert.AreEqual(0, result.Value.Count);
        }

        [TestMethod]
        public void Deserialize_Expirations_AreUtc()
        {
            var softExpiration = DateTime.UtcNow.AddMinutes(10);
            var hardExpiration = DateTime.UtcNow.AddMinutes(20);
            var serializer = new ProtoBufCacheItemSerializer();

            var bytes = serializer.Serialize("Hello World!", softExpiration, hardExpiration);
            var result = serializer.Deserialize<string>(bytes);

            Assert.IsNotNull(result);
            Assert.AreEqual(softExpiration, result.SoftExpiration);
            Assert.AreEqual(DateTimeKind.Utc, result.SoftExpiration.Kind);
            Assert.AreEqual(hardExpiration, result.HardExpiration);
            Assert.AreEqual(DateTimeKind.Utc, result.HardExpiration.Kind);
        }

        [TestMethod]
        public void DeserializeMessage_Expirations_AreUtc()
        {
            var softExpiration = DateTime.UtcNow.AddMinutes(10);
            var hardExpiration = DateTime.UtcNow.AddMinutes(20);
            var serializer = new ProtoBufCacheItemSerializer();

            var bytes = serializer.SerializeSetMessage("Key", "Hello World!", softExpiration, hardExpiration, "Sender");
            var result = serializer.DeserializeMessage<string>(bytes);

            Assert.IsNotNull(result);
            Assert.IsNotNull(result.CacheItem);
            Assert.AreEqual(softExpiration, result.CacheItem.SoftExpiration);
            Assert.AreEqual(DateTimeKind.Utc, result.CacheItem.SoftExpiration.Kind);
            Assert.AreEqual(hardExpiration, result.CacheItem.HardExpiration);
            Assert.AreEqual(DateTimeKind.Utc, result.CacheItem.HardExpiration.Kind);
        }

        [TestMethod]
        public void DeserializeMessage_SetMessage_HasKeyAndSenderIdAndItem()
        {
            var serializer = new ProtoBufCacheItemSerializer();

            var bytes = serializer.SerializeSetMessage("Key", "Hello World!", DateTime.UtcNow.AddMinutes(10), DateTime.UtcNow.AddMinutes(20), "Sender");
            var result = serializer.DeserializeMessage<string>(bytes);

            Assert.IsNotNull(result);
            Assert.AreEqual("Key", result.Key);
            Assert.AreEqual("Sender", result.SenderId);
            Assert.IsNotNull(result.CacheItem);
            Assert.AreEqual("Hello World!", result.CacheItem.Value);
        }

        [TestMethod]
        public void DeserializeMessage_RemoveMessage_HasKeyAndSenderIdAndNoItem()
        {
            var serializer = new ProtoBufCacheItemSerializer();

            var bytes = serializer.SerializeRemoveMessage<string>("Key", "Sender");
            var result = serializer.DeserializeMessage<string>(bytes);

            Assert.IsNotNull(result);
            Assert.AreEqual("Key", result.Key);
            Assert.AreEqual("Sender", result.SenderId);
            Assert.IsNull(result.CacheItem);
        }

        [TestMethod]
        public void DeserializeMessage_MessageWithoutSenderId_HasNullSenderId()
        {
            var serializer = new ProtoBufCacheItemSerializer();

            // A null sender id is left out of the message, which is how a version before sender ids wrote it.
            var bytes = serializer.SerializeRemoveMessage<string>("Key", null);
            var result = serializer.DeserializeMessage<string>(bytes);

            Assert.IsNotNull(result);
            Assert.AreEqual("Key", result.Key);
            Assert.IsNull(result.SenderId);
        }

        [ProtoContract]
        public class CustomCacheItem
        {
            [ProtoMember(1)]
            public string Text { get; set; }
        }
    }
}
