using ProtoBuf.Meta;
using System;
using System.Buffers;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Xunit;

namespace ProtoBuf.Test
{
    public class BytesAliasingTests
    {
        [ProtoContract]
        public class Envelope
        {
            [ProtoMember(1)]
            public uint PayloadType { get; set; }

            [ProtoMember(2)]
            public ReadOnlyMemory<byte> Payload { get; set; }
        }

        [ProtoContract]
        public class Outer
        {
            [ProtoMember(1)]
            public Envelope Inner { get; set; }
        }

        private sealed class Segment : ReadOnlySequenceSegment<byte>
        {
            public Segment(ReadOnlyMemory<byte> memory, long runningIndex)
            {
                Memory = memory;
                RunningIndex = runningIndex;
            }

            public void SetNext(Segment next) => Next = next;
        }

        private static byte[] CreatePayload(int length)
            => Enumerable.Range(0, length).Select(i => (byte)(i * 7)).ToArray();

        private static byte[] Serialize<T>(T value)
        {
            using var stream = new MemoryStream();
            Serializer.Serialize(stream, value);
            return stream.ToArray();
        }

        // field 1 takes 2 bytes and the field 2 header 3, so the payload starts at offset 5
        private static byte[] CreateWire(int payloadLength)
            => Serialize(new Envelope { PayloadType = 42, Payload = CreatePayload(payloadLength) });

        private static RuntimeTypeModel CreateModel(bool aliasBytes, bool compileInPlace = false)
        {
            var model = RuntimeTypeModel.Create();
            model.AliasBytes = aliasBytes;
            model.Add(typeof(Envelope), true);
            model.Add(typeof(Outer), true);
            if (compileInPlace) model.CompileInPlace();
            return model;
        }

        private static ReadOnlySequence<byte> CreateSequence(byte[] wire, int split)
        {
            var first = new Segment(new ReadOnlyMemory<byte>(wire, 0, split), 0);
            var last = new Segment(new ReadOnlyMemory<byte>(wire, split, wire.Length - split), split);
            first.SetNext(last);
            return new ReadOnlySequence<byte>(first, 0, last, last.Memory.Length);
        }

        private static bool IsSliceOf(ReadOnlyMemory<byte> value, byte[] source)
            => MemoryMarshal.TryGetArray(value, out var segment) && ReferenceEquals(segment.Array, source);

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void CopiesByDefault(bool compileInPlace)
        {
            var wire = CreateWire(300);

            var envelope = CreateModel(aliasBytes: false, compileInPlace).Deserialize<Envelope>(new ReadOnlyMemory<byte>(wire));

            Assert.Equal(CreatePayload(300), envelope.Payload.ToArray());
            Assert.False(IsSliceOf(envelope.Payload, wire));
        }

        [Theory]
        [InlineData(1, false)]
        [InlineData(300, false)]
        [InlineData(300, true)]
        [InlineData(100_000, false)]
        [InlineData(100_000, true)]
        public void AliasesWhenTheModelAllowsIt(int payloadLength, bool compileInPlace)
        {
            var wire = CreateWire(payloadLength);

            var envelope = CreateModel(aliasBytes: true, compileInPlace).Deserialize<Envelope>(new ReadOnlyMemory<byte>(wire));

            Assert.Equal(CreatePayload(payloadLength), envelope.Payload.ToArray());
            Assert.True(IsSliceOf(envelope.Payload, wire));
        }

        [Fact]
        public void CompiledModelsKeepTheOption()
        {
            var wire = CreateWire(300);
            var compiled = CreateModel(aliasBytes: true).Compile();

            var envelope = compiled.Deserialize<Envelope>(new ReadOnlyMemory<byte>(wire));

            Assert.Equal(TypeModel.TypeModelOptions.AliasBytes, compiled.Options & TypeModel.TypeModelOptions.AliasBytes);
            Assert.True(IsSliceOf(envelope.Payload, wire));
        }

        [Fact]
        public void AliasesWhenTheStateAllowsIt()
        {
            var wire = CreateWire(300);
            var state = ProtoReader.State.Create(new ReadOnlyMemory<byte>(wire), CreateModel(aliasBytes: false), null);
            try
            {
                state.AliasBytes = true;
                var envelope = state.DeserializeRoot<Envelope>(null);

                Assert.True(IsSliceOf(envelope.Payload, wire));
            }
            finally
            {
                state.Dispose();
            }
        }

