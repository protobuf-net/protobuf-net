using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Jobs;
using ProtoBuf;
using ProtoBuf.Meta;
using System;
using System.Buffers;
using System.Collections.Generic;

namespace Benchmark
{
    /// <summary>
    /// Serializing a graph caches the length of every sub-message. These benchmarks serialize the same graph
    /// repeatedly, so that the cache's allocations show for graphs of typical and of unusual size.
    /// </summary>
    [SimpleJob(RuntimeMoniker.Net472), SimpleJob(RuntimeMoniker.Net80), MemoryDiagnoser]
    public class LengthCacheBenchmarks
    {
        [Params(10, 100, 1000, 5000)]
        public int Children { get; set; }

        private TypeModel _model;
        private Parent _graph;
        private ReusableBufferWriter _output;

        [GlobalSetup]
        public void Setup()
        {
            var model = RuntimeTypeModel.Create();
            model.Add<Parent>();
            model.CompileInPlace();
            _model = model;

            _graph = new Parent();
            for (int i = 0; i < Children; i++)
            {
                _graph.Children.Add(new Child { Id = i, Name = "child" });
            }

            _output = new ReusableBufferWriter(1 << 20);
        }

        [Benchmark]
        public long Serialize()
        {
            _output.Reset();
            return _model.Serialize<Parent>(_output, _graph);
        }

        [Benchmark]
        public long MeasureAndSerialize()
        {
            _output.Reset();
            using var measured = _model.Measure(_graph);
            measured.Serialize(_output);
            return measured.Length;
        }

        [ProtoContract]
        public class Parent
        {
            [ProtoMember(1)]
            public List<Child> Children { get; } = new List<Child>();
        }

        [ProtoContract]
        public class Child
        {
            [ProtoMember(1)]
            public int Id { get; set; }

            [ProtoMember(2)]
            public string Name { get; set; }
        }

        private sealed class ReusableBufferWriter : IBufferWriter<byte>
        {
            private readonly byte[] _buffer;
            private int _written;

            public ReusableBufferWriter(int size) => _buffer = new byte[size];

            public void Reset() => _written = 0;

            public void Advance(int count) => _written += count;

            public Memory<byte> GetMemory(int sizeHint = 0) => new Memory<byte>(_buffer, _written, _buffer.Length - _written);

            public Span<byte> GetSpan(int sizeHint = 0) => new Span<byte>(_buffer, _written, _buffer.Length - _written);
        }
    }
}
