using ProtoBuf.Internal;
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace ProtoBuf.Serializers
{
    /// <summary>
    /// Accumulates the elements of a repeated field across every occurrence of that field in a
    /// message, so that the collection is built once, after the message has been read, rather than
    /// once per occurrence.
    /// </summary>
    /// <remarks>
    /// The wire format allows other fields between the elements of a repeated field; building the
    /// collection per occurrence makes array-shaped collections quadratic in the number of
    /// occurrences. Obtain one as <c>default</c>, feed it with
    /// <see cref="RepeatedSerializer{TCollection, TItem}.CollectRepeated(ref ProtoReader.State, SerializerFeatures, ref RepeatedCollector{TItem}, ISerializer{TItem})"/>
    /// for each occurrence, and finish with
    /// <see cref="RepeatedSerializer{TCollection, TItem}.CompleteRepeated(ref RepeatedCollector{TItem}, SerializerFeatures, TCollection, ISerializationContext)"/>,
    /// which also returns the pooled storage. Intended for generated code.
    /// </remarks>
    [StructLayout(LayoutKind.Auto)]
    [EditorBrowsable(EditorBrowsableState.Never)]
    public struct RepeatedCollector<T> : IDisposable
    {
        // internal so that the reader can append to it in place; see EnsureAllocated
        internal ReadBuffer<T> _buffer;
        private bool _started;

        /// <summary>Whether the field was encountered at all (possibly with no elements)</summary>
        public readonly bool HasValue => _started;

        /// <summary>The number of elements collected so far</summary>
        public readonly int Count => _buffer.Count;

        /// <summary>The elements collected so far</summary>
        public readonly ReadOnlySpan<T> Span => _buffer.IsAllocated ? _buffer.Span : default;

        /// <summary>Marks the field as encountered, and makes sure there is storage to append to</summary>
        internal void Start()
        {
            _started = true;
            if (!_buffer.IsAllocated) _buffer = ReadBuffer<T>.Create();
        }

        internal void MarkStarted() => _started = true;

        internal readonly ArraySegment<T> Segment => _buffer.Segment;

        /// <summary>Returns any pooled storage; the collector is empty and unstarted afterwards</summary>
        public void Dispose()
        {
            _started = false;
            if (_buffer.IsAllocated) _buffer.Dispose();
            _buffer = default;
        }
    }
}
