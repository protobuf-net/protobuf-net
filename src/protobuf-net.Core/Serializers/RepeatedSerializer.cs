using ProtoBuf.Internal;
using ProtoBuf.Meta;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using static System.Collections.Specialized.BitVector32;

namespace ProtoBuf.Serializers
{
    /// <summary>
    /// Provides utility methods for creating serializers for repeated data
    /// </summary>
    public static partial class RepeatedSerializer
    {
        /// <summary>Create a serializer that indicates that a scenario is not supported</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        [Obsolete("Since this isn't supported, you probably shouldn't be doing it...", false)]
        public static RepeatedSerializer<TCollection, T> CreateNestedDataNotSupported<TCollection, T>()
        {
            ThrowHelper.ThrowNestedDataNotSupported(typeof(TCollection));
            return default;
        }

        /// <summary>Create a serializer that indicates that a scenario is not supported</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        [Obsolete("Since this isn't supported, you probably shouldn't be doing it...", false)]
        public static RepeatedSerializer<TCollection, T> CreateNotSupported<TCollection, T>()
        {
            ThrowHelper.ThrowNotSupportedException($"Repeated data of type {typeof(TCollection)} is not supported");
            return default;
        }

        /// <summary>Create a serializer that operates on lists</summary>
        [MethodImpl(ProtoReader.HotPath)]
        public static RepeatedSerializer<List<T>, T> CreateList<T>()
            => SerializerCache<ListSerializer<T>>.InstanceField;

        /// <summary>Create a serializer that operates on lists</summary>
        [MethodImpl(ProtoReader.HotPath)]
        public static RepeatedSerializer<TList, T> CreateList<[DynamicallyAccessedMembers(DynamicAccess.Activated)] TList, T>()
            where TList : List<T>
            => SerializerCache<ListSerializer<TList, T>>.InstanceField;

        /// <summary>Create a serializer that operates on most common collections</summary>
        [MethodImpl(ProtoReader.HotPath)]
        public static RepeatedSerializer<TCollection, T> CreateEnumerable<[DynamicallyAccessedMembers(DynamicAccess.Activated)] TCollection, T>()
            where TCollection : class, IEnumerable<T>
            => SerializerCache<EnumerableSerializer<TCollection, TCollection, T>>.InstanceField;

        /// <summary>Create a serializer that operates on most common collections</summary>
        [MethodImpl(ProtoReader.HotPath)]
        public static RepeatedSerializer<TCollection, T> CreateEnumerable<TCollection, [DynamicallyAccessedMembers(DynamicAccess.Activated)] TCreate, T>()
            where TCollection : class, IEnumerable<T>
            where TCreate : TCollection
            => SerializerCache<EnumerableSerializer<TCollection, TCreate, T>>.InstanceField;

        /// <summary>Create a serializer that operates on lists</summary>
        [MethodImpl(ProtoReader.HotPath)]
        public static RepeatedSerializer<T[], T> CreateVector<T>()
            => SerializerCache<VectorSerializer<T>>.InstanceField;

        /// <summary>Create a serializer that operates on lists</summary>
        [MethodImpl(ProtoReader.HotPath)]
        public static RepeatedSerializer<TCollection, T> CreateQueue<[DynamicallyAccessedMembers(DynamicAccess.Activated)] TCollection, T>()
            where TCollection : Queue<T>
            => SerializerCache<QueueSerializer<TCollection, T>>.InstanceField;

        /// <summary>Create a serializer that operates on lists</summary>
        [MethodImpl(ProtoReader.HotPath)]
        public static RepeatedSerializer<TCollection, T> CreateStack<[DynamicallyAccessedMembers(DynamicAccess.Activated)] TCollection, T>()
            where TCollection : Stack<T>
            => SerializerCache<StackSerializer<TCollection, T>>.InstanceField;

        /// <summary>Create a serializer that operates on sets</summary>
        [MethodImpl(ProtoReader.HotPath)]
        public static RepeatedSerializer<TCollection, T> CreateSet<[DynamicallyAccessedMembers(DynamicAccess.Activated)] TCollection, T>()
            where TCollection : ISet<T>
            => SerializerCache<SetSerializer<TCollection, T>>.InstanceField;

#if NET6_0_OR_GREATER
        [MethodImpl(ProtoReader.HotPath)]
        public static RepeatedSerializer<Memory<T>, T> CreateMemory<[DynamicallyAccessedMembers(DynamicAccess.ContractType)] T>() => SerializerCache<MemorySerializer<T>>.InstanceField;
        /// <summary>Create a serializer that operates on sets</summary>
        [MethodImpl(ProtoReader.HotPath)]
        public static RepeatedSerializer<IReadOnlySet<T>, T> CreateReadOnySet<T>()
            => SerializerCache<ReadOnlySetSerializer<T>>.InstanceField;
#endif

