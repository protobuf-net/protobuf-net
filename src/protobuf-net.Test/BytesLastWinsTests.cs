using ProtoBuf.Meta;
using System;
using System.IO;
using System.Text;
using Xunit;

namespace ProtoBuf.Test
{
    /// <summary>
    /// v4: a singular "bytes" member that occurs more than once keeps the LAST value, as .proto
    /// specifies and as Google's implementations do; protobuf-net 3.x appended. OverwriteList = false
    /// still asks for appending, and OverwriteList = true is unchanged.
    /// </summary>
    public class BytesLastWinsTests
    {
        // field 1, "ab", then field 1 again, "cd"
        private static readonly byte[] TwoOccurrences = { 0x0A, 0x02, (byte)'a', (byte)'b', 0x0A, 0x02, (byte)'c', (byte)'d' };

        public enum Mode { Runtime, CompileInPlace, Compile }

        private static TypeModel Model<T>(Mode mode, Action<RuntimeTypeModel> configure = null)
        {
            var model = RuntimeTypeModel.Create();
            model.AutoCompile = false;
            if (configure is null) model.Add(typeof(T), true);
            else configure(model);
            switch (mode)
            {
                case Mode.CompileInPlace: model.CompileInPlace(); return model;
                case Mode.Compile: return model.Compile();
                default: return model;
            }
        }

        private static T Read<T>(TypeModel model, T existing = default)
        {
            using var ms = new MemoryStream(TwoOccurrences);
            return existing is null ? model.Deserialize<T>(ms) : (T)model.Deserialize(ms, (object)existing, typeof(T));
        }

        private static string Text(byte[] value) => value is null ? null : Encoding.ASCII.GetString(value);
        private static string Text(ArraySegment<byte> value) => value.Array is null ? null : Encoding.ASCII.GetString(value.Array, value.Offset, value.Count);
        private static string Text(ReadOnlyMemory<byte> value) => Encoding.ASCII.GetString(value.ToArray());

        [ProtoContract] public class Unstated { [ProtoMember(1)] public byte[] Value { get; set; } }
        [ProtoContract] public class Appends { [ProtoMember(1, OverwriteList = false)] public byte[] Value { get; set; } }
        [ProtoContract] public class Replaces { [ProtoMember(1, OverwriteList = true)] public byte[] Value { get; set; } }
        [ProtoContract] public class UnstatedSegment { [ProtoMember(1)] public ArraySegment<byte> Value { get; set; } }
        [ProtoContract] public class AppendsSegment { [ProtoMember(1, OverwriteList = false)] public ArraySegment<byte> Value { get; set; } }
        [ProtoContract] public class UnstatedMemory { [ProtoMember(1)] public Memory<byte> Value { get; set; } }
        [ProtoContract] public class UnstatedReadOnlyMemory { [ProtoMember(1)] public ReadOnlyMemory<byte> Value { get; set; } }
        [ProtoContract] public class AppendsReadOnlyMemory { [ProtoMember(1, OverwriteList = false)] public ReadOnlyMemory<byte> Value { get; set; } }

        [ProtoContract, ProtoPartialMember(1, nameof(Value))] public class PartialUnstated { public byte[] Value { get; set; } }
        [ProtoContract, ProtoPartialMember(1, nameof(Value), OverwriteList = false)] public class PartialAppends { public byte[] Value { get; set; } }

        public class Plain { public byte[] Value { get; set; } }

        [Theory, InlineData(Mode.Runtime), InlineData(Mode.CompileInPlace), InlineData(Mode.Compile)]
        public void UnstatedKeepsTheLastValue(Mode mode)
            => Assert.Equal("cd", Text(Read<Unstated>(Model<Unstated>(mode)).Value));

        [Theory, InlineData(Mode.Runtime), InlineData(Mode.CompileInPlace), InlineData(Mode.Compile)]
        public void ExplicitFalseAppends(Mode mode)
            => Assert.Equal("abcd", Text(Read<Appends>(Model<Appends>(mode)).Value));