        [Fact]
        public void CopiesWhenTheStateDisallowsIt()
        {
            var wire = CreateWire(300);
            var state = ProtoReader.State.Create(new ReadOnlyMemory<byte>(wire), CreateModel(aliasBytes: true), null);
            try
            {
                state.AliasBytes = false;
                var envelope = state.DeserializeRoot<Envelope>(null);

                Assert.False(IsSliceOf(envelope.Payload, wire));
            }
            finally
            {
                state.Dispose();
            }
        }

        [Fact]
        public void AliasesInsideNestedMessages()
        {
            var wire = Serialize(new Outer { Inner = new Envelope { PayloadType = 7, Payload = CreatePayload(300) } });

            var outer = CreateModel(aliasBytes: true).Deserialize<Outer>(new ReadOnlyMemory<byte>(wire));

            Assert.Equal(CreatePayload(300), outer.Inner.Payload.ToArray());
            Assert.True(IsSliceOf(outer.Inner.Payload, wire));
        }

        [Fact]
        public void CopiesFromStreams()
        {
            var wire = CreateWire(300);

            var envelope = CreateModel(aliasBytes: true).Deserialize<Envelope>(new MemoryStream(wire));

            Assert.Equal(CreatePayload(300), envelope.Payload.ToArray());
            Assert.False(IsSliceOf(envelope.Payload, wire));
        }

        [Fact]
        public void CopiesFromSpans()
        {
            var wire = CreateWire(300);

            var envelope = CreateModel(aliasBytes: true).Deserialize<Envelope>(new ReadOnlySpan<byte>(wire));

            // an alias of the pinned span would be backed by the pooled FixedMemoryManager, not by an array
            Assert.True(MemoryMarshal.TryGetArray(envelope.Payload, out var segment));
            Assert.NotSame(wire, segment.Array);
            Assert.Equal(CreatePayload(300), envelope.Payload.ToArray());
        }

        [Theory]
        [InlineData(100, false)]
        [InlineData(5, true)]
        public void AliasesOnlyWithinOneSegment(int split, bool aliased)
        {
            var wire = CreateWire(300);

            var envelope = CreateModel(aliasBytes: true).Deserialize<Envelope>(CreateSequence(wire, split));

            Assert.Equal(CreatePayload(300), envelope.Payload.ToArray());
            Assert.Equal(aliased, IsSliceOf(envelope.Payload, wire));
        }

        [Fact]
        public void AppendsRepeatedPayloadsLikeTheCopyingPath()
        {
            var wire = CreateWire(3).Concat(Serialize(new Envelope { Payload = new byte[] { 9, 8 } })).ToArray();

            var copied = CreateModel(aliasBytes: false).Deserialize<Envelope>(new ReadOnlyMemory<byte>(wire));
            var aliased = CreateModel(aliasBytes: true).Deserialize<Envelope>(new ReadOnlyMemory<byte>(wire));

            Assert.Equal(5, copied.Payload.Length);
            Assert.Equal(copied.Payload.ToArray(), aliased.Payload.ToArray());
        }

        [Theory]
        [InlineData(300, 200)]
        [InlineData(100_000, 50_000)]
        public void ReportsTruncationLikeTheCopyingPath(int payloadLength, int keptBytes)
        {
            var wire = CreateWire(payloadLength).Take(keptBytes).ToArray();

            var copying = Record.Exception(() => CreateModel(aliasBytes: false).Deserialize<Envelope>(new ReadOnlyMemory<byte>(wire)));
            var aliasing = Record.Exception(() => CreateModel(aliasBytes: true).Deserialize<Envelope>(new ReadOnlyMemory<byte>(wire)));

            Assert.NotNull(copying);
            Assert.Equal(copying.GetType(), aliasing?.GetType());
            Assert.Equal(copying.Message, aliasing.Message);
        }

        [Fact]
        public void ReportsNestedOverrunLikeTheCopyingPath()
        {
            // Outer.Inner declares 4 bytes, but its payload field claims 40 000 bytes that the source does hold
            var header = new byte[] { 0x0A, 0x04, 0x12, 0xC0, 0xB8, 0x02 };
            var wire = header.Concat(CreatePayload(40_000)).ToArray();

            var copying = Record.Exception(() => CreateModel(aliasBytes: false).Deserialize<Outer>(new ReadOnlyMemory<byte>(wire)));
            var aliasing = Record.Exception(() => CreateModel(aliasBytes: true).Deserialize<Outer>(new ReadOnlyMemory<byte>(wire)));

            Assert.NotNull(copying);
            Assert.Equal(copying.GetType(), aliasing?.GetType());
            Assert.Equal(copying.Message, aliasing.Message);
        }
    }
}
