using ProtoBuf.Meta;
using ProtoBuf.Serializers;
using System;
using System.Collections.Generic;
using System.IO;
using Xunit;

namespace ProtoBuf.Test.Issues
{
    /// <summary>
    /// Regression tests for custom CategoryScalar serializers using a packable wire type:
    /// https://github.com/protobuf-net/protobuf-net/issues/1373
    /// </summary>
    public class Issue1373
    {
        [Fact]
        public void CustomScalarListPayload()
        {
            var model = RuntimeTypeModel.Create();
            var basket = new Basket
            {
                Ints = [1, 2, 3],
                Quantities = [new(1), new(2), new(3)],
                PackedInts = [1, 2, 3],
                PackedQuantities = [new(1), new(2), new(3)],
            };

            byte[] payload = Serialize(model, basket);
            Assert.Equal(
                "08-01-08-02-08-03"      // field 1: List<int>, expanded
                + "-10-01-10-02-10-03"   // field 2: List<Quantity>, expanded
                + "-1A-03-01-02-03"      // field 3: List<int>, packed
                + "-22-03-01-02-03",     // field 4: List<Quantity>, packed
                BitConverter.ToString(payload));

            var clone = Deserialize<Basket>(model, payload);
            Assert.Equal([1, 2, 3], clone.Ints);
            Assert.Equal([1, 2, 3], ToValues(clone.Quantities));
            Assert.Equal([1, 2, 3], clone.PackedInts);
            Assert.Equal([1, 2, 3], ToValues(clone.PackedQuantities));
        }

        [Fact]
        public void CustomScalarListReadsPackedData()
        {
            var model = RuntimeTypeModel.Create();

            var packedInts = Deserialize<Basket>(model, Hex("0A-03-01-02-03"));
            Assert.Equal([1, 2, 3], packedInts.Ints);

            var packedQuantities = Deserialize<Basket>(model, Hex("12-03-01-02-03"));
            Assert.Equal([1, 2, 3], ToValues(packedQuantities.Quantities));

            var expandedQuantities = Deserialize<Basket>(model, Hex("10-01-10-02-10-03"));
            Assert.Equal([1, 2, 3], ToValues(expandedQuantities.Quantities));
        }

