using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ProtoBuf.Meta;
using Xunit;

namespace ProtoBuf.Test.Issues
{
    // DeserializeWithLengthPrefix of a collection that the model has not used before;
    // the payloads are what protobuf-net 2.4.9 writes for the same values
    public class Issue1156
    {
        [Fact]
        public void Array()
            => Assert.Equal(new[] { 1, 2 }, Read<Item[]>("0A-08-0A-02-08-01-0A-02-08-02").Select(x => x.Id));

        [Fact]
        public void EmptyArray()
            => Assert.Empty(Read<Item[]>("0A-00"));

        [Fact]
        public void ListOfScalars()
            => Assert.Equal(new[] { "a", "b" }, Read<List<string>>("0A-06-0A-01-61-0A-01-62"));

        [Fact]
        public void Map()
        {
            var map = Read<Dictionary<int, Item>>("0A-10-0A-06-08-01-12-02-08-01-0A-06-08-02-12-02-08-02");
            Assert.Equal(new[] { 1, 2 }, map.Keys);
            Assert.Equal(new[] { 1, 2 }, map.Values.Select(x => x.Id));
        }

        [Fact]
        public void AppendsToExistingList()
        {
            var list = new List<Item> { new Item { Id = 9 } };
            Assert.Same(list, Read("0A-04-0A-02-08-01", list));
            Assert.Equal(new[] { 9, 1 }, list.Select(x => x.Id));
        }

        [Fact]
        public void SequenceOfLists()
        {
            using var stream = Payload("0A-04-0A-02-08-01-0A-04-0A-02-08-02");
            var lists = RuntimeTypeModel.Create().DeserializeItems<List<Item>>(stream, PrefixStyle.Base128, 1);
            Assert.Equal(new[] { 1, 2 }, lists.Select(x => Assert.Single(x).Id));
        }

        private static T Read<T>(string hex, T value = default)
        {
            using var stream = Payload(hex);
            return (T)RuntimeTypeModel.Create().DeserializeWithLengthPrefix(stream, value, typeof(T), PrefixStyle.Base128, 1);
        }

        private static MemoryStream Payload(string hex)
            => new MemoryStream(hex.Split('-').Select(x => Convert.ToByte(x, 16)).ToArray());

        [ProtoContract]
        public class Item
        {
            [ProtoMember(1)]
            public int Id { get; set; }
        }
    }
}
