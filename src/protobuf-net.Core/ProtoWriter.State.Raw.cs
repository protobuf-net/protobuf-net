using System;
using System.Runtime.CompilerServices;

namespace ProtoBuf
{
    partial class ProtoWriter
    {
        public ref partial struct State
        {
            // ---- the raw write surface (notes/nano-writer.md) ----
            //
            // These are SPAN-DIRECT where the backend has a leased chunk with room: the store
            // goes straight into State's own span, touching the writer object not at all - no
            // virtual Impl* hop, no position advance (position is derived from the offset the
            // store maintains, see the invariant on ProtoWriter), no wire-type reset. Where
            // there is no room - or no span at all, which is the stream and NULL backends -
            // control falls out-of-line to the veneer over the Impl* virtuals, so every
            // backend still serves the whole surface and the Null one still gives MEASURE
            // MODE for free.
            //
            // The raw convention, mirrored from the read side: the generator knows every
            // tag and wire form at compile time, so the WireType handshake the stateful API
            // performs (WriteFieldHeader records state; the value write switches on it) is
            // skipped entirely - the tag is a compile-time constant argument and the value
            // write names its own encoding.
            //
            // WIRE-TYPE, and why nothing here writes it: it is None on entry to any serializer
            // body (every framing path resets before handing over) and every stateful op
            // resets after itself, so a raw body starts at None and stays there - which is
            // what lets raw and legacy-mode member writes interleave within one body, exactly
            // as the read side's StashTag arms do. Cut 1 reset it per-op only because the
            // veneers shared AdvanceAndReset.
            //
            // _needFlush likewise moves to LEASE time (the backend sets it when it takes a
            // chunk) rather than being stamped per tag; the slow tag path still sets it, for
            // the backends that never lease.

            // the widest encoding each op can emit without re-checking; a lease is never
            // smaller than the largest of these (see BufferWriterProtoWriter.MinimumLease)
            private const int MaxVarint32 = 5, MaxVarint64 = 10;

            /// <summary>
            /// The number of bytes written so far. Under the writer's deferred-position
            /// invariant this is DERIVED - the bytes the backend has committed, plus whatever
            /// it is still holding in its pending buffer - so that a write op does not have to
            /// maintain a position alongside the buffer offset it is already advancing.
            /// </summary>
            [System.Diagnostics.CodeAnalysis.Experimental("PBN9002")]
            public readonly long Position64 => _writer.GetPosition(in this);

            // ---- pre-encoded constant tags ----
            //
            // A tag is (field << 3) | wire and is a compile-time CONSTANT at every generated call
            // site, so each arm below folds completely: the range test disappears, the varint
            // encoding collapses to one literal, and what survives is a room check and one or two
            // stores. Nothing here reaches a loop, which the shipped LocalWriteVarint32 does - and
            // its trip count is one the JIT cannot know even for a constant, since it is expressed
            // through a shifting variable.
            //
            // ONLY the one- and two-byte arms are folded, which is a deliberate narrowing after
            // the whole ladder measured flat. Arms for the 3/4/5-byte widths (fields 2048 and up)
            // existed and were correct, but they were the densest code here and the least
            // exercised: DescriptorPayloadCensus.md counts 1056 one-byte tags against 3 two-byte
            // and no wider ones in a realistic payload. Those widths now take the shipped
            // LocalWriteVarint32 - a loop, but one nothing reaches. What survives is the arm with
            // the dynamic population (one byte, 99.7% of ops) and the arm ordinary schemas do
            // reach (two bytes, fields 16-2047: the descriptor model has 27 such call sites).
            //
            // The room demand is EXACT rather than MaxVarint32 for the folded arms, which also
            // means fewer trips out of line near a chunk boundary.
            //
            // Note there is no `&&` to turn into `&` and nothing worth hoisting: `tag` is a
            // JIT-time constant at every call site, so the width test folds away entirely and the
            // room check is read exactly once per arm - and LocalWrite* MUTATES RemainingInCurrent,
            // so a hoisted copy would be stale by the second store.
            //
            // These constants are derived, never typed: RawTagEncodingTests checks every arm
            // against the shipped varint encoder across the full range of widths and both sides
            // of every boundary - including the widths that are no longer folded.

            /// <summary>A varint byte with the continuation bit set.</summary>
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            private static uint Cont(uint value) => ((value & 0x7F) | 0x80);

            /// <summary>
            /// Raw-convention field tag write: the tag is a compile-time constant from the
            /// generator ((field &lt;&lt; 3) | wire), written as-is with no state handshake.
            /// </summary>
            [MethodImpl(ProtoReader.HotPath)]
            [System.Diagnostics.CodeAnalysis.Experimental("PBN9002")]
            public void WriteRawTag(uint tag)
            {
                if (tag < 1u << 7)
                {
                    if (RemainingInCurrent >= 1) { LocalWriteByte((byte)tag); return; }
                }
                else if (tag < 1u << 14)
                {
                    if (RemainingInCurrent >= 2)
                    {
                        LocalWriteUInt16((ushort)(Cont(tag) | ((tag >> 7) << 8)));
                        return;
                    }
                }
                else if (RemainingInCurrent >= MaxVarint32)
                {
                    // three fields and up: the shipped encoder, which is where the folded arms
                    // for these widths used to be. See the note above for why they went
                    LocalWriteVarint32(tag);
                    return;
                }
                SlowWriteRawTag(tag);
            }

            /// <summary>
            /// A whole bool field - constant tag plus the single byte 0 or 1 - in as few stores
            /// as its tag width allows.
            /// </summary>
            /// <remarks>
            /// At the dominant single-byte tag this is a select between two folded constants and
            /// ONE store, in place of a tag write plus a varint write: two room checks, two
            /// stores, and a loop. Bools are everywhere in real contracts - very nearly every
            /// ShouldSerialize-guarded flag in the descriptor DTOs is one.
            /// <para>
            /// Where there is not room, control falls through to the ordinary tag-then-value
            /// pair rather than to a dedicated slow arm. That is deliberate: the first attempt at
            /// this shipped an out-of-line arm doing <c>new byte[2]</c> per chunk-boundary hit,
            /// which put a 128 B/op allocation on a previously zero-allocation path. A slow path
            /// that allocates is not a slow path.
            /// </para>
            /// </remarks>
            [MethodImpl(ProtoReader.HotPath)]
            [System.Diagnostics.CodeAnalysis.Experimental("PBN9002")]
            public void WriteRawTagBool(uint tag, bool value)
            {
                if (tag < 1u << 7)
                {
                    if (RemainingInCurrent >= 2)
                    {
                        LocalWriteUInt16(value ? (ushort)(tag | (1u << 8)) : (ushort)tag);
                        return;
                    }
                }
                else if (tag < 1u << 14)
                {
                    if (RemainingInCurrent >= 3)
                    {
                        LocalWriteUInt16((ushort)(Cont(tag) | ((tag >> 7) << 8)));
                        LocalWriteByte(value ? (byte)1 : (byte)0);
                        return;
                    }
                }
                // wider tags, or no room: the ordinary pair, each op taking its own arm
                WriteRawTag(tag);
                WriteRawVarint32(value ? 1u : 0u);
            }

            [MethodImpl(MethodImplOptions.NoInlining)]
            private void SlowWriteRawTag(uint tag)
            {
                var writer = _writer;
                writer._needFlush = true; // a backend that never leases has no other hook
                writer.ImplWriteVarint32(ref this, tag);
            }

            /// <summary>Raw-convention varint write (32-bit).</summary>
            [MethodImpl(ProtoReader.HotPath)]
            [System.Diagnostics.CodeAnalysis.Experimental("PBN9002")]
            public void WriteRawVarint32(uint value)
            {
                if (RemainingInCurrent >= MaxVarint32) LocalWriteVarint32(value);
                else SlowWriteRawVarint32(value);
            }

            [MethodImpl(MethodImplOptions.NoInlining)]
            private void SlowWriteRawVarint32(uint value)
                => _writer.ImplWriteVarint32(ref this, value);

            /// <summary>Raw-convention varint write (64-bit); a negative int32/int64 arrives
            /// here sign-extended to the 10-byte form, exactly as the stateful writer emits.</summary>
            [MethodImpl(ProtoReader.HotPath)]
            [System.Diagnostics.CodeAnalysis.Experimental("PBN9002")]
            public void WriteRawVarint64(ulong value)
            {
                if (RemainingInCurrent >= MaxVarint64) LocalWriteVarint64(value);
                else SlowWriteRawVarint64(value);
            }

            [MethodImpl(MethodImplOptions.NoInlining)]
            private void SlowWriteRawVarint64(ulong value)
                => _writer.ImplWriteVarint64(ref this, value);

            /// <summary>Raw-convention zig-zag write (32-bit).</summary>
            [MethodImpl(ProtoReader.HotPath)]
            [System.Diagnostics.CodeAnalysis.Experimental("PBN9002")]
            public void WriteRawZigZag32(int value)
                => WriteRawVarint32(unchecked((uint)((value << 1) ^ (value >> 31))));

            /// <summary>Raw-convention zig-zag write (64-bit).</summary>
            [MethodImpl(ProtoReader.HotPath)]
            [System.Diagnostics.CodeAnalysis.Experimental("PBN9002")]
            public void WriteRawZigZag64(long value)
                => WriteRawVarint64(unchecked((ulong)((value << 1) ^ (value >> 63))));

            /// <summary>Raw-convention fixed32 write.</summary>
            [MethodImpl(ProtoReader.HotPath)]
            [System.Diagnostics.CodeAnalysis.Experimental("PBN9002")]
            public void WriteRawFixed32(uint value)
            {
                if (RemainingInCurrent >= 4) LocalWriteFixed32(value);
                else SlowWriteRawFixed32(value);
            }

            [MethodImpl(MethodImplOptions.NoInlining)]
            private void SlowWriteRawFixed32(uint value)
                => _writer.ImplWriteFixed32(ref this, value);

            /// <summary>Raw-convention fixed64 write.</summary>
            [MethodImpl(ProtoReader.HotPath)]
            [System.Diagnostics.CodeAnalysis.Experimental("PBN9002")]
            public void WriteRawFixed64(ulong value)
            {
                if (RemainingInCurrent >= 8) LocalWriteFixed64(value);
                else SlowWriteRawFixed64(value);
            }

            [MethodImpl(MethodImplOptions.NoInlining)]
            private void SlowWriteRawFixed64(ulong value)
                => _writer.ImplWriteFixed64(ref this, value);

            /// <summary>Raw-convention float write (fixed32 bits). The netfx arm reinterprets
            /// via Unsafe: SingleToInt32Bits does not exist down-level.</summary>
            [MethodImpl(ProtoReader.HotPath)]
            [System.Diagnostics.CodeAnalysis.Experimental("PBN9002")]
            public void WriteRawSingle(float value)
            {
#if NET7_0_OR_GREATER
                WriteRawFixed32(unchecked((uint)BitConverter.SingleToInt32Bits(value)));
#else
                WriteRawFixed32(Unsafe.As<float, uint>(ref value));
#endif
            }

            /// <summary>Raw-convention double write (fixed64 bits).</summary>
            [MethodImpl(ProtoReader.HotPath)]
            [System.Diagnostics.CodeAnalysis.Experimental("PBN9002")]
            public void WriteRawDouble(double value)
                => WriteRawFixed64(unchecked((ulong)BitConverter.DoubleToInt64Bits(value)));

            /// <summary>
            /// Raw-convention string write: length prefix plus UTF-8 body (the tag was written
            /// by the caller, per the raw convention). The caller guards null - a null member
            /// is simply not written - and an empty string is a zero-length prefix, exactly as
            /// the stateful path emits.
            /// </summary>
            [MethodImpl(ProtoReader.HotPath)]
            [System.Diagnostics.CodeAnalysis.Experimental("PBN9002")]
            public void WriteRawString(string value)
            {
                if (value.Length == 0)
                {
                    WriteRawVarint32(0);
                    return;
                }
                var len = UTF8.GetByteCount(value);
                // prefix and body land in one chunk or neither does, so the fast path needs
                // room for both; a string straddling a boundary is the slow path's problem
                if (RemainingInCurrent >= MaxVarint32 + len)
                {
                    LocalWriteVarint32((uint)len);
                    LocalWriteString(value);
                }
                else SlowWriteRawString(value, len);
            }

            [MethodImpl(MethodImplOptions.NoInlining)]
            private void SlowWriteRawString(string value, int len)
            {
                var writer = _writer;
                writer.ImplWriteVarint32(ref this, (uint)len);
                writer.ImplWriteString(ref this, value, len);
            }

            /// <summary>
            /// Raw-convention bytes write: length prefix plus body. The caller guards null.
            /// </summary>
            [MethodImpl(ProtoReader.HotPath)]
            [System.Diagnostics.CodeAnalysis.Experimental("PBN9002")]
            public void WriteRawBytes(ReadOnlySpan<byte> value)
            {
                if (RemainingInCurrent >= MaxVarint32 + value.Length)
                {
                    LocalWriteVarint32((uint)value.Length);
                    if (value.Length != 0) LocalWriteBytes(value);
                }
                else SlowWriteRawBytes(value);
            }

            [MethodImpl(MethodImplOptions.NoInlining)]
            private void SlowWriteRawBytes(ReadOnlySpan<byte> value)
            {
                var writer = _writer;
                writer.ImplWriteVarint32(ref this, (uint)value.Length);
                if (value.Length != 0) writer.ImplWriteBytes(ref this, value);
            }

            /// <summary>
            /// Appends bytes with <b>no length prefix</b> — the body half of a write whose header
            /// the caller has already emitted.
            /// </summary>
            /// <remarks>
            /// Exists for the packed fixed-width fast path: a packed <c>float[]</c> is, on a
            /// little-endian machine, exactly the payload bytes, so the whole body is one copy
            /// rather than one virtual serializer call per element. <c>ImplWriteBytes</c> is
            /// <c>private protected</c> on the writer and so unreachable from
            /// <c>RepeatedSerializer</c>; this is the seam.
            /// </remarks>
            [MethodImpl(ProtoReader.HotPath)]
            internal void WriteRawBytesBody(ReadOnlySpan<byte> value)
            {
                if (value.IsEmpty) return;
                if (RemainingInCurrent >= value.Length) LocalWriteBytes(value);
                else _writer.ImplWriteBytes(ref this, value);
            }

            /// <summary>
            /// Throws for a null element inside a collection, matching the stateful repeated
            /// write; generated raw loops call this so the failure is the same exception with
            /// the same message, rather than a bare NullReferenceException from the write.
            /// Static rather than instance, so a generated Measure_ body - pure arithmetic,
            /// no state - can report the same failure at the same point.
            /// </summary>
            [MethodImpl(MethodImplOptions.NoInlining)]
            [System.Diagnostics.CodeAnalysis.Experimental("PBN9002")]
            public static void ThrowNullRepeatedContents<T>()
                => Internal.ThrowHelper.ThrowNullRepeatedContents<T>();

            // ---- the raw measure surface (notes/nano-writer.md, the measure-first cut) ----
            //
            // Generated Measure_ statics size a sub-message by PURE ARITHMETIC - no writer, no
            // State, no virtual dispatch - so the raw write can emit an exact length prefix and
            // then the body, instead of the stateful engine's reserve-and-patch. These are the
            // only pieces of that arithmetic the generator cannot fold at compile time.

            /// <summary>Raw-convention varint measure (32-bit): the encoded byte count.</summary>
            [MethodImpl(ProtoReader.HotPath)]
            [System.Diagnostics.CodeAnalysis.Experimental("PBN9002")]
            public static int MeasureRawVarint32(uint value) => MeasureUInt32(value);

            /// <summary>Raw-convention varint measure (64-bit); a negative int32/int64 arrives
            /// sign-extended to the 10-byte form, exactly as the raw write encodes it.</summary>
            [MethodImpl(ProtoReader.HotPath)]
            [System.Diagnostics.CodeAnalysis.Experimental("PBN9002")]
            public static int MeasureRawVarint64(ulong value) => MeasureUInt64(value);

            /// <summary>
            /// Raw-convention string measure: the length prefix plus the UTF-8 body, exactly
            /// what <see cref="WriteRawString"/> emits. The caller guards null.
            /// </summary>
            [MethodImpl(ProtoReader.HotPath)]
            [System.Diagnostics.CodeAnalysis.Experimental("PBN9002")]
            public static int MeasureRawString(string value)
            {
                var len = value.Length == 0 ? 0 : UTF8.GetByteCount(value);
                return MeasureUInt32((uint)len) + len;
            }

            /// <summary>
            /// The measure pass's length cache (notes/nano-writer.md, the <c>??=</c> design):
            /// sub-message lengths keyed by reference identity, populated by the generated
            /// Measure_ statics and consumed at the write sites, so each object is measured
            /// once per root serialize however deep or shared it is. Cleared per root by the
            /// writer; value-type contracts have no identity and bypass it.
            /// </summary>
            [System.Diagnostics.CodeAnalysis.Experimental("PBN9002")]
            public System.Collections.Generic.Dictionary<object, long> RawLengths => _writer.RawLengths;

            /// <summary>
            /// The ordered length transport the generated measure/write pair uses: sub-message
            /// lengths carried by POSITION rather than by reference identity, which costs no
            /// hashing. See <see cref="RawLengthBuffer"/> and <c>notes/gaps.md</c> B38.
            /// </summary>
            [System.Diagnostics.CodeAnalysis.Experimental("PBN9002")]
            public RawLengthBuffer RawSlots => _writer.RawSlots;

            /// <summary>
            /// The remaining nesting budget for a generated measure recursion, honouring
            /// <see cref="Meta.TypeModel.MaxDepth"/> exactly as the raw reader's depth cap does.
            /// Only the measure walk needs guarding: the write recursion that follows traverses
            /// the identical graph the measure just proved finite.
            /// </summary>
            [System.Diagnostics.CodeAnalysis.Experimental("PBN9002")]
            public int RawDepthBudget
            {
                get
                {
                    var writer = _writer;
                    return (writer.Model is null ? Meta.TypeModel.DefaultMaxDepth : writer.Model.MaxDepth) - writer.Depth;
                }
            }

            /// <summary>
            /// Hands the stateful engine the raw path's current depth, returning the previous
            /// budget so the caller can restore it (gap B15).
            /// </summary>
            /// <remarks>
            /// <para>
            /// Emitted only into a generated <c>RawWrite_</c> whose body can actually fall back to
            /// the stateful engine - a sub-message, map or repeated member the raw path does not
            /// handle. A fully-raw body pays nothing, which is why this is a call the generator
            /// makes rather than something the raw writes maintain.
            /// </para>
            /// <para>
            /// No <c>try</c>/<c>finally</c> around it: an exception mid-write abandons the writer
            /// entirely, so the only path that needs the restore is the normal one.
            /// </para>
            /// </remarks>
            [System.Diagnostics.CodeAnalysis.Experimental("PBN9002")]
            public int SyncRawDepth(int budget)
            {
                var writer = _writer;
                var max = writer.Model is null ? Meta.TypeModel.DefaultMaxDepth : writer.Model.MaxDepth;
                return max - writer.SetDepth(max - budget);
            }

            /// <summary>
            /// Recovers the raw measure inputs - the depth budget and the length cache - from a
            /// serialization context, where that context is a writer. The generated
            /// <c>IMeasuringSerializer</c> implementations call this so the classic engine's
            /// measure hook (<c>ProtoWriter.Measure</c>) lands on Measure_ arithmetic instead of
            /// a null-writer traversal - which is how a MIXED shape (a map entry, a non-native
            /// collection element, a measurable member of an unmeasurable parent) benefits from
            /// the measure pass without being native itself. A message body's length does not
            /// depend on its framing, so no wire-type test is needed; a non-writer context
            /// returns false, the caller reports a non-positive length, and the engine measures
            /// by writing, exactly as before.
            /// </summary>
            [System.Diagnostics.CodeAnalysis.Experimental("PBN9002")]
            public static bool TryMeasureRaw(ISerializationContext context, out int depthBudget,
                [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out System.Collections.Generic.Dictionary<object, long>? lengths)
            {
                if (context is ProtoWriter writer)
                {
                    depthBudget = (writer.Model is null ? Meta.TypeModel.DefaultMaxDepth : writer.Model.MaxDepth) - writer.Depth;
                    lengths = writer.RawLengths;
                    return true;
                }
                depthBudget = 0;
                lengths = null;
                return false;
            }

            /// <summary>
            /// As <see cref="TryMeasureRaw(ISerializationContext, out int, out System.Collections.Generic.Dictionary{object, long})"/>,
            /// for the ordered length transport (<see cref="RawLengthBuffer"/>) that replaces it.
            /// </summary>
            /// <remarks>
            /// A separate NAME rather than an overload, deliberately: the generated call site says
            /// <c>out var</c>, which two overloads differing only in that parameter cannot resolve.
            /// It also lets the previously-generated descriptor model keep compiling while the
            /// generator moves over, which matters because protobuf-net.BuildTools compiles
            /// protobuf-net.Reflection's sources in - including its committed generator output - so
            /// the two cannot change in one step.
            /// </remarks>
            [System.Diagnostics.CodeAnalysis.Experimental("PBN9002")]
            public static bool TryMeasureRawSlots(ISerializationContext context, out int depthBudget,
                [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out RawLengthBuffer? slots)
            {
                if (context is ProtoWriter writer)
                {
                    depthBudget = (writer.Model is null ? Meta.TypeModel.DefaultMaxDepth : writer.Model.MaxDepth) - writer.Depth;
                    slots = writer.RawSlots;
                    return true;
                }
                depthBudget = 0;
                slots = null;
                return false;
            }



            /// <summary>Throws for an exhausted measure budget - a cyclic or pathologically deep
            /// object graph - mirroring the stateful writer's depth failure.</summary>
            [MethodImpl(MethodImplOptions.NoInlining)]
            [System.Diagnostics.CodeAnalysis.Experimental("PBN9002")]
            public static void ThrowRawTooDeep()
                => throw new InvalidOperationException("Maximum model depth exceeded (see "
                    + nameof(Meta.TypeModel) + "." + nameof(Meta.TypeModel.MaxDepth) + ") while measuring");

            /// <summary>
            /// Raw-convention measure of an instance's extension blob: the stored bytes carry
            /// their own field headers, so the size is simply the blob's length. The query
            /// stream must be seekable - every <see cref="Extensible"/>/buffer-backed extension
            /// is - since the measure must not consume what the write is about to copy.
            /// </summary>
            [System.Diagnostics.CodeAnalysis.Experimental("PBN9002")]
            public static long MeasureRawExtensionData(IExtensible instance)
                => MeasureRawExtensionDataImpl(instance.GetExtensionObject(false));

            /// <summary>The typed-bag form of <see cref="MeasureRawExtensionData(IExtensible)"/>,
            /// keyed per hierarchy layer exactly as the write is.</summary>
            [System.Diagnostics.CodeAnalysis.Experimental("PBN9002")]
            public static long MeasureRawExtensionData(ITypedExtensible instance, Type type)
                => MeasureRawExtensionDataImpl(instance.GetExtensionObject(type, false));

            private static long MeasureRawExtensionDataImpl(IExtension? extn)
            {
                if (extn is null) return 0;
                var source = extn.BeginQuery();
                try
                {
                    if (!source.CanSeek)
                    {
                        // a custom IExtension yielding a forward-only query stream cannot be
                        // measured without consuming it; ClassicEmit is the escape hatch
                        Internal.ThrowHelper.ThrowNotSupportedException(
                            "Extension data cannot be measured over a non-seekable query stream; consider [ProtoModel(ClassicEmit = true)]");
                    }
                    return source.Length - source.Position;
                }
                finally { extn.EndQuery(source); }
            }
        }
    }
}