        /// <summary>Reverses a range of values</summary>
        [MethodImpl(ProtoReader.HotPath)] // note: not "in" because ArraySegment<T> isn't "readonly" on all TFMs
        internal static void ReverseInPlace<T>(this ref ArraySegment<T> values) => Array.Reverse(values.Array, values.Offset, values.Count);
        [MethodImpl(ProtoReader.HotPath)]
        internal static ref T Singleton<T>(this ref ArraySegment<T> values) => ref values.Array[values.Offset];
    }


    /// <summary>
    /// Base class for simple collection serializers
    /// </summary>
    /// <remarks>
    /// <typeparamref name="TItem"/> carries no <see cref="DynamicallyAccessedMembersAttribute"/>,
    /// and deliberately: the only thing that ever wanted one was the <c>serializer ??=</c> fallback
    /// in <see cref="WriteRepeated"/>/<see cref="ReadRepeated"/>, which is dead code for a generated
    /// model. <see cref="TypeModel.ResolveSerializer"/> confines that demand to the arm ILC removes,
    /// which is what lets this - and everything deriving from it - stay unannotated.
    /// </remarks>
    public abstract class RepeatedSerializer<TCollection, TItem> : IRepeatedSerializer<TCollection>, IFactory<TCollection>
    {
        TCollection IFactory<TCollection>.Create(ISerializationContext context) => Initialize(default, context);

        SerializerFeatures ISerializer<TCollection>.Features => SerializerFeatures.CategoryRepeated;

        void IRepeatedSerializer<TCollection>.WriteRepeated(ref ProtoWriter.State state, int fieldNumber, SerializerFeatures features, TCollection values) => WriteRepeated(ref state, fieldNumber, features, values, default);

        TCollection IRepeatedSerializer<TCollection>.ReadRepeated(ref ProtoReader.State state, SerializerFeatures features, TCollection values) => ReadRepeated(ref state, features, values, default);

        TCollection ISerializer<TCollection>.Read(ref ProtoReader.State state, TCollection value)
        {
            ThrowHelper.ThrowInvalidOperationException("Should have used " + nameof(IRepeatedSerializer<TCollection>.ReadRepeated));
            return default;
        }

        void ISerializer<TCollection>.Write(ref ProtoWriter.State state, TCollection value)
            => ThrowHelper.ThrowInvalidOperationException("Should have used " + nameof(IRepeatedSerializer<TCollection>.WriteRepeated));

        private void WriteNullWrapped(ref ProtoWriter.State state, int fieldNumber, SerializerFeatures features, TCollection values, ISerializer<TItem> serializer)
        {
            Debug.Assert(features.IsRepeated(), "repeated feature expected");
            Debug.Assert(features.HasAny(SerializerFeatures.OptionWrappedCollection), "wrapped collection handling expected");

            if (!(TypeHelper<TCollection>.CanBeNull && TypeHelper<TCollection>.ValueChecker.IsNull(values)))
            {
                state.WriteFieldHeader(fieldNumber, ProtoWriter.State.AssertWrappedAndGetWireType(ref features, out _));
                Debug.Assert(!features.HasAny(SerializerFeatures.OptionWrappedCollection), "wrapped collection handling should have been removed");

                state.GetWriter().WriteWrappedCollection(ref state, features, values, this, serializer);
            }
        }

        /// <summary>
        /// Serialize a sequence of values to the supplied writer
        /// </summary>
        public void WriteRepeated(ref ProtoWriter.State state, int fieldNumber, SerializerFeatures features, TCollection values, ISerializer<TItem> serializer = null)
        {
            if (features.HasAny(SerializerFeatures.OptionWrappedCollection))
            {
                WriteNullWrapped(ref state, fieldNumber, features, values, serializer);
                return;
            }

            serializer ??= TypeModel.ResolveSerializer<TItem>(state.Model);
            var serializerFeatures = serializer.Features;
            if (serializerFeatures.IsRepeated()) TypeModel.ThrowNestedListsNotSupported(typeof(TItem));
            features.InheritFrom(serializerFeatures);

            int count = TryGetCount(values);

            var category = serializerFeatures.GetCategory();
            var wireType = features.GetWireType();
            if (TypeHelper<TItem>.CanBePacked && !features.IsPackedDisabled() && (count == 0 || count > 1) && serializer is IMeasuringSerializer<TItem> measurer)
            {
                if (category != SerializerFeatures.CategoryScalar) serializerFeatures.ThrowInvalidCategory();
                if (count == 0)
                {
                    WriteZeroLengthPackedHeader(ref state, fieldNumber);
                }
                else
                {
                    WritePacked(ref state, fieldNumber, wireType, values, count, measurer);
                }
            }
            else
            {
                if (count != 0) Write(ref state, fieldNumber, category, wireType, values, serializer, features);
            }
        }

