using System;
using System.IO;

namespace ProtoBuf
{
    /// <summary>
    /// Provides a simple buffer-based implementation of an <see cref="IExtension">extension</see> object.
    /// </summary>
    public sealed class BufferExtension : IExtension, IExtensionResettable
    {
        private ArraySegment<byte> _buffer;

        internal Type? Type { get; private set; }
        internal BufferExtension? Tail { get; private set; }

        internal void SetTail(Type type, BufferExtension? tail)
        {
            Type = type;
            Tail = tail;
        }

        void IExtensionResettable.Reset()
        {
            _buffer = default;
        }

        int IExtension.GetLength()
        {
            return _buffer.Count;
        }

        Stream IExtension.BeginAppend()
        {
            return new MemoryStream();
        }

        void IExtension.EndAppend(Stream stream, bool commit)
        {
            using (stream)
            {
                // an ArraySegment's Array is null only when it is empty, so testing the array rather
                // than the count says the same thing in a form the compiler can follow
                if (commit && stream is MemoryStream ms && ms.TryGetBuffer(out var segment) && segment.Count != 0 && segment.Array is { } incoming)
                {
                    if (_buffer.Count == 0 || _buffer.Array is not { } existing)
                    {   // just assign
                        _buffer = segment;
                    }
                    else
                    {
                        int oldEnd = _buffer.Offset + _buffer.Count;
                        int space = existing.Length - oldEnd;
                        if (space >= segment.Count)
                        {
                            // we can fit it into the current buffer
                            Buffer.BlockCopy(incoming, segment.Offset, existing, oldEnd, segment.Count);
                            _buffer = new ArraySegment<byte>(existing, _buffer.Offset, oldEnd + segment.Count);
                        }
                        else
                        {
                            byte[] tmp = new byte[_buffer.Count + segment.Count];
                            Buffer.BlockCopy(existing, _buffer.Offset, tmp, 0, _buffer.Count);
                            Buffer.BlockCopy(incoming, segment.Offset, tmp, _buffer.Count, segment.Count);
                            _buffer = new ArraySegment<byte>(tmp, 0, _buffer.Count + segment.Count);
                        }
                    }
                }
            }
        }

        Stream IExtension.BeginQuery()
        {
            return _buffer.Count == 0 || _buffer.Array is not { } array ? Stream.Null : new MemoryStream(array, _buffer.Offset, _buffer.Count, false, true);
        }

        void IExtension.EndQuery(Stream stream)
        {
            using (stream) { } // just clean up
        }
    }
}