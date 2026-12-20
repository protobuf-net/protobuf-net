using ProtoBuf;
using ProtoBuf.Meta;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace Examples
{
    // A repeated member whose runs are interleaved with other fields is collected across the whole
    // message and built once, by ref-emit as much as by the generated model. These persist the
    // emitted model to a dll for PEVerify (net472 only; a no-op elsewhere), then read interleaved
    // payloads through every emitted shape the collector reaches.
    public class InterleavedRepeatedEmit
    {
        [ProtoContract]
        public class Plain
        {
            [ProtoMember(1)] public int[] Property { get; set; }
            [ProtoMember(2)] public int[] Field;
            [ProtoMember(3, OverwriteList = true)] public List<int> Overwrite { get; set; }
            [ProtoMember(4)] public Stack<int> Stack { get; set; }
            [ProtoMember(5)] public List<int> Flagged { get; set; }
            public bool FlaggedSpecified { get; set; }
            [ProtoMember(6)] public List<int> GetterOnly { get; } = new List<int>();
            [ProtoMember(7)] public string[] Strings { get; set; }
            [ProtoMember(15)] public int Separator { get; set; }
        }

        [ProtoContract]
        [ProtoInclude(10, typeof(Derived))]
        public class Base
        {
            [ProtoMember(1)] public int[] BaseValues { get; set; }
            [ProtoMember(15)] public int Separator { get; set; }
        }

        [ProtoContract]
        public class Derived : Base
        {
            [ProtoMember(1)] public int[] DerivedValues { get; set; }
            [ProtoMember(15)] public int OtherSeparator { get; set; }
        }

        [ProtoContract]
        public struct Value
        {
            [ProtoMember(1)] public int[] Values { get; set; }
            [ProtoMember(15)] public int Separator { get; set; }
        }

        public sealed class Tuple
        {
            public Tuple(int[] values, int separator)
            {
                Values = values;
                Separator = separator;
            }
            public int[] Values { get; }
            public int Separator { get; }
        }

        [ProtoContract]
        public class TupleHolder
        {
            [ProtoMember(1)] public Tuple Tuple { get; set; }
        }

        private static TypeModel CompileAndVerify(string name)
        {
            var model = RuntimeTypeModel.Create();
            model.Add(typeof(Plain));
            model.Add(typeof(Base));
            model.Add(typeof(Value));
            model.Add(typeof(TupleHolder));
            var compiled = model.Compile(name, name + ".dll");
            PEVerify.AssertValid(name + ".dll");
            return compiled;
        }

        public static IEnumerable<object[]> Models()
        {
            yield return new object[] { "persisted" };
            yield return new object[] { "in-place" };
            yield return new object[] { "reflection" };
        }

        private static TypeModel Model(string kind)
        {
            switch (kind)
            {
                case "persisted":
                    return CompileAndVerify(nameof(InterleavedRepeatedEmit));
                case "in-place":
                    var model = RuntimeTypeModel.Create();
                    model.AutoCompile = true;
                    return model;
                case "reflection":
                    var reflection = RuntimeTypeModel.Create();
                    reflection.AutoCompile = false;
                    return reflection;
                default:
                    throw new ArgumentOutOfRangeException(nameof(kind));
            }
        }

        private static byte[] Interleaved(int field, params int[] values)
        {
            var ms = new MemoryStream();
            foreach (var value in values)
            {
                ms.WriteByte((byte)(field << 3));
                ms.WriteByte((byte)value); // values below 128
                ms.WriteByte(0x78); // field 15, varint 1, between every element
                ms.WriteByte(0x01);
            }
            return ms.ToArray();
        }

        private static byte[] InterleavedStrings(int field, params string[] values)
        {
            var ms = new MemoryStream();
            foreach (var value in values)
            {
                ms.WriteByte((byte)((field << 3) | 2));
                ms.WriteByte((byte)value.Length); // short ASCII
                foreach (char c in value) ms.WriteByte((byte)c);
                ms.WriteByte(0x78);
                ms.WriteByte(0x01);
            }
            return ms.ToArray();
        }

        private static byte[] Concat(params byte[][] parts) => parts.SelectMany(x => x).ToArray();

        private static T Read<T>(TypeModel model, byte[] payload, T into = default)
            => model.Deserialize<T>(new ReadOnlyMemory<byte>(payload), into);

        [Fact]
        public void PersistedModelVerifies() => CompileAndVerify(nameof(PersistedModelVerifies));

        [Theory, MemberData(nameof(Models))]
        public void PlainContract(string kind)
        {
            var model = Model(kind);
            var payload = Concat(
                Interleaved(1, 1, 2, 3), Interleaved(2, 4, 5), Interleaved(3, 6, 7),
                Interleaved(4, 1, 2, 3), Interleaved(5, 8, 9), Interleaved(6, 10, 11),
                InterleavedStrings(7, "a", "b"), Interleaved(1, 12));
            var value = Read(model, payload, new Plain { Overwrite = new List<int> { 99 } });

            Assert.Equal(new[] { 1, 2, 3, 12 }, value.Property);
            Assert.Equal(new[] { 4, 5 }, value.Field);
            Assert.Equal(new[] { 6, 7 }, value.Overwrite); // cleared once, not once per run
            Assert.Equal(Read<Plain>(model, new byte[] { 0x20, 1, 0x20, 2, 0x20, 3 }).Stack.ToArray(), value.Stack.ToArray());
            Assert.Equal(new[] { 8, 9 }, value.Flagged);
            Assert.True(value.FlaggedSpecified);
            Assert.Equal(new[] { 10, 11 }, value.GetterOnly);
            Assert.Equal(new[] { "a", "b" }, value.Strings);
        }

        [Theory, MemberData(nameof(Models))]
        public void AbsentFieldsLeaveMembersUntouched(string kind)
        {
            var value = Read(Model(kind), new byte[] { 0x78, 0x01 }, new Plain { Property = new[] { 9 }, Overwrite = new List<int> { 8 } });
            Assert.Equal(new[] { 9 }, value.Property);
            Assert.Equal(new[] { 8 }, value.Overwrite);
            Assert.False(value.FlaggedSpecified);
        }

        [Theory, MemberData(nameof(Models))]
        public void Inheritance(string kind)
        {
            // the derived layer is a nested message, so its collector lives and completes inside it
            var derived = Interleaved(1, 4, 5, 6);
            var ms = new MemoryStream();
            ms.Write(Interleaved(1, 1, 2), 0, 4 * 2);
            ms.WriteByte(0x52); // field 10, length-prefixed: the sub-type
            ms.WriteByte((byte)derived.Length);
            ms.Write(derived, 0, derived.Length);
            ms.Write(Interleaved(1, 3), 0, 4);

            var value = Assert.IsType<Derived>(Read<Base>(Model(kind), ms.ToArray()));
            Assert.Equal(new[] { 1, 2, 3 }, value.BaseValues);
            Assert.Equal(new[] { 4, 5, 6 }, value.DerivedValues);
        }

        [Theory, MemberData(nameof(Models))]
        public void Struct(string kind)
            => Assert.Equal(new[] { 1, 2, 3 }, Read<Value>(Model(kind), Interleaved(1, 1, 2, 3)).Values);

        [Theory, MemberData(nameof(Models))]
        public void AutoTuple(string kind)
        {
            // a tuple's members are numbered by constructor position, so field 2 is Separator:
            // interleave the array with it, last value winning
            byte[] tuple = { 0x08, 1, 0x10, 5, 0x08, 2, 0x10, 6, 0x08, 3 };
            var payload = Concat(new byte[] { 0x0A, (byte)tuple.Length }, tuple);
            var value = Read<TupleHolder>(Model(kind), payload);
            Assert.Equal(new[] { 1, 2, 3 }, value.Tuple.Values);
            Assert.Equal(6, value.Tuple.Separator);
        }
    }
}