        private static void WriteZeroLengthPackedHeader(ref ProtoWriter.State state, int fieldNumber)
        {
            if (state.Model.OmitsOption(TypeModel.TypeModelOptions.SkipZeroLengthPackedArrays))
            {   // we only need to write these for exact v2 compatibility
                state.WriteFieldHeader(fieldNumber, WireType.String);
                var writer = state.GetWriter();
                writer.AdvanceAndReset(writer.ImplWriteVarint64(ref state, 0UL));
            }
        }

        internal abstract void Write(ref ProtoWriter.State state, int fieldNumber, SerializerFeatures category, WireType wireType, TCollection values, ISerializer<TItem> serializer, SerializerFeatures features);

        // this does *not* dispose the enumerator; if the caller cares: caller does
        [MethodImpl(ProtoReader.HotPath)]
        internal static void Write<TEnumerator>(ref ProtoWriter.State state, int fieldNumber, SerializerFeatures category, WireType wireType, ref TEnumerator values, ISerializer<TItem> serializer, SerializerFeatures features)
            where TEnumerator : IEnumerator<TItem>
        {
            var writer = state.GetWriter();
            bool wrapped = features.HasAny(SerializerFeatures.OptionWrappedValue);
            // when wrapping inside a collection, we always need to write the message header, so:
            // we must use field-presence rules
            if (wrapped) features |= SerializerFeatures.OptionWrappedValueFieldPresence;
            while (values.MoveNext())
            {
                var value = values.Current;

                if (wrapped)
                {
                    state.WriteWrapped<TItem>(fieldNumber, features, value, serializer);
                }
                else
                {
                    if (TypeHelper<TItem>.CanBeNull && TypeHelper<TItem>.ValueChecker.IsNull(value))
                        ThrowHelper.ThrowNullRepeatedContents<TItem>();

                    state.WriteFieldHeader(fieldNumber, wireType);
                    switch (category)
                    {
                        case SerializerFeatures.CategoryMessageWrappedAtRoot:
                        case SerializerFeatures.CategoryMessage:
                            writer.WriteMessage<TItem>(ref state, value, serializer, PrefixStyle.Base128, true);
                            break;
                        case SerializerFeatures.CategoryScalar:
                            serializer.Write(ref state, value);
                            break;
                        default:
                            category.ThrowInvalidCategory();
                            break;
                    }
                }
            }
        }

        internal abstract long Measure(TCollection values, IMeasuringSerializer<TItem> serializer, ISerializationContext context, WireType wireType);

        // this does *not* dispose the enumerator; if the caller cares: caller does
        [MethodImpl(ProtoReader.HotPath)]
        internal static long Measure<TEnumerator>(ref TEnumerator values, IMeasuringSerializer<TItem> serializer, ISerializationContext context, WireType wireType)
            where TEnumerator : IEnumerator<TItem>
        {
            long length = 0;
            while (values.MoveNext())
            {
                length += serializer.Measure(context, wireType, values.Current);
            }
            return length;
        }

        internal abstract void WritePacked(ref ProtoWriter.State state, TCollection values, IMeasuringSerializer<TItem> serializer, WireType wireType);

        // this does *not* dispose the enumerator; if the caller cares: caller does
        [MethodImpl(ProtoReader.HotPath)]
        internal static void WritePacked<TEnumerator>(ref ProtoWriter.State state, ref TEnumerator values, IMeasuringSerializer<TItem> serializer, WireType wireType)
            where TEnumerator : IEnumerator<TItem>
        {
            while (values.MoveNext())
            {
                var value = values.Current;
                state.WireType = wireType; // tell the serializer what we want to do
                serializer.Write(ref state, value);
            }
        }

