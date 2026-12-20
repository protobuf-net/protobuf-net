using System;
using System.IO;
using Xunit;

namespace ProtoBuf.Test.Issues
{
    // SerializeWithLengthPrefix/DeserializeWithLengthPrefix of a T? at the root; the expected bytes
    // are what protobuf-net 2.4.6 writes for the same calls
    public class Issue742
    {
        [Fact]
        public void TestNullBasicTypeSerialization()
        {
            long? nullableLong = 11;
            var (serialized, hex) = Serialize(nullableLong);
            Assert.Equal("02-08-0B", hex);
            var deserialized = Deserialize<long?>(serialized);
            Assert.True(deserialized == nullableLong);
        }

        [Fact]
        public void NullableInt64MatchesNonNullable()
        {
            var (_, nullable) = Serialize<long?>(11);
            var (_, plain) = Serialize<long>(11);
            Assert.Equal(plain, nullable);
        }

        [Fact]
        public void NullableInt64Zero()
        {
            var (serialized, hex) = Serialize<long?>(0);
            Assert.Equal("02-08-00", hex);
            Assert.Equal(0, Deserialize<long?>(serialized));
        }

        [Fact]
        public void NullableInt32Negative()
        {
            var (serialized, hex) = Serialize<int?>(-1);
            Assert.Equal("0B-08-FF-FF-FF-FF-FF-FF-FF-FF-FF-01", hex);
            Assert.Equal(-1, Deserialize<int?>(serialized));
        }

        [Fact]
        public void NullableInt64WithFieldNumber()
        {
            using var stream = new MemoryStream();
            Serializer.SerializeWithLengthPrefix<long?>(stream, 11, PrefixStyle.Base128, 3);
            Assert.Equal("1A-02-08-0B", BitConverter.ToString(stream.GetBuffer(), 0, (int)stream.Length));
            stream.Position = 0;
            Assert.Equal(11, Serializer.DeserializeWithLengthPrefix<long?>(stream, PrefixStyle.Base128, 3));
        }

        [Fact]
        public void NullableInt64Null()
        {
            // 2.4.6 threw NullReferenceException here; 3.x writes the default value, so a null
            // comes back as zero - pinned so that any change to it is deliberate
            var (serialized, hex) = Serialize<long?>(null);
            Assert.Equal("02-08-00", hex);
            Assert.Equal(0, Deserialize<long?>(serialized));
        }

        public enum Colour
        {
            None = 0,
            Red = 1,
            Blue = 2,
        }

        [Fact]
        public void NullableEnum()
        {
            var (serialized, hex) = Serialize<Colour?>(Colour.Blue);
            Assert.Equal("02-08-02", hex);
            Assert.Equal(Colour.Blue, Deserialize<Colour?>(serialized));
        }

        [ProtoContract]
        public struct Point
        {
            [ProtoMember(1)] public int X;
            [ProtoMember(2)] public int Y;
        }

        [Fact]
        public void NullableContractStruct()
        {
            var (serialized, hex) = Serialize<Point?>(new Point { X = 1, Y = 2 });
            Assert.Equal("04-08-01-10-02", hex);
            var deserialized = Deserialize<Point?>(serialized);
            Assert.True(deserialized.HasValue);
            Assert.Equal(1, deserialized.Value.X);
            Assert.Equal(2, deserialized.Value.Y);
        }

        private T Deserialize<T>(byte[] toDeserialize)
        {
            using (var stream = new MemoryStream(toDeserialize))
            {
                return Serializer.DeserializeWithLengthPrefix<T>(stream, PrefixStyle.Base128);
            }
        }

        private (byte[], string) Serialize<T>(T toSerialize)
        {
            using (var stream = new MemoryStream())
            {
                Serializer.SerializeWithLengthPrefix(stream, toSerialize, PrefixStyle.Base128);
                var hex = BitConverter.ToString(stream.GetBuffer(), 0, (int)stream.Length);
                return (stream.ToArray(), hex);
            }
        }
    }
}
