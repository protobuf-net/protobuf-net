using Google.Protobuf.Reflection;
using ProtoBuf.Meta;
using System;
using System.Collections.Generic;
using System.IO;
using Xunit;

namespace ProtoBuf.Test.Issues
{
    /// <summary>
    /// #1352 and #837: a dictionary with an enum key was written to the schema as map&lt;Shade,int32&gt;, which
    /// protoc refuses. The schema has the underlying integer type instead; the payload is the same either way.
    /// </summary>
    public class Issue1352
    {
        [Theory]
        [InlineData(ProtoSyntax.Proto2, "proto2", "optional ")]
        [InlineData(ProtoSyntax.Proto3, "proto3", "")]
        public void EnumKeyIsWrittenAsTheUnderlyingType(ProtoSyntax syntax, string syntaxName, string optional)
        {
            var schema = RuntimeTypeModel.Create().GetSchema(typeof(EnumKeys), syntax);
            Assert.Equal($@"syntax = ""{syntaxName}"";
package ProtoBuf.Test.Issues;

message EnumKeys {{
   map<int32,int32> Items = 1; // the key can be treated as a Shade
   map<int32,Shade> EnumValues = 2; // the key can be treated as a Shade
   repeated KeyValuePair_Shade_Int32 NotMap = 3;
}}
message KeyValuePair_Shade_Int32 {{
   {optional}Shade Key = 1;
   {optional}int32 Value = 2;
}}
enum Shade {{
   Unknown = 0;
   Green = 1;
}}
", schema, ignoreLineEndingDifferences: true);

            // like protoc, our own parser refuses an enum as a map key
            var set = new FileDescriptorSet();
            Assert.True(set.Add("schema.proto", source: new StringReader(schema)));
            set.Process();
            Assert.Empty(set.GetErrors());
        }

        [Theory]
        [InlineData(typeof(SByteKey), "int32")]
        [InlineData(typeof(Int16Key), "int32")]
        [InlineData(typeof(Shade), "int32")]
        [InlineData(typeof(Int64Key), "int64")]
        [InlineData(typeof(ByteKey), "uint32")]
        [InlineData(typeof(UInt16Key), "uint32")]
        [InlineData(typeof(UInt32Key), "uint32")]
        [InlineData(typeof(UInt64Key), "uint64")]
        public void EveryUnderlyingTypeWorksForARootDictionary(Type key, string expected)
        {
            var type = typeof(Dictionary<,>).MakeGenericType(key, typeof(int));
            var schema = RuntimeTypeModel.Create().GetSchema(type, ProtoSyntax.Proto3);
            Assert.Contains($"   map<{expected}, int32> items = 1; // the key can be treated as a {key.Name}", schema);
        }

        [Fact]
        public void SchemaDescribesThePayloadWhenFormatsAreUsed()
        {
            var model = RuntimeTypeModel.Create();
            var schema = model.GetSchema(typeof(Formats), ProtoSyntax.Proto3);
            Assert.Contains("   map<int32,sint32> ZigZagValues = 1;", schema);
            // KeyFormat has no effect on an enum: it is always a varint
            Assert.Contains("   map<int32,int32> FixedKeys = 2;", schema);

            using var ms = new MemoryStream();
            model.Serialize(ms, new Formats { ZigZagValues = { { Shade.Green, 1 } }, FixedKeys = { { Shade.Green, 1 } } });
            Assert.Equal("0A-04-08-01-10-02-12-04-08-01-10-01", BitConverter.ToString(ms.ToArray()));

            // still a map when reading: the last value wins for a repeated key
            ms.Write(new byte[] { 0x0A, 0x04, 0x08, 0x01, 0x10, 0x04 }, 0, 6);
            ms.Position = 0;
            var pair = Assert.Single(model.Deserialize<Formats>(ms).ZigZagValues);
            Assert.Equal(Shade.Green, pair.Key);
            Assert.Equal(2, pair.Value);
        }

        [Theory]
        [InlineData(typeof(string))] // the workaround tried in #837
        [InlineData(typeof(ByteKey))]
        public void SurrogateForTheKeyMakesNoDifference(Type surrogate)
        {
            var model = RuntimeTypeModel.Create();
            model.Add(typeof(Shade), true).SetSurrogate(surrogate);
            var schema = model.GetSchema(typeof(Formats), ProtoSyntax.Proto3);
            Assert.Contains("   map<int32,sint32> ZigZagValues = 1;", schema);
            // an enum with a surrogate is not in the schema, so there is nothing to refer to
            Assert.DoesNotContain("the key can be treated as", schema);

            // the payload has the integer, whatever the surrogate is
            using var ms = new MemoryStream();
            model.Serialize(ms, new Formats { ZigZagValues = { { Shade.Green, 1 } } });
            Assert.Equal("0A-04-08-01-10-02", BitConverter.ToString(ms.ToArray()));
        }

        // private to keep them out of AotDifferential: for a KeyFormat on an enum key, the AOT generator
        // and the runtime model write different bytes
        private enum Shade { Unknown = 0, Green = 1 }
        private enum SByteKey : sbyte { Zero }
        private enum Int16Key : short { Zero }
        private enum Int64Key : long { Zero }
        private enum ByteKey : byte { Zero }
        private enum UInt16Key : ushort { Zero }
        private enum UInt32Key : uint { Zero }
        private enum UInt64Key : ulong { Zero }

        [ProtoContract]
        private class EnumKeys
        {
            [ProtoMember(1)] public Dictionary<Shade, int> Items { get; } = new();
            [ProtoMember(2)] public Dictionary<Shade, Shade> EnumValues { get; } = new();
            [ProtoMember(3), ProtoMap(DisableMap = true)] public Dictionary<Shade, int> NotMap { get; } = new();
        }

        [ProtoContract]
        private class Formats
        {
            [ProtoMember(1), ProtoMap(ValueFormat = DataFormat.ZigZag)] public Dictionary<Shade, int> ZigZagValues { get; } = new();
            [ProtoMember(2), ProtoMap(KeyFormat = DataFormat.FixedSize)] public Dictionary<Shade, int> FixedKeys { get; } = new();
        }
    }
}