        private void WritePacked(ref ProtoWriter.State state, int fieldNumber, WireType wireType, TCollection values, int count, IMeasuringSerializer<TItem> serializer)
        {
            long expectedLength;
            switch (wireType)
            {
                case WireType.Fixed32:
                    expectedLength = count * 4;
                    break;
                case WireType.Fixed64:
                    expectedLength = count * 8;
                    break;
                case WireType.Varint:
                case WireType.SignedVarint:
                    expectedLength = Measure(values, serializer, state.Context, wireType);
                    break;
                default:
                    ThrowHelper.ThrowInvalidPackedOperationException(wireType, typeof(TItem));
                    expectedLength = default;
                    break;
            }

            state.WriteFieldHeader(fieldNumber, WireType.String);
            var writer = state.GetWriter();
            writer.AdvanceAndReset(writer.ImplWriteVarint64(ref state, (ulong)expectedLength));
            long before = state.GetPosition();
            WritePacked(ref state, values, serializer, wireType);
            long actualLength = state.GetPosition() - before;
            if (actualLength != expectedLength) ThrowHelper.ThrowInvalidOperationException(
                $"packed encoding length miscalculation for {typeof(TItem).NormalizeName()}, {wireType}; expected {expectedLength}, got {actualLength}");
        }

        /// <summary>If possible to do so *cheaply*, return the count of the items in the collection</summary>
        /// <remarks>TryGetCountDefault can be used as a reasonable fallback</remarks>
        protected abstract int TryGetCount(TCollection values);

        /// <summary>Applies a range of common strategies for cheaply counting collections</summary>
        /// <remarks>This involves multiple tests and exception handling; if your collection is known to be reliable, you should prefer an exposed .Count or similar</remarks>
        protected int TryGetCountDefault(TCollection values)
        {
            try
            {
                return values switch
                {
                    IReadOnlyCollection<TItem> roc => roc.Count, // test this first - most common things implement it
                    ICollection<TItem> collection => collection.Count,
                    ICollection untyped => untyped.Count,
                    null => 0,
                    _ => -1,
                };
            }
            catch
            {   // some types pretend to be countable, but they *lie*
                return -1;
            }
        }

        private void CollectNullWrapped(ref ProtoReader.State state, SerializerFeatures features, ref RepeatedCollector<TItem> collector, ISerializer<TItem> serializer)
        {
            features &= ~(SerializerFeatures.OptionWrappedCollection | SerializerFeatures.OptionWrappedCollectionGroup);
            int fieldNumber;
            var tok = state.StartSubItem();
            // the wrapper's presence is what makes the collection non-null, even with no elements
            collector.MarkStarted();
            while ((fieldNumber = state.ReadFieldHeader()) > 0)
            {
                if (fieldNumber == TypeModel.ListItemTag)
                {
                    CollectRepeated(ref state, features, ref collector, serializer);
                }
                else
                {
                    state.SkipField();
                }
            }
            state.EndSubItem(tok);
        }

        /// <summary>
        /// Deserializes a sequence of values from the supplied reader
        /// </summary>
        /// <remarks>
        /// This builds the collection for one occurrence of the field. A message whose elements are
        /// not contiguous on the wire reaches this once per run, which for an array-shaped
        /// collection copies the whole collection each time; a caller that owns the message's read
        /// loop should prefer <see cref="CollectRepeated(ref ProtoReader.State, SerializerFeatures, ref RepeatedCollector{TItem}, ISerializer{TItem})"/>
        /// per occurrence, and <see cref="CompleteRepeated(ref RepeatedCollector{TItem}, SerializerFeatures, TCollection, ISerializationContext)"/>
        /// once after the loop.
        /// </remarks>
        public TCollection ReadRepeated(ref ProtoReader.State state, SerializerFeatures features, TCollection values, ISerializer<TItem> serializer = null)
        {
            var collector = default(RepeatedCollector<TItem>);
            CollectRepeated(ref state, features, ref collector, serializer);
            return CompleteRepeated(ref collector, features, values, state.Context);
        }

        /// <summary>
        /// Reads one occurrence of a repeated field, appending its elements to <paramref name="collector"/>
        /// without building the collection; see <see cref="RepeatedCollector{T}"/>.
        /// </summary>
        public void CollectRepeated(ref ProtoReader.State state, SerializerFeatures features, ref RepeatedCollector<TItem> collector, ISerializer<TItem> serializer = null)
        {
            if (features.HasAny(SerializerFeatures.OptionWrappedCollection))
            {
                CollectNullWrapped(ref state, features, ref collector, serializer);
                return;
            }

            serializer ??= TypeModel.ResolveSerializer<TItem>(state.Model);
            var serializerFeatures = serializer.Features;
            if (serializerFeatures.IsRepeated()) TypeModel.ThrowNestedListsNotSupported(typeof(TItem));
            features.InheritFrom(serializerFeatures);

            if (features.HasAny(SerializerFeatures.OptionWrappedValue))
                features |= SerializerFeatures.OptionWrappedValueFieldPresence;

            collector.Start();
            state.AppendToBuffer<ISerializer<TItem>, TItem>(features, serializer, ref collector._buffer);
        }

