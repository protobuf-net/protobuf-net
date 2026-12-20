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
            // 2.4.6 threw NullReferenceException here; a null scalar T? is an empty payload, which reads back
            // as null - the same as a plain Serialize/Deserialize at the root. Zero is written explicitly
            // (02-08-00, see NullableInt64Zero), so the two cannot be confused.
            var (serialized, hex) = Serialize<long?>(null);
            Assert.Equal("00", hex);
            Assert.Null(Deserialize<long?>(serialized));
        }

        [Fact]
        public void NullableScalarsNull()
        {
            Assert.Null(Deserialize<DateTime?>(Serialize<DateTime?>(null).Item1));
            Assert.Null(Deserialize<Guid?>(Serialize<Guid?>(null).Item1));
            Assert.Null(Deserialize<double?>(Serialize<double?>(null).Item1));
        }

        [Fact]
        public void NullableInt64NullWithFieldNumberAndFixedPrefix()
        {
            using (var stream = new MemoryStream())
            {
                Serializer.SerializeWithLengthPrefix<long?>(stream, null, PrefixStyle.Base128, 3);
                Assert.Equal("1A-00", BitConverter.ToString(stream.GetBuffer(), 0, (int)stream.Length));
                stream.Position = 0;
                Assert.Null(Serializer.DeserializeWithLengthPrefix<long?>(stream, PrefixStyle.Base128, 3));
            }
            using (var stream = new MemoryStream())
            {
                Serializer.SerializeWithLengthPrefix<long?>(stream, null, PrefixStyle.Fixed32);
                Assert.Equal("00-00-00-00", BitConverter.ToString(stream.GetBuffer(), 0, (int)stream.Length));
                stream.Position = 0;
                Assert.Null(Serializer.DeserializeWithLengthPrefix<long?>(stream, PrefixStyle.Fixed32));
            }
        }

        [Fact]
        public void NullableInt64SequenceWithNulls()
        {
            using (var stream = new MemoryStream())
            {
                foreach (var value in new long?[] { 1, null, 0, null, 5 })
                {
                    Serializer.SerializeWithLengthPrefix(stream, value, PrefixStyle.Base128, 1);
                }
                stream.Position = 0;
                var items = string.Join(",", Serializer.DeserializeItems<long?>(stream, PrefixStyle.Base128, 1));
                Assert.Equal("1,,0,,5", items);
            }
        }

        [Fact]
        public void NullableEnumNullKeepsDefault()
        {
            // unchanged: an enum? (and a contract struct?) still writes its default for null
            var (serialized, hex) = Serialize<Colour?>(null);
            Assert.Equal("02-08-00", hex);
            Assert.Equal(Colour.None, Deserialize<Colour?>(serialized));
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
