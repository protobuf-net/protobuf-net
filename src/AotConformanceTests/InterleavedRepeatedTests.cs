using AotFixtures.Interleaved;
using ProtoBuf.Meta;
using System;
using System.IO;
using System.Linq;
using Xunit;

namespace ProtoBuf.AotConformance
{
    /// <summary>
    /// A repeated field whose elements are not contiguous on the wire - other fields between them,
    /// which the format allows. Every path - the generated model, both ref-emit paths and the
    /// reflection path - collects every run and builds the collection once per message.
    /// </summary>
    /// <remarks>
    /// The differential suite cannot see most of this: it concatenates sample payloads, which
    /// interleaves only the members that appear in more than one sample.
    /// <para>
    /// Note that "<c>RuntimeTypeModel.Create()</c>" alone is a different path in Debug and Release:
    /// <see cref="RuntimeTypeModel.AutoCompile"/> is off by default in a DEBUG build of protobuf-net,
    /// which selects the reflection path. That is why every model here states which it is.
    /// </para>
    /// </remarks>
    public class InterleavedRepeatedTests
    {
        public enum Path
        {
            Generated,
            CompiledInPlace, // RuntimeTypeModel, AutoCompile: each type emitted on first use
            Compiled,        // RuntimeTypeModel.Compile(): a standalone emitted model
            Reflection,      // RuntimeTypeModel, AutoCompile off: no emit at all
        }

        public static TheoryData<Path> Paths => new() { Path.Generated, Path.CompiledInPlace, Path.Compiled, Path.Reflection };

        private static TypeModel Model(Path path)
        {
            switch (path)
            {
                case Path.Generated:
                    return InterleavedModel.Instance;
                case Path.CompiledInPlace:
                    var model = RuntimeTypeModel.Create();
                    model.AutoCompile = true;
                    return model;
                case Path.Compiled:
                    var source = RuntimeTypeModel.Create();
                    source.Add(typeof(Holder));
                    return source.Compile();
                case Path.Reflection:
                    var reflection = RuntimeTypeModel.Create();
                    reflection.AutoCompile = false;
                    return reflection;
                default:
                    throw new ArgumentOutOfRangeException(nameof(path));
            }
        }

        // field 15, varint 1: a field the reader has to step over between elements
        private static readonly byte[] Separator = [0x78, 0x01];

        private static byte[] Interleaved(int field, params int[] values)
        {
            var ms = new MemoryStream();
            foreach (var value in values)
            {
                ms.WriteByte((byte)(field << 3)); // varint wire type
                WriteVarint(ms, (uint)value);
                ms.Write(Separator, 0, Separator.Length);
            }
            return ms.ToArray();
        }

        private static void WriteVarint(Stream stream, uint value)
        {
            while (value >= 0x80)
            {
                stream.WriteByte((byte)(value | 0x80));
                value >>= 7;
            }
            stream.WriteByte((byte)value);
        }

        private static Holder Read(TypeModel model, byte[] payload, Holder into = null)
            => model.Deserialize<Holder>(new ReadOnlyMemory<byte>(payload), into);

        [Theory, MemberData(nameof(Paths))]
        public void InterleavedArrayKeepsEveryElementInOrder(Path path)
            => Assert.Equal([1, 2, 3, 4, 5], Read(Model(path), Interleaved(1, 1, 2, 3, 4, 5)).Array);

        [Theory, MemberData(nameof(Paths))]
        public void InterleavedImmutableArrayKeepsEveryElementInOrder(Path path)
            => Assert.Equal([1, 2, 3], Read(Model(path), Interleaved(2, 1, 2, 3)).Immutable);

        [Theory, MemberData(nameof(Paths))]
        public void InterleavedElementsMergeOntoExistingContents(Path path)
            => Assert.Equal([9, 1, 2], Read(Model(path), Interleaved(1, 1, 2), new Holder { Array = [9] }).Array);

        [Theory]
        [InlineData(Path.Generated, 1)] // int[]
        [InlineData(Path.Generated, 2)] // ImmutableArray<int>
        [InlineData(Path.CompiledInPlace, 1)]
        [InlineData(Path.CompiledInPlace, 2)]
        [InlineData(Path.Compiled, 1)]
        [InlineData(Path.Compiled, 2)]
        [InlineData(Path.Reflection, 1)]
        [InlineData(Path.Reflection, 2)]
        public void InterleavedArrayReadIsLinear(Path path, int field)
        {
            // one element per run: per-run building copies the whole array every time, which for
            // 20,000 ints is ~800 MB of copying; built once, it is the final array plus pooled
            // scratch space, which is returned
            const int Count = 20_000;
            var model = Model(path);
            var payload = Interleaved(field, Enumerable.Range(1, Count).ToArray());
            Read(model, payload); // warm up: JIT, compilation, serializer caches, the array pool

            long before = GC.GetAllocatedBytesForCurrentThread();
            var value = Read(model, payload);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

            Assert.Equal(Count, field == 1 ? value.Array.Length : value.Immutable.Length);
            Assert.True(allocated < 2 * 1024 * 1024, $"allocated {allocated:N0} bytes reading {Count:N0} interleaved elements");
        }

        [Theory, MemberData(nameof(Paths))]
        public void OverwriteListClearsOncePerMessage(Path path)
        {
            // the existing contents are replaced by everything the message carries
            Assert.Equal([1, 2, 3], Read(Model(path), Interleaved(4, 1, 2, 3), new Holder { Overwrite = [9] }).Overwrite);
        }

        [Theory, MemberData(nameof(Paths))]
        public void StackOrderDoesNotDependOnHowTheRunsAreSplit(Path path)
        {
            // the same three elements, as one run and as three
            byte[] contiguous = [0x28, 0x01, 0x28, 0x02, 0x28, 0x03];
            var model = Model(path);
            Assert.Equal(Read(model, contiguous).Stack.ToArray(), Read(model, Interleaved(5, 1, 2, 3)).Stack.ToArray());
        }

        [Theory, MemberData(nameof(Paths))]
        public void AbsentFieldLeavesMemberUntouched(Path path)
        {
            var value = Read(Model(path), Separator, new Holder { Array = [9], Immutable = [8], Overwrite = [7] });
            Assert.Equal([9], value.Array);
            Assert.Equal([8], value.Immutable);
            Assert.Equal([7], value.Overwrite); // OverwriteList clears only when the field is present
        }

        [Theory, MemberData(nameof(Paths))]
        public void ReadThatThrowsLeavesTheNextReadCorrect(Path path)
        {
            // a read that fails part-way has collected elements it never completes; whatever it rented
            // must not leak into the next read on the same thread
            var model = Model(path);
            var payload = Interleaved(1, 1, 2, 3);
            var truncated = new byte[payload.Length + 2];
            payload.CopyTo(truncated, 0);
            truncated[payload.Length] = 0x0A; // field 1, length-prefixed...
            truncated[payload.Length + 1] = 0x05; // ...claiming 5 bytes that are not there
            Assert.ThrowsAny<Exception>(() => Read(model, truncated));

            Assert.Equal([7, 8], Read(model, Interleaved(1, 7, 8)).Array);
            Assert.Equal([1, 2, 3], Read(model, payload).Array);
        }
    }
}