        /// <summary>
        /// Builds the collection from everything <paramref name="collector"/> gathered, merging onto
        /// <paramref name="values"/>, and releases the collector's storage. If the field was never
        /// encountered, <paramref name="values"/> is returned unchanged.
        /// </summary>
        public TCollection CompleteRepeated(ref RepeatedCollector<TItem> collector, SerializerFeatures features, TCollection values, ISerializationContext context)
        {
            if (!collector.HasValue) return values;
            values = Initialize(values, context);
            // once per message rather than once per occurrence, so an interleaved field keeps
            // every element it carried
            if ((features & SerializerFeatures.OptionClearCollection) != 0) values = Clear(values, context);
            if (collector.Count != 0)
            {
                var segment = collector.Segment;
                values = AddRange(values, ref segment, context);
            }
            collector.Dispose();
            return values;
        }


        /// <summary>Ensure that the collection is not nil, if required</summary>
        protected virtual TCollection Initialize(TCollection values, ISerializationContext context) => values;

        /// <summary>Remove any existing contents from the collection</summary>
        protected abstract TCollection Clear(TCollection values, ISerializationContext context);

        /// <summary>Add new contents to the collection</summary>
        protected abstract TCollection AddRange(TCollection values, ref ArraySegment<TItem> newValues, ISerializationContext context);
        // note: not "in" because ArraySegment<T> is not "readonly" on all targeted TFMs
    }

    sealed class StackSerializer<[DynamicallyAccessedMembers(DynamicAccess.Activated)] TCollection, T> : RepeatedSerializer<TCollection, T>
        where TCollection : Stack<T>
    {
        protected override TCollection Initialize(TCollection values, ISerializationContext context)
            => values ?? TypeModel.ActivatorCreate<TCollection>();
        protected override TCollection Clear(TCollection values, ISerializationContext context)
        {
            values.Clear();
            return values;
        }

        protected override int TryGetCount(TCollection values) => values is null ? 0 : values.Count;

        protected override TCollection AddRange(TCollection values, ref ArraySegment<T> newValues, ISerializationContext context)
        {
            newValues.ReverseInPlace();
            foreach (var value in newValues.AsSpan())
                values.Push(value);
            return values;
        }
        internal override long Measure(TCollection values, IMeasuringSerializer<T> serializer, ISerializationContext context, WireType wireType)
        {
            var iter = values.GetEnumerator();
            return Measure(ref iter, serializer, context, wireType);
        }

        internal override void WritePacked(ref ProtoWriter.State state, TCollection values, IMeasuringSerializer<T> serializer, WireType wireType)
        {
            var iter = values.GetEnumerator();
            WritePacked(ref state, ref iter, serializer, wireType);
        }

        internal override void Write(ref ProtoWriter.State state, int fieldNumber, SerializerFeatures category, WireType wireType, TCollection values, ISerializer<T> serializer, SerializerFeatures features)
        {
            var iter = values.GetEnumerator();
            Write(ref state, fieldNumber, category, wireType, ref iter, serializer, features);
        }
    }

    sealed class ListSerializer<T> : ListSerializer<List<T>, T>
    {
        protected override List<T> Initialize(List<T> values, ISerializationContext context)
            => values ?? new List<T>();
    }
    class ListSerializer<[DynamicallyAccessedMembers(DynamicAccess.Activated)] TList, T> : RepeatedSerializer<TList, T>
        where TList : List<T>
    {
        protected override TList Initialize(TList values, ISerializationContext context)
            // note: don't call TypeModel.CreateInstance: *we are the factory*
            => values ?? TypeModel.ActivatorCreate<TList>();

        protected override TList Clear(TList values, ISerializationContext context)
        {
            values.Clear();
            return values;
        }
        protected override TList AddRange(TList values, ref ArraySegment<T> newValues, ISerializationContext context)
        {
            AppendTo(values, newValues);
            return values;
        }

        /// <summary>One block copy into the list's storage, with no boxing of the segment where the runtime allows</summary>
        internal static void AppendTo(List<T> list, ArraySegment<T> newValues)
        {
#if NET8_0_OR_GREATER
            // grows once to fit and copies span-to-span; List<T>.AddRange(IEnumerable<T>) would box the segment
            System.Collections.Generic.CollectionExtensions.AddRange(list, new ReadOnlySpan<T>(newValues.Array, newValues.Offset, newValues.Count));
#else
            list.AddRange(newValues);
#endif
        }

        protected override int TryGetCount(TList values) => values is null ? 0 : values.Count;

        internal override long Measure(TList values, IMeasuringSerializer<T> serializer, ISerializationContext context, WireType wireType)
        {
            var iter = values.GetEnumerator();
            return Measure(ref iter, serializer, context, wireType);
        }
        internal override void WritePacked(ref ProtoWriter.State state, TList values, IMeasuringSerializer<T> serializer, WireType wireType)
        {
            var iter = values.GetEnumerator();
            WritePacked(ref state, ref iter, serializer, wireType);
        }
        internal override void Write(ref ProtoWriter.State state, int fieldNumber, SerializerFeatures category, WireType wireType, TList values, ISerializer<T> serializer, SerializerFeatures features)
        {
            var iter = values.GetEnumerator();
            Write(ref state, fieldNumber, category, wireType, ref iter, serializer, features);
        }
    }