        [Fact]
        public void CustomScalarListSchema()
        {
            var model = RuntimeTypeModel.Create();
            string schema = model.GetSchema(new SchemaGenerationOptions
            {
                Types = { typeof(Basket) },
                Syntax = ProtoSyntax.Proto3,
            });

            Assert.Equal(@"syntax = ""proto3"";
package ProtoBuf.Test.Issues;

message Basket {
   repeated int32 Ints = 1 [packed = false];
   repeated int32 Quantities = 2 [packed = false];
   repeated int32 PackedInts = 3;
   repeated int32 PackedQuantities = 4;
}
", schema, ignoreLineEndingDifferences: true);
        }

        [Fact]
        public void CustomScalarDataFormatZigZag()
        {
            var model = RuntimeTypeModel.Create();
            var delta = new Delta { Plain = -3, Custom = new(-3) };

            byte[] payload = Serialize(model, delta);
            Assert.Equal("08-05-10-05", BitConverter.ToString(payload));

            var clone = Deserialize<Delta>(model, Hex("08-05-10-05"));
            Assert.Equal(-3, clone.Plain);
            Assert.Equal(-3, clone.Custom.Value);

            string schema = model.GetSchema(new SchemaGenerationOptions
            {
                Types = { typeof(Delta) },
                Syntax = ProtoSyntax.Proto3,
            });
            Assert.Equal(@"syntax = ""proto3"";
package ProtoBuf.Test.Issues;

message Delta {
   sint32 Plain = 1;
   sint32 Custom = 2;
}
", schema, ignoreLineEndingDifferences: true);
        }

        [Fact]
        public void CustomScalarRepeatedDataFormatZigZag()
        {
            var model = RuntimeTypeModel.Create();
            var value = new ZigZagList
            {
                Unpacked = [new(-1), new(1), new(-3)],
                Packed = [new(-1), new(1), new(-3)],
            };

            byte[] payload = Serialize(model, value);
            Assert.Equal(
                "08-01-08-02-08-05"      // field 1: expanded sint32
                + "-12-03-01-02-05",     // field 2: packed sint32
                BitConverter.ToString(payload));

            var clone = Deserialize<ZigZagList>(model, payload);
            Assert.Equal([-1, 1, -3], ToValues(clone.Unpacked));
            Assert.Equal([-1, 1, -3], ToValues(clone.Packed));

            // packed payload for a field that was not declared as packed
            var peerPacked = Deserialize<ZigZagList>(model, Hex("0A-03-01-02-05"));
            Assert.Equal([-1, 1, -3], ToValues(peerPacked.Unpacked));

            string schema = model.GetSchema(new SchemaGenerationOptions
            {
                Types = { typeof(ZigZagList) },
                Syntax = ProtoSyntax.Proto3,
            });
            Assert.Equal(@"syntax = ""proto3"";
package ProtoBuf.Test.Issues;

message ZigZagList {
   repeated sint32 Unpacked = 1 [packed = false];
   repeated sint32 Packed = 2;
}
", schema, ignoreLineEndingDifferences: true);
        }

        [Fact]
        public void CustomScalarUnsupportedDataFormatIsRefused()
        {
            var model = RuntimeTypeModel.Create();
            var ex = Assert.Throws<NotSupportedException>(() => Serialize(model, new FixedDelta { Custom = new(1) }));
            Assert.Contains(nameof(DataFormat.FixedSize), ex.Message);
        }

        [Fact]
        public void CustomFixed32ScalarListPayload()
        {
            var model = RuntimeTypeModel.Create();
            var weights = new Weights { Packed = [new(1.5f), new(2.25f)], Expanded = [new(1.5f)] };

            byte[] payload = Serialize(model, weights);
            Assert.Equal(
                "0A-08-00-00-C0-3F-00-00-10-40" // field 1: packed fixed32
                + "-15-00-00-C0-3F",             // field 2: expanded fixed32
                BitConverter.ToString(payload));

            var fromPeer = Deserialize<Weights>(model, Hex("0A-08-00-00-C0-3F-00-00-10-40-15-00-00-C0-3F"));
            Assert.Equal(2, fromPeer.Packed.Count);
            Assert.Equal(1.5f, fromPeer.Packed[0].Value);
            Assert.Equal(2.25f, fromPeer.Packed[1].Value);
            Assert.Equal([1.5f], ToValues(fromPeer.Expanded));
        }

        [Fact]
        public void CompiledModelsHonorCustomScalarSerializers()
        {
            var inPlace = RuntimeTypeModel.Create();
            inPlace.Add(typeof(Basket), true);
            inPlace.Add(typeof(Delta), true);
            inPlace.Add(typeof(Weights), true);
            inPlace.CompileInPlace();

            var toCompile = RuntimeTypeModel.Create();
            toCompile.Add(typeof(Basket), true);
            toCompile.Add(typeof(Delta), true);
            toCompile.Add(typeof(Weights), true);
            var compiled = toCompile.Compile();

            foreach (var model in new[] { inPlace, compiled })
            {
                var basket = new Basket
                {
                    Ints = [1, 2, 3],
                    Quantities = [new(1), new(2), new(3)],
                    PackedInts = [1, 2, 3],
                    PackedQuantities = [new(1), new(2), new(3)],
                };
                byte[] payload = Serialize(model, basket);
                Assert.Equal(
                    "08-01-08-02-08-03"
                    + "-10-01-10-02-10-03"
                    + "-1A-03-01-02-03"
                    + "-22-03-01-02-03",
                    BitConverter.ToString(payload));

                var clone = Deserialize<Basket>(model, payload);
                Assert.Equal([1, 2, 3], ToValues(clone.Quantities));
                Assert.Equal([1, 2, 3], ToValues(clone.PackedQuantities));

                var peer = Deserialize<Basket>(model, Hex("12-03-01-02-03"));
                Assert.Equal([1, 2, 3], ToValues(peer.Quantities));

                var delta = new Delta { Plain = -3, Custom = new(-3) };
                Assert.Equal("08-05-10-05", BitConverter.ToString(Serialize(model, delta)));
                var deltaClone = Deserialize<Delta>(model, Hex("08-05-10-05"));
                Assert.Equal(-3, deltaClone.Plain);
                Assert.Equal(-3, deltaClone.Custom.Value);
            }
        }

        [Fact]
        public void CustomScalarExtensionReadsPackedData()
        {
            var model = RuntimeTypeModel.Create();
            var packed = WithRawExtension(Hex("2A-03-01-02-03")); // field 5, packed
            Assert.Equal([1, 2, 3], ToValues(new List<Quantity>(Extensible.GetValues<Quantity>(model, packed, 5))));
        }

        private static ExtensibleBag WithRawExtension(byte[] payload)
        {
            var obj = new ExtensibleBag();
            Extensible.AppendValue(obj, 1, 0); // force an extension object into being
            var extn = ((IExtensible)obj).GetExtensionObject(true);
            (extn as IExtensionResettable)?.Reset();
            var stream = extn.BeginAppend();
            try
            {
                stream.Write(payload, 0, payload.Length);
                extn.EndAppend(stream, true);
            }
            catch
            {
                extn.EndAppend(stream, false);
                throw;
            }
            return obj;
        }

        private static byte[] Serialize<T>(TypeModel model, T value)
        {
            using var ms = new MemoryStream();
            model.Serialize(ms, value);
            return ms.ToArray();
        }

        private static T Deserialize<T>(TypeModel model, byte[] payload)
        {
            using var ms = new MemoryStream(payload);
            return model.Deserialize<T>(ms);
        }

        private static byte[] Hex(string hex)
        {
            hex = hex.Replace("-", "");
            var bytes = new byte[hex.Length / 2];
            for (int i = 0; i < bytes.Length; i++)
            {
                bytes[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
            }
            return bytes;
        }

        private static int[] ToValues(List<Quantity> values)
        {
            var result = new int[values.Count];
            for (int i = 0; i < result.Length; i++) result[i] = values[i].Value;
            return result;
        }

        private static float[] ToValues(List<Weight> values)
        {
            var result = new float[values.Count];
            for (int i = 0; i < result.Length; i++) result[i] = values[i].Value;
            return result;
        }

        [ProtoContract(Serializer = typeof(QuantitySerializer), Name = "int32")]
        public readonly struct Quantity : IEquatable<Quantity>
        {
            public Quantity(int value) => Value = value;

            public int Value { get; }

            public bool Equals(Quantity other) => Value == other.Value;

            public override bool Equals(object obj) => obj is Quantity other && Equals(other);

            public override int GetHashCode() => Value;

            public override string ToString() => Value.ToString();
        }

        public sealed class QuantitySerializer : ISerializer<Quantity>
        {
            public SerializerFeatures Features => SerializerFeatures.CategoryScalar | SerializerFeatures.WireTypeVarint;

            public Quantity Read(ref ProtoReader.State state, Quantity value) => new(state.ReadInt32());

            public void Write(ref ProtoWriter.State state, Quantity value) => state.WriteInt32(value.Value);
        }

        [ProtoContract(Serializer = typeof(WeightSerializer), Name = "float")]
        public readonly struct Weight : IEquatable<Weight>
        {
            public Weight(float value) => Value = value;

            public float Value { get; }

            public bool Equals(Weight other) => Value == other.Value;

            public override bool Equals(object obj) => obj is Weight other && Equals(other);

            public override int GetHashCode() => Value.GetHashCode();

            public override string ToString() => Value.ToString();
        }

        public sealed class WeightSerializer : ISerializer<Weight>
        {
            public SerializerFeatures Features => SerializerFeatures.CategoryScalar | SerializerFeatures.WireTypeFixed32;

            public Weight Read(ref ProtoReader.State state, Weight value) => new(state.ReadSingle());

            public void Write(ref ProtoWriter.State state, Weight value) => state.WriteSingle(value.Value);
        }

        [ProtoContract]
        public class Basket
        {
            [ProtoMember(1)]
            public List<int> Ints { get; set; } = [];

            [ProtoMember(2)]
            public List<Quantity> Quantities { get; set; } = [];

            [ProtoMember(3, IsPacked = true)]
            public List<int> PackedInts { get; set; } = [];

            [ProtoMember(4, IsPacked = true)]
            public List<Quantity> PackedQuantities { get; set; } = [];
        }

        [ProtoContract]
        public class Delta
        {
            [ProtoMember(1, DataFormat = DataFormat.ZigZag)]
            public int Plain { get; set; }

            [ProtoMember(2, DataFormat = DataFormat.ZigZag)]
            public Quantity Custom { get; set; }
        }

        [ProtoContract]
        public class ZigZagList
        {
            [ProtoMember(1, DataFormat = DataFormat.ZigZag)]
            public List<Quantity> Unpacked { get; set; } = [];

            [ProtoMember(2, DataFormat = DataFormat.ZigZag, IsPacked = true)]
            public List<Quantity> Packed { get; set; } = [];
        }

        [ProtoContract]
        public class FixedDelta
        {
            [ProtoMember(1, DataFormat = DataFormat.FixedSize)]
            public Quantity Custom { get; set; }
        }

        [ProtoContract]
        public class ExtensibleBag : Extensible { }

        [ProtoContract]
        public class Weights
        {
            [ProtoMember(1, IsPacked = true)]
            public List<Weight> Packed { get; set; } = [];

            [ProtoMember(2)]
            public List<Weight> Expanded { get; set; } = [];
        }
    }
}
