using ProtoBuf.Meta;
using System;
using System.IO;
using System.Text;
using Xunit;

namespace ProtoBuf.Test.Issues
{
    /// <summary>
    /// #1430: OverwriteList = true on a struct-shaped bytes member emitted invalid IL in a compiled
    /// model, because the replace path loaded null where it needed default(T).
    /// </summary>
    public class Issue1430
    {
        // field 1, "ab", then field 1 again, "cd"; OverwriteList = true keeps the last
        private static readonly byte[] TwoOccurrences = { 0x0A, 0x02, (byte)'a', (byte)'b', 0x0A, 0x02, (byte)'c', (byte)'d' };

        public enum Mode { Runtime, CompileInPlace, Compile }

        [ProtoContract] public class Segment { [ProtoMember(1, OverwriteList = true)] public ArraySegment<byte> Value { get; set; } }
        [ProtoContract] public class Mem { [ProtoMember(1, OverwriteList = true)] public Memory<byte> Value { get; set; } }
        [ProtoContract] public class ReadOnlyMem { [ProtoMember(1, OverwriteList = true)] public ReadOnlyMemory<byte> Value { get; set; } }

        private static T Read<T>(Mode mode)
        {
            var model = RuntimeTypeModel.Create();
            model.AutoCompile = false;
            model.Add(typeof(T), true);
            TypeModel used = mode switch
            {
                Mode.Compile => model.Compile(),
                Mode.CompileInPlace => Prepare(model),
                _ => model,
            };
            using var ms = new MemoryStream(TwoOccurrences);
            return used.Deserialize<T>(ms);

            static TypeModel Prepare(RuntimeTypeModel model)
            {
                model.CompileInPlace();
                return model;
            }
        }

        private static string Text(ReadOnlyMemory<byte> value) => Encoding.ASCII.GetString(value.ToArray());

        [Theory, InlineData(Mode.Runtime), InlineData(Mode.CompileInPlace), InlineData(Mode.Compile)]
        public void ArraySegmentKeepsTheLastValue(Mode mode)
        {
            var value = Read<Segment>(mode).Value;
            Assert.Equal("cd", Encoding.ASCII.GetString(value.Array, value.Offset, value.Count));
        }

        [Theory, InlineData(Mode.Runtime), InlineData(Mode.CompileInPlace), InlineData(Mode.Compile)]
        public void MemoryKeepsTheLastValue(Mode mode)
            => Assert.Equal("cd", Text(Read<Mem>(mode).Value));

        [Theory, InlineData(Mode.Runtime), InlineData(Mode.CompileInPlace), InlineData(Mode.Compile)]
        public void ReadOnlyMemoryKeepsTheLastValue(Mode mode)
            => Assert.Equal("cd", Text(Read<ReadOnlyMem>(mode).Value));
    }
}