    class EnumerableSerializer<TCollection, [DynamicallyAccessedMembers(DynamicAccess.Activated)] TCreate, T> : RepeatedSerializer<TCollection, T>
        where TCollection : class, IEnumerable<T>
        where TCreate : TCollection
    {
        protected override TCollection Initialize(TCollection values, ISerializationContext context)
            // note: don't call TypeModel.CreateInstance: *we are the factory*
            => values ?? (typeof(TCreate).IsInterface ? (TCollection)(object)new List<T>() : TypeModel.ActivatorCreate<TCreate>());

        protected override int TryGetCount(TCollection values) => TryGetCountDefault(values); // don't trust them much

        internal override long Measure(TCollection values, IMeasuringSerializer<T> serializer, ISerializationContext context, WireType wireType)
        {
            var iter = values.GetEnumerator();
            try
            {
                return Measure(ref iter, serializer, context, wireType);
            }
            finally
            {
                iter?.Dispose();
            }
        }
        internal override void WritePacked(ref ProtoWriter.State state, TCollection values, IMeasuringSerializer<T> serializer, WireType wireType)
        {
            var iter = values.GetEnumerator();
            try
            {
                WritePacked(ref state, ref iter, serializer, wireType);
            }
            finally
            {
                iter?.Dispose();
            }
        }
        internal override void Write(ref ProtoWriter.State state, int fieldNumber, SerializerFeatures category, WireType wireType, TCollection values, ISerializer<T> serializer, SerializerFeatures features)
        {
            var iter = values.GetEnumerator();
            try
            {
                Write(ref state, fieldNumber, category, wireType, ref iter, serializer, features);
            }
            finally
            {
                iter?.Dispose();
            }
        }

        private static void ThrowInvalidCollectionType(object collection)
            => ThrowHelper.ThrowInvalidOperationException($"For repeated data declared as {typeof(TCollection).NormalizeName()}, the *underlying* collection ({collection?.GetType().NormalizeName()}) must implement ICollection<T> and must not declare itself read-only; alternative (more exotic) collections can be used, but must be declared using their well-known form (for example, a member could be declared as ImmutableHashSet<T>)");

        protected override TCollection Clear(TCollection values, ISerializationContext context)
        {
            if (values is ICollection<T> collection && !collection.IsReadOnly)
            {
                collection.Clear();
            }
            else
            {
                if (typeof(TCollection) == typeof(IEnumerable<T>))
                {
                    // this is a recognised case; we'll use the same default type as Initialize
                    values = Initialize(default, context);
                }
                else
                {
                    ThrowInvalidCollectionType(values);
                }
            }
            return values;
        }

        protected override TCollection AddRange(TCollection values, ref ArraySegment<T> newValues, ISerializationContext context)
        {
            switch (values)
            {
                case List<T> list:
                    ListSerializer<List<T>, T>.AppendTo(list, newValues);
                    break;
                case ICollection<T> collection when !collection.IsReadOnly:
                    foreach (var item in newValues.AsSpan())
                        collection.Add(item);
                    break;
                default:
                    ThrowInvalidCollectionType(values);
                    break;
            }
            return values;
        }
    }

    sealed class VectorSerializer<T> : RepeatedSerializer<T[], T>
    {
        protected override T[] Initialize(T[] values, ISerializationContext context)
            => values ?? Array.Empty<T>();
        protected override T[] Clear(T[] values, ISerializationContext context)
            => Array.Empty<T>();
        protected override T[] AddRange(T[] values, ref ArraySegment<T> newValues, ISerializationContext context)
        {
            var arr = new T[values.Length + newValues.Count];
            Array.Copy(values, 0, arr, 0, values.Length);
            Array.Copy(newValues.Array, newValues.Offset, arr, values.Length, newValues.Count);
            return arr;
        }
        protected override int TryGetCount(T[] values) => values is null ? 0 : values.Length;