        [Theory, InlineData(Mode.Runtime), InlineData(Mode.CompileInPlace), InlineData(Mode.Compile)]
        public void ExplicitTrueKeepsTheLastValue(Mode mode)
            => Assert.Equal("cd", Text(Read<Replaces>(Model<Replaces>(mode)).Value));

        // merging into an existing instance replaces its value too, where 3.x appended to it
        [Theory, InlineData(Mode.Runtime), InlineData(Mode.CompileInPlace), InlineData(Mode.Compile)]
        public void UnstatedReplacesAnExistingValue(Mode mode)
            => Assert.Equal("cd", Text(Read(Model<Unstated>(mode), new Unstated { Value = Encoding.ASCII.GetBytes("xy") }).Value));

        [Theory, InlineData(Mode.Runtime), InlineData(Mode.CompileInPlace), InlineData(Mode.Compile)]
        public void ExplicitFalseAppendsToAnExistingValue(Mode mode)
            => Assert.Equal("xyabcd", Text(Read(Model<Appends>(mode), new Appends { Value = Encoding.ASCII.GetBytes("xy") }).Value));

        // the struct shapes: replacing passes default(T), which the compiled path got wrong
        // (invalid IL) while replace was opt-in
        [Theory, InlineData(Mode.Runtime), InlineData(Mode.CompileInPlace), InlineData(Mode.Compile)]
        public void StructShapesKeepTheLastValue(Mode mode)
        {
            Assert.Equal("cd", Text(Read<UnstatedSegment>(Model<UnstatedSegment>(mode)).Value));
            Assert.Equal("cd", Text((ReadOnlyMemory<byte>)Read<UnstatedMemory>(Model<UnstatedMemory>(mode)).Value));
            Assert.Equal("cd", Text(Read<UnstatedReadOnlyMemory>(Model<UnstatedReadOnlyMemory>(mode)).Value));
        }

        [Theory, InlineData(Mode.Runtime), InlineData(Mode.CompileInPlace), InlineData(Mode.Compile)]
        public void StructShapesAppendWhenAsked(Mode mode)
        {
            Assert.Equal("abcd", Text(Read<AppendsSegment>(Model<AppendsSegment>(mode)).Value));
            Assert.Equal("abcd", Text(Read<AppendsReadOnlyMemory>(Model<AppendsReadOnlyMemory>(mode)).Value));
        }

        [Theory, InlineData(Mode.Runtime), InlineData(Mode.CompileInPlace), InlineData(Mode.Compile)]
        public void PartialMemberFollowsTheSameRule(Mode mode)
        {
            Assert.Equal("cd", Text(Read<PartialUnstated>(Model<PartialUnstated>(mode)).Value));
            Assert.Equal("abcd", Text(Read<PartialAppends>(Model<PartialAppends>(mode)).Value));
        }

        // a member added through the runtime API states nothing, so it replaces; setting
        // ValueMember.OverwriteList = false asks for appending
        [Theory, InlineData(Mode.Runtime), InlineData(Mode.CompileInPlace), InlineData(Mode.Compile)]
        public void RuntimeApiMember(Mode mode)
        {
            var unstated = Model<Plain>(mode, model => model.Add(typeof(Plain), false).Add(1, nameof(Plain.Value)));
            Assert.Equal("cd", Text(Read<Plain>(unstated).Value));

            var appends = Model<Plain>(mode, model => model.Add(typeof(Plain), false).AddField(1, nameof(Plain.Value)).OverwriteList = false);
            Assert.Equal("abcd", Text(Read<Plain>(appends).Value));
        }

        [Fact]
        public void OverwriteListStillReportsWhatWasSet()
        {
            // the public getter reports the stated value; the bytes default is applied when the
            // serializer is built, so it does not show here
            var vm = RuntimeTypeModel.Create().Add(typeof(Plain), false).AddField(1, nameof(Plain.Value));
            Assert.False(vm.OverwriteList);
            vm.OverwriteList = true;
            Assert.True(vm.OverwriteList);
        }
    }
}
