using Pipelines.Sockets.Unofficial.Buffers;
using ProtoBuf.Meta;
using System;
using System.Buffers;
using System.Collections.Generic;
using Xunit;

namespace ProtoBuf.Test
{
    // Writers are pooled per thread, and so is the cache of sub-message lengths they build while serializing.
    public class LengthCacheReuseTests
    {
        private const int SmallGraph = NetObjectCache.MaxRetainedKnownLengths / 2;
        private const int LargeGraph = NetObjectCache.MaxRetainedKnownLengths * 5;

        [Fact]
        public void SerializingAChangedGraphAgainWritesItsNewLengths()
        {
            var model = CreateModel();
            const string longerName = "a name that is longer than before";

            var graph = CreateGraph(SmallGraph);
            Serialize(model, graph);
            graph.Children[0].Name = longerName;
            var serializedAgain = Serialize(model, graph);

            // New objects cannot match anything the pooled writer has seen before.
            var fresh = CreateGraph(SmallGraph);
            fresh.Children[0].Name = longerName;
            Assert.Equal(Serialize(model, fresh), serializedAgain);
        }

#if NET
        // Less than what the cache needs per sub-message: an entry of key (object, type) and length, plus its bucket.
        private const int CacheBytesPerSubMessage = 24;

        // This observes the cache through the allocations of the current thread. It compares two runs of the same
        // graph, so that everything else serializing allocates cancels out; that is not zero in Debug builds, where
        // the JIT does not optimize away boxing in generic code.
        [Fact]
        public void SerializingKeepsTheCacheOfASmallGraphButNotOfALargeOne()
        {
            var model = CreateModel();
            var small = CreateGraph(SmallGraph);
            var large = CreateGraph(LargeGraph);
            var output = new ArrayBufferWriter<byte>(1 << 22);
            void Serialize(Parent graph)
            {
                output.Clear();
                model.Serialize<Parent>(output, graph);
            }

            // The first runs pay for compiling the model, and for growing the pooled cache.
            Serialize(small);
            Serialize(large);
            Serialize(small);

            var withKeptCache = Allocated(() => Serialize(small));
            Serialize(large);
            var afterLargeGraph = Allocated(() => Serialize(small));

            Assert.True(
                afterLargeGraph - withKeptCache > SmallGraph * CacheBytesPerSubMessage,
                $"allocated {withKeptCache} bytes with the kept cache, {afterLargeGraph} bytes after a large graph");
        }

        private static long Allocated(Action run)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            run();
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
#endif

        private static byte[] Serialize(TypeModel model, Parent graph)
        {
            using var output = BufferWriter<byte>.Create();
            model.Serialize<Parent>(output, graph);
            using var payload = output.Flush();
            return payload.Value.ToArray();
        }

        private static TypeModel CreateModel()
        {
            var model = RuntimeTypeModel.Create();
            model.Add<Parent>();
            model.CompileInPlace();
            return model;
        }

        private static Parent CreateGraph(int children)
        {
            var parent = new Parent();
            for (int i = 0; i < children; i++)
            {
                parent.Children.Add(new Child { Id = i, Name = "child" });
            }
            return parent;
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
    }
}