        internal override long Measure(T[] values, IMeasuringSerializer<T> serializer, ISerializationContext context, WireType wireType)
        {
            var iter = new Enumerator(values);
            return Measure(ref iter, serializer, context, wireType);
        }

        internal override void WritePacked(ref ProtoWriter.State state, T[] values, IMeasuringSerializer<T> serializer, WireType wireType)
        {
            var iter = new Enumerator(values);
            WritePacked(ref state, ref iter, serializer, wireType);
        }

        internal override void Write(ref ProtoWriter.State state, int fieldNumber, SerializerFeatures category, WireType wireType, T[] values, ISerializer<T> serializer, SerializerFeatures features)
        {
            var iter = new Enumerator(values);
            Write(ref state, fieldNumber, category, wireType, ref iter, serializer, features);
        }

        [StructLayout(LayoutKind.Auto)]
        struct Enumerator : IEnumerator<T>
        {
            public readonly void Reset() => ThrowHelper.ThrowNotSupportedException();
            private readonly T[] _array;
            private int _index;
            public Enumerator(T[] array)
            {
                _array = array;
                _index = -1;
            }
            public readonly T Current => _array[_index];

            readonly object IEnumerator.Current => _array[_index];
            public bool MoveNext() => ++_index < _array.Length;
            public readonly void Dispose() { }
        }
    }

    sealed class QueueSerializer<[DynamicallyAccessedMembers(DynamicAccess.Activated)] TCollection, T> : RepeatedSerializer<TCollection, T>
        where TCollection : Queue<T>
    {
        protected override TCollection Initialize(TCollection values, ISerializationContext context)
            => values ?? TypeModel.ActivatorCreate<TCollection>();
        protected override TCollection Clear(TCollection values, ISerializationContext context)
        {
            values.Clear();
            return values;
        }

        protected override int TryGetCount(TCollection values) => values is null ? 0 : values.Count;

        protected override TCollection AddRange(TCollection values, ref ArraySegment<T> newValues, ISerializationContext context)
        {
            foreach (var value in newValues.AsSpan())
                values.Enqueue(value);
            return values;
        }

        internal override long Measure(TCollection values, IMeasuringSerializer<T> serializer, ISerializationContext context, WireType wireType)
        {
            var iter = values.GetEnumerator();
            return Measure(ref iter, serializer, context, wireType);
        }
        internal override void WritePacked(ref ProtoWriter.State state, TCollection values, IMeasuringSerializer<T> serializer, WireType wireType)
        {
            var iter = values.GetEnumerator();
            WritePacked(ref state, ref iter, serializer, wireType);
        }
        internal override void Write(ref ProtoWriter.State state, int fieldNumber, SerializerFeatures category, WireType wireType, TCollection values, ISerializer<T> serializer, SerializerFeatures features)
        {
            var iter = values.GetEnumerator();
            Write(ref state, fieldNumber, category, wireType, ref iter, serializer, features);
        }
    }

    sealed class SetSerializer<[DynamicallyAccessedMembers(DynamicAccess.Activated)] TCollection, T> : RepeatedSerializer<TCollection, T>
        where TCollection : ISet<T>
    {
        protected override TCollection Initialize(TCollection values, ISerializationContext context) =>
            values ?? (typeof(TCollection).IsInterface ? (TCollection)(object)new HashSet<T>() : TypeModel.ActivatorCreate<TCollection>());

        protected override TCollection Clear(TCollection values, ISerializationContext context)
        {
            values.Clear();
            return values;
        }

        protected override int TryGetCount(TCollection values) => values is null ? 0 : values.Count;

        protected override TCollection AddRange(TCollection values, ref ArraySegment<T> newValues, ISerializationContext context)
        {
            values.UnionWith(newValues);
            return values;
        }

        internal override long Measure(TCollection values, IMeasuringSerializer<T> serializer, ISerializationContext context, WireType wireType)
        {
            var iter = values.GetEnumerator();
            return Measure(ref iter, serializer, context, wireType);
        }

        internal override void WritePacked(ref ProtoWriter.State state, TCollection values, IMeasuringSerializer<T> serializer, WireType wireType)
        {
            var iter = values.GetEnumerator();
            WritePacked(ref state, ref iter, serializer, wireType);
        }

        internal override void Write(ref ProtoWriter.State state, int fieldNumber, SerializerFeatures category, WireType wireType, TCollection values, ISerializer<T> serializer, SerializerFeatures features)
        {
            var iter = values.GetEnumerator();
            Write(ref state, fieldNumber, category, wireType, ref iter, serializer, features);
        }
    }

#if NET6_0_OR_GREATER
    sealed class ReadOnlySetSerializer<T> : RepeatedSerializer<IReadOnlySet<T>, T>
    {
        protected override IReadOnlySet<T> Initialize(IReadOnlySet<T> values, ISerializationContext context) => values ?? new HashSet<T>();

