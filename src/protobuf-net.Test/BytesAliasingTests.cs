using ProtoBuf.Meta;
using ProtoBuf.Serializers;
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

        [ProtoContract]
        public class WritableShapes
        {
            [ProtoMember(1)]
            public byte[] ArrayPayload { get; set; }

            [ProtoMember(2)]
            public Memory<byte> MemoryPayload { get; set; }

            [ProtoMember(3)]
            public ArraySegment<byte> SegmentPayload { get; set; }
        }

        public enum ModelKind
        {
            Reflection,
            CompileInPlace,
            Compile,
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

        private sealed class CountingConverter : IMemoryConverter<ReadOnlyMemory<byte>, byte>
        {
            private static IMemoryConverter<ReadOnlyMemory<byte>, byte> Default => DefaultMemoryConverter<byte>.Instance;

            public int Expansions { get; private set; }

            public ReadOnlyMemory<byte> NonNull(in ReadOnlyMemory<byte> value) => Default.NonNull(value);

            public int GetLength(in ReadOnlyMemory<byte> value) => Default.GetLength(value);

            public Memory<byte> GetMemory(in ReadOnlyMemory<byte> value) => Default.GetMemory(value);

            public Memory<byte> Expand(ISerializationContext context, ref ReadOnlyMemory<byte> value, int additionalCapacity)
            {
                Expansions++;
                return Default.Expand(context, ref value, additionalCapacity);
            }
        }

        private static byte[] CreatePayload(int length)
            => Enumerable.Range(0, length).Select(i => (byte)(i * 7)).ToArray();

        private static byte[] Serialize<T>(T value)
        {
            using var stream = new MemoryStream();
            Serializer.Serialize(stream, value);
            return stream.ToArray();
        }

        private const int PayloadOffsetInWire = 5;

        private static byte[] CreateWire(int payloadLength)
            => Serialize(new Envelope { PayloadType = 42, Payload = CreatePayload(payloadLength) });

        private static TypeModel CreateModel(ModelKind kind = ModelKind.Reflection)
        {
            var model = RuntimeTypeModel.Create();
            model.AutoCompile = false;
            model.Add(typeof(Envelope), true);
            model.Add(typeof(Outer), true);
            model.Add(typeof(WritableShapes), true);
            switch (kind)
            {
                case ModelKind.CompileInPlace:
                    model.CompileInPlace();
                    return model;
                case ModelKind.Compile:
                    return model.Compile();
                default:
                    return model;
            }
        }

        private static ReadOnlySequence<byte> CreateSequence(byte[] wire, int split)
        {
            var first = new Segment(new ReadOnlyMemory<byte>(wire, 0, split), 0);
            var last = new Segment(new ReadOnlyMemory<byte>(wire, split, wire.Length - split), split);
            first.SetNext(last);
            return new ReadOnlySequence<byte>(first, 0, last, last.Memory.Length);
        }

        private static T DeserializeAliasing<T>(TypeModel model, ReadOnlySequence<byte> source, T value = default)
        {
            var state = ProtoReader.State.Create(source, model);
            try
            {
                state.AliasBytes = true;
                return state.DeserializeRoot(value);
            }
            finally
            {
                state.Dispose();
            }
        }

        private static T DeserializeAliasing<T>(TypeModel model, byte[] wire, T value = default)
            => DeserializeAliasing(model, new ReadOnlySequence<byte>(wire), value);

        private static bool IsSliceOf(ReadOnlyMemory<byte> value, byte[] source)
            => MemoryMarshal.TryGetArray(value, out var segment) && ReferenceEquals(segment.Array, source);

        [Theory]
        [InlineData(ModelKind.Reflection)]
        [InlineData(ModelKind.CompileInPlace)]
        [InlineData(ModelKind.Compile)]
        public void CopiesUnlessTheOperationOptsIn(ModelKind kind)
        {
            var wire = CreateWire(300);

            var envelope = CreateModel(kind).Deserialize<Envelope>(new ReadOnlyMemory<byte>(wire));

            Assert.Equal(CreatePayload(300), envelope.Payload.ToArray());
            Assert.False(IsSliceOf(envelope.Payload, wire));
        }

        [Theory]
        [InlineData(1, ModelKind.Reflection)]
        [InlineData(300, ModelKind.Reflection)]
        [InlineData(300, ModelKind.CompileInPlace)]
        [InlineData(300, ModelKind.Compile)]
        [InlineData(100_000, ModelKind.Reflection)]
        [InlineData(100_000, ModelKind.CompileInPlace)]
        public void AliasesWhenTheOperationOptsIn(int payloadLength, ModelKind kind)
        {
            var wire = CreateWire(payloadLength);

            var envelope = DeserializeAliasing<Envelope>(CreateModel(kind), wire);

            Assert.Equal(CreatePayload(payloadLength), envelope.Payload.ToArray());
            Assert.True(IsSliceOf(envelope.Payload, wire));
        }

        [Fact]
        public void OptInDoesNotCarryOverToTheNextOperationOnThePooledReader()
        {
            var model = CreateModel();
            var wire = CreateWire(300);
            DeserializeAliasing<Envelope>(model, wire);

            var envelope = model.Deserialize<Envelope>(new ReadOnlyMemory<byte>(wire));

            Assert.False(IsSliceOf(envelope.Payload, wire));
        }

        [Fact]
        public void AliasesInsideNestedMessages()
        {
            var wire = Serialize(new Outer { Inner = new Envelope { PayloadType = 7, Payload = CreatePayload(300) } });

            var outer = DeserializeAliasing<Outer>(CreateModel(), wire);

            Assert.Equal(CreatePayload(300), outer.Inner.Payload.ToArray());
            Assert.True(IsSliceOf(outer.Inner.Payload, wire));
        }

        [Fact]
        public void CopiesFromStreams()
        {
            var wire = CreateWire(300);
            Envelope envelope;
            var state = ProtoReader.State.Create(new MemoryStream(wire), CreateModel());
            try
            {
                state.AliasBytes = true;
                envelope = state.DeserializeRoot<Envelope>();
            }
            finally
            {
                state.Dispose();
            }

            Assert.Equal(CreatePayload(300), envelope.Payload.ToArray());
            Assert.False(IsSliceOf(envelope.Payload, wire));
        }

        [Theory]
        [InlineData(100, false)]
        [InlineData(PayloadOffsetInWire, true)]
        public void AliasesOnlyWithinOneSegment(int split, bool aliased)
        {
            var wire = CreateWire(300);

            var envelope = DeserializeAliasing<Envelope>(CreateModel(), CreateSequence(wire, split));

            Assert.Equal(CreatePayload(300), envelope.Payload.ToArray());
            Assert.Equal(aliased, IsSliceOf(envelope.Payload, wire));
        }

        [Theory]
        [InlineData(ModelKind.Reflection)]
        [InlineData(ModelKind.CompileInPlace)]
        [InlineData(ModelKind.Compile)]
        public void CopiesWritableShapes(ModelKind kind)
        {
            var payload = CreatePayload(300);
            var wire = Serialize(new WritableShapes { ArrayPayload = payload, MemoryPayload = payload, SegmentPayload = new ArraySegment<byte>(payload) });

            var shapes = DeserializeAliasing<WritableShapes>(CreateModel(kind), wire);

            Assert.Equal(payload, shapes.ArrayPayload);
            Assert.Equal(payload, shapes.MemoryPayload.ToArray());
            Assert.Equal(payload, shapes.SegmentPayload.ToArray());
            Assert.False(IsSliceOf(shapes.MemoryPayload, wire));
            Assert.NotSame(wire, shapes.SegmentPayload.Array);
        }

        [Fact]
        public void CopiesThroughACustomConverter()
        {
            var wire = CreateWire(300);
            var converter = new CountingConverter();
            ReadOnlyMemory<byte> payload;
            var state = ProtoReader.State.Create(new ReadOnlyMemory<byte>(wire), CreateModel());
            try
            {
                state.AliasBytes = true;
                Assert.Equal(1, state.ReadFieldHeader());
                state.SkipField();
                Assert.Equal(2, state.ReadFieldHeader());
                payload = state.AppendBytes(default(ReadOnlyMemory<byte>), converter);
            }
            finally
            {
                state.Dispose();
            }

            Assert.Equal(CreatePayload(300), payload.ToArray());
            Assert.Equal(1, converter.Expansions);
            Assert.False(IsSliceOf(payload, wire));
        }

        [Theory]
        [InlineData(ModelKind.Reflection)]
        [InlineData(ModelKind.CompileInPlace)]
        [InlineData(ModelKind.Compile)]
        public void CopiesWhenMergingIntoAPopulatedMember(ModelKind kind)
        {
            var model = CreateModel(kind);
            var wire = CreateWire(300);

            var copied = model.Deserialize(new ReadOnlyMemory<byte>(wire), new Envelope { Payload = new byte[] { 1, 2, 3 } });
            var aliased = DeserializeAliasing(model, wire, new Envelope { Payload = new byte[] { 1, 2, 3 } });

            Assert.Equal(303, copied.Payload.Length);
            Assert.Equal(copied.Payload.ToArray(), aliased.Payload.ToArray());
            Assert.False(IsSliceOf(aliased.Payload, wire));
        }

        [Fact]
        public void AppendsRepeatedPayloadsLikeTheCopyingPath()
        {
            var model = CreateModel();
            var wire = CreateWire(3).Concat(Serialize(new Envelope { Payload = new byte[] { 9, 8 } })).ToArray();

            var copied = model.Deserialize<Envelope>(new ReadOnlyMemory<byte>(wire));
            var aliased = DeserializeAliasing<Envelope>(model, wire);

            Assert.Equal(5, copied.Payload.Length);
            Assert.Equal(copied.Payload.ToArray(), aliased.Payload.ToArray());
            Assert.False(IsSliceOf(aliased.Payload, wire));
        }

        [Theory]
        [InlineData(300, 200)]
        [InlineData(100_000, 50_000)]
        public void ReportsTruncationLikeTheCopyingPath(int payloadLength, int keptBytes)
        {
            var model = CreateModel();
            var wire = CreateWire(payloadLength).Take(keptBytes).ToArray();

            var copying = Record.Exception(() => model.Deserialize<Envelope>(new ReadOnlyMemory<byte>(wire)));
            var aliasing = Record.Exception(() => DeserializeAliasing<Envelope>(model, wire));

            Assert.NotNull(copying);
            Assert.Equal(copying.GetType(), aliasing?.GetType());
            Assert.Equal(copying.Message, aliasing.Message);
        }

        [Fact]
        public void ReportsNestedOverrunLikeTheCopyingPath()
        {
            var innerDeclaringFourBytes = new byte[] { 0x0A, 0x04 };
            var payloadHeaderClaiming40000Bytes = new byte[] { 0x12, 0xC0, 0xB8, 0x02 };
            var wire = innerDeclaringFourBytes.Concat(payloadHeaderClaiming40000Bytes).Concat(CreatePayload(40_000)).ToArray();
            var model = CreateModel();

            var copying = Record.Exception(() => model.Deserialize<Outer>(new ReadOnlyMemory<byte>(wire)));
            var aliasing = Record.Exception(() => DeserializeAliasing<Outer>(model, wire));

            Assert.NotNull(copying);
            Assert.Equal(copying.GetType(), aliasing?.GetType());
            Assert.Equal(copying.Message, aliasing.Message);
        }
    }
}