        protected override IReadOnlySet<T> Clear(IReadOnlySet<T> values, ISerializationContext context)
        {
            if (values is ISet<T> target && !target.IsReadOnly)
            {
                target.Clear();
                return values;
            }
            return new HashSet<T>();
        }

        protected override int TryGetCount(IReadOnlySet<T> values) => values is null ? 0 : values.Count;

        protected override IReadOnlySet<T> AddRange(IReadOnlySet<T> values, ref ArraySegment<T> newValues, ISerializationContext context)
        {
            if (values is ISet<T> target && !target.IsReadOnly)
            {
                target.UnionWith(newValues);
                return values;
            }

            var resultSet = new HashSet<T>(values.Count + newValues.Count);
            resultSet.UnionWith(values);
            resultSet.UnionWith(newValues);
            return resultSet;
        }
        internal override long Measure(IReadOnlySet<T> values, IMeasuringSerializer<T> serializer, ISerializationContext context, WireType wireType)
        {
            var iter = values.GetEnumerator();
            return Measure(ref iter, serializer, context, wireType);
        }

        internal override void WritePacked(ref ProtoWriter.State state, IReadOnlySet<T> values, IMeasuringSerializer<T> serializer, WireType wireType)
        {
            var iter = values.GetEnumerator();
            WritePacked(ref state, ref iter, serializer, wireType);
        }

        internal override void Write(ref ProtoWriter.State state, int fieldNumber, SerializerFeatures category, WireType wireType, IReadOnlySet<T> values, ISerializer<T> serializer, SerializerFeatures features)
        {
            var iter = values.GetEnumerator();
            Write(ref state, fieldNumber, category, wireType, ref iter, serializer, features);
        }
    }

    class MemorySerializer<T> : RepeatedSerializer<Memory<T>, T>
    {
        protected override Memory<T> Initialize(Memory<T> values, ISerializationContext context) => values;

        protected override int TryGetCount(Memory<T> values) => values.Length;

        internal override long Measure(Memory<T> values, IMeasuringSerializer<T> serializer, ISerializationContext context, WireType wireType)
        {
            long length = 0;
            for (int i = 0; i < values.Length; i++)
            {
                length += serializer.Measure(context, wireType, values.Span[i]);
            }
            return length;
        }

        internal override void WritePacked(ref ProtoWriter.State state, Memory<T> values, IMeasuringSerializer<T> serializer, WireType wireType)
        {
            for (int i = 0; i < values.Length; i++)
            {
                state.WireType = wireType; // tell the serializer what we want to do
                serializer.Write(ref state, values.Span[i]);
            }
        }

        internal override void Write(ref ProtoWriter.State state, int fieldNumber, SerializerFeatures category, WireType wireType, Memory<T> values, ISerializer<T> serializer, SerializerFeatures features)
        {
            var writer = state.GetWriter();
            bool wrapped = features.HasAny(SerializerFeatures.OptionWrappedValue);
            // when wrapping inside a collection, we always need to write the message header, so:
            // we must use field-presence rules
            if (wrapped) features |= SerializerFeatures.OptionWrappedValueFieldPresence;
            for (int i = 0; i < values.Length; i++)
            {
                T value = values.Span[i];

                if (wrapped)
                {
                    state.WriteWrapped(fieldNumber, features, value, serializer);
                }
                else
                {
                    if (TypeHelper<T>.CanBeNull && TypeHelper<T>.ValueChecker.IsNull(value))
                        ThrowHelper.ThrowNullRepeatedContents<T>();

                    state.WriteFieldHeader(fieldNumber, wireType);
                    switch (category)
                    {
                        case SerializerFeatures.CategoryMessageWrappedAtRoot:
                        case SerializerFeatures.CategoryMessage:
                            writer.WriteMessage(ref state, value, serializer, PrefixStyle.Base128, true);
                            break;
                        case SerializerFeatures.CategoryScalar:
                            serializer.Write(ref state, value);
                            break;
                        default:
                            category.ThrowInvalidCategory();
                            break;
                    }
                }
            }
        }

        protected override Memory<T> Clear(Memory<T> values, ISerializationContext context)
        {
            values.Span.Clear();
            return values;
        }

        protected override Memory<T> AddRange(Memory<T> values, ref ArraySegment<T> newValues, ISerializationContext context)
        {
            T[] result = new T[values.Length + newValues.Count];
            values.CopyTo(result);
            newValues.CopyTo(result, values.Length);
            return result;
        }
    }
#endif
}
