
﻿using ProtoBuf.Internal;
using ProtoBuf.Serializers;
using System;
using System.Buffers;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;

namespace ProtoBuf.Meta
{
    internal static class TypeModelExtensions
    {
        [MethodImpl(ProtoReader.HotPath)]
        internal static bool HasOption(this TypeModel? model, TypeModel.TypeModelOptions options)
        {
            var modelOptions = model is null ? TypeModel.DefaultOptions : model.Options;
            return (modelOptions & options) != 0;
        }


        [MethodImpl(ProtoReader.HotPath)]
        internal static bool OmitsOption(this TypeModel? model, TypeModel.TypeModelOptions options)
        {
            var modelOptions = model is null ? TypeModel.DefaultOptions : model.Options;
            return (modelOptions & options) == 0;
        }
    }

    /// <summary>
    /// Provides protobuf serialization support for a number of types
    /// </summary>
    public abstract partial class TypeModel
    {
        // config options

        /// <summary>
        /// Gets or sets the buffer-size to use when writing messages via <see cref="IBufferWriter{T}"/>.
        /// </summary>
        /// <remarks>Values below <see cref="MinimumBufferSize"/> are raised to it; non-positive
        /// values select the default. The property reports the value actually in use.</remarks>
        public int BufferSize
        {
            get => _bufferSize;
            set => _bufferSize = value <= 0 ? BufferPool.BUFFER_LENGTH // use default if invalid
                : (value < MinimumBufferSize ? MinimumBufferSize : value);
        }

        /// <summary>
        /// The smallest chunk a writer will lease from an <see cref="IBufferWriter{T}"/>.
        /// </summary>
        /// <remarks>
        /// Two floors in one number. The hard one is correctness: the buffer-writer backend
        /// checks for room once per op and then writes up to 10 bytes, so a lease narrower than
        /// that overruns it - an <see cref="IBufferWriter{T}"/> only promises the hint, and a
        /// strict one gives exactly that. The rest is policy: every lease costs a
        /// GetMemory/Advance pair, which on a real pipe may rent or allocate, so tiny chunks are
        /// pathological however correct. 128 is comfortably above the first and cheap against
        /// the second. See notes/nano-writer.md, the presized buffer core.
        /// </remarks>
        public const int MinimumBufferSize = 128;
        /// <summary>
        /// Gets or sets the max serialization/deserialization depth
        /// </summary>
        public int MaxDepth
        {
            get => _maxDepth;
            set => _maxDepth = value <= 0 ? DefaultMaxDepth : value; // use default if invalid
        }

        private int _bufferSize = BufferPool.BUFFER_LENGTH, _maxDepth = DefaultMaxDepth;
        internal const int DefaultMaxDepth = 512;

        /// <summary>
        /// Gets a cached serializer for a type, as offered by a given provider; null if the provider
        /// does not serialize <typeparamref name="T"/>
        /// </summary>
        [MethodImpl(ProtoReader.HotPath)]
        protected static ISerializer<T>? GetSerializer<[DynamicallyAccessedMembers(DynamicAccess.Serializer)] TProvider, [DynamicallyAccessedMembers(DynamicAccess.ContractType)] T>()
            where TProvider : class
            => SerializerCache<TProvider, T>.InstanceField;

        /// <summary>
        /// Specifies optional behaviors associated with a type model
        /// </summary>
        [Flags]
        public enum TypeModelOptions
        {
            /// <summary>
            /// No additional options
            /// </summary>
            None = 0,
            /// <summary>
            /// Should the deserializer attempt to avoid duplicate copies of the same string?
            /// </summary>
            InternStrings = 1 << 0,
            /// <summary>
            /// Should the <c>Kind</c> be included on date/time values?
            /// </summary>
            IncludeDateTimeKind = 1 << 1,
            /// <summary>
            /// Should zero-length packed arrays be serialized? (this is the v2 behavior, but skipping them is more efficient)
            /// </summary>
            SkipZeroLengthPackedArrays = 1 << 2,
            /// <summary>
            /// Should root-values allow "packed" encoding? (v2 does not support this)
            /// </summary>
            AllowPackedEncodingAtRoot = 1 << 3,
        }

        /// <summary>
        /// Specifies optional behaviors associated with this model
        /// </summary>
        public virtual TypeModelOptions Options => DefaultOptions;

        internal const TypeModelOptions DefaultOptions = 0; // important: WriteConstructorsAndOverrides only overrides if different

        /// <summary>
        /// Resolve a System.Type to the compiler-specific type
        /// </summary>
        [Obsolete("This API is no longer required and may be removed in a future release")]
        protected internal Type MapType(Type type) => type;

        /// <summary>
        /// Resolve a System.Type to the compiler-specific type
        /// </summary>
        [Obsolete("This API is no longer required and may be removed in a future release")]
        protected internal Type MapType(Type type, bool demand) => type;

        [SuppressMessage("Style", "IDE0066:Convert switch statement to expression", Justification = "Readability")]
        /// <remarks><paramref name="type"/> is dereferenced on the first line, so it is not optional
        /// whatever the callers' own parameters say.</remarks>
        internal static WireType GetWireType(TypeModel? model, DataFormat format, Type type)
        {
            if (type.IsEnum) return WireType.Varint;

            if (model is not null && model.CanSerializeContractType(type))
            {
                return format == DataFormat.Group ? WireType.StartGroup : WireType.String;
            }

            switch (Helpers.GetTypeCode(type))
            {
                case ProtoTypeCode.Int64:
                case ProtoTypeCode.UInt64:
                    return format == DataFormat.FixedSize ? WireType.Fixed64 : WireType.Varint;
                case ProtoTypeCode.Int16:
                case ProtoTypeCode.Int32:
                case ProtoTypeCode.UInt16:
                case ProtoTypeCode.UInt32:
                case ProtoTypeCode.Boolean:
                case ProtoTypeCode.SByte:
                case ProtoTypeCode.Byte:
                case ProtoTypeCode.Char:
                    return format == DataFormat.FixedSize ? WireType.Fixed32 : WireType.Varint;
                case ProtoTypeCode.Double:
                    return WireType.Fixed64;
                case ProtoTypeCode.Single:
                    return WireType.Fixed32;
                case ProtoTypeCode.String:
                case ProtoTypeCode.DateTime:
                case ProtoTypeCode.Decimal:
                case ProtoTypeCode.ByteArray:
                case ProtoTypeCode.ByteArraySegment:
                case ProtoTypeCode.ByteMemory:
                case ProtoTypeCode.ByteReadOnlyMemory:
                case ProtoTypeCode.TimeSpan:
                case ProtoTypeCode.Guid:
                case ProtoTypeCode.Uri:
                    return WireType.String;
            }
            return WireType.None;
        }

        /// <summary>
        /// Indicates whether a type is known to the model
        /// </summary>
        internal virtual bool IsKnownType<T>(CompatibilityLevel ambient)
            => (TypeHelper<T>.IsReferenceType | !TypeHelper<T>.CanBeNull) // don't claim T?
            && GetSerializerCore<T>(ambient) is object;

        internal const SerializerFeatures FromAux = (SerializerFeatures)(1 << 30);

        /// <summary>
        /// This is the more "complete" version of Serialize, which handles single instances of mapped types.
        /// The value is written as a complete field, including field-header and (for sub-objects) a
        /// length-prefix
        /// In addition to that, this provides support for:
        ///  - basic values; individual int / string / Guid / etc
        ///  - IEnumerable sequences of any type handled by TrySerializeAuxiliaryType
        ///  
        /// </summary>
        internal bool TrySerializeAuxiliaryType(ref ProtoWriter.State state, Type? type, DataFormat format, int tag, object? value, bool isInsideList, object? parentList, bool isRoot)
        {
            PrepareDeserialize(value, ref type);

            WireType wireType = GetWireType(this, format, type);
            if (DynamicStub.CanSerialize(type, this, out var features))
            {
                var scope = NormalizeAuxScope(features, isInsideList, type, isRoot);
                try
                {
                    if (!DynamicStub.TrySerializeAny(tag, wireType.AsFeatures() | FromAux, type, this, ref state, value))
                        ThrowUnexpectedType(type, this);
                }
                catch (Exception ex)
                {
                    ThrowHelper.ThrowProtoException(ex.Message + $"; scope: {scope}, features: {features}; type: {type.NormalizeName()}", ex);
                }
                return true;
            }

            // now attempt to handle sequences (including arrays and lists)
            if (value is IEnumerable sequence)
            {
                if (isInsideList) ThrowNestedListsNotSupported(parentList?.GetType());
                foreach (object item in sequence)
                {
                    ThrowHelper.ThrowIfNullReference(item);
                    if (!TrySerializeAuxiliaryType(ref state, null, format, tag, item, true, sequence, isRoot))
                    {
                        ThrowUnexpectedType(item.GetType(), this);
                    }
                }
                return true;
            }
            return false;
        }

        static ObjectScope NormalizeAuxScope(SerializerFeatures features, bool isInsideList, Type type, bool isRoot)
        {
            switch (features.GetCategory())
            {
                case SerializerFeatures.CategoryRepeated:
                    if (isInsideList) ThrowNestedListsNotSupported(type);
                    ThrowHelper.ThrowNotSupportedException("A repeated type was not expected as an aux type: " + type.NormalizeName());
                    return ObjectScope.NakedMessage;
                case SerializerFeatures.CategoryMessage:
                    return ObjectScope.WrappedMessage;
                case SerializerFeatures.CategoryMessageWrappedAtRoot:
                    return (isInsideList | isRoot) ? ObjectScope.WrappedMessage : ObjectScope.LikeRoot;
                case SerializerFeatures.CategoryScalar:
                    return ObjectScope.Scalar;
                default:
                    features.ThrowInvalidCategory();
                    return default;
            }
        }

        /// <summary>
        /// Writes a protocol-buffer representation of the given instance to the supplied stream.
        /// </summary>
        /// <param name="value">The existing instance to be serialized (cannot be null).</param>
        /// <param name="dest">The destination stream to write to.</param>
        public void Serialize(Stream dest, object value)
        {
            var state = ProtoWriter.State.Create(dest, this);
            try
            {
                SerializeRootFallback(ref state, value);
            }
            finally
            {
                state.Dispose();
            }
        }

        /// <summary>
        /// Writes a protocol-buffer representation of the given instance to the supplied stream.
        /// </summary>
        /// <param name="value">The existing instance to be serialized (cannot be null).</param>
        /// <param name="dest">The destination stream to write to.</param>
        /// <param name="context">Additional information about this serialization operation.</param>
        public void Serialize(Stream dest, object value, SerializationContext context)
        {
            var state = ProtoWriter.State.Create(dest, this, context);
            try
            {
                SerializeRootFallback(ref state, value);
            }
            finally
            {
                state.Dispose();
            }
        }

        /// <summary>
        /// Writes a protocol-buffer representation of the given instance to the supplied writer.
        /// </summary>
        /// <param name="value">The existing instance to be serialized (cannot be null).</param>
        /// <param name="dest">The destination stream to write to.</param>
        /// <param name="userState">Additional information about this serialization operation.</param>
        public void Serialize(IBufferWriter<byte> dest, object value, object? userState = default)
        {
            var state = ProtoWriter.State.Create(dest, this, userState);
            try
            {
                SerializeRootFallback(ref state, value);
            }
            finally
            {
                state.Dispose();
            }
        }

        internal void SerializeRootFallback(ref ProtoWriter.State state, object value)
        {
            var type = value.GetType();
            try
            {
                if (!DynamicStub.TrySerializeRoot(type, this, ref state, value))
                {
#if FEAT_DYNAMIC_REF
                    state.SetRootObject(value);
#endif
                    if (!TrySerializeAuxiliaryType(ref state, type, DataFormat.Default, TypeModel.ListItemTag, value, false, null, isRoot: true))
                    {
                        ThrowUnexpectedType(type, this);
                    }
                    state.Close();
                }
            }
            catch
            {
                state.Abandon();
                throw;
            }
        }

        /// <summary>
        /// Writes a protocol-buffer representation of the given instance to the supplied stream.
        /// </summary>
        /// <param name="value">The existing instance to be serialized (cannot be null).</param>
        /// <param name="dest">The destination stream to write to.</param>
        /// <param name="userState">Additional information about this serialization operation.</param>
        public long Serialize<[DynamicallyAccessedMembers(DynamicAccess.ContractType)] T>(Stream dest, T value, object? userState = null)
        {
            var state = ProtoWriter.State.Create(dest, this, userState);
            try
            {
                return SerializeImpl<T>(ref state, value);
            }
            finally
            {
                state.Dispose();
            }
        }

        /// <summary>
        /// Writes a protocol-buffer representation of the given instance to the supplied writer.
        /// </summary>
        /// <param name="value">The existing instance to be serialized (cannot be null).</param>
        /// <param name="dest">The destination stream to write to.</param>
        /// <param name="userState">Additional information about this serialization operation.</param>
        public long Serialize<[DynamicallyAccessedMembers(DynamicAccess.ContractType)] T>(IBufferWriter<byte> dest, T value, object? userState = null)
        {
            var state = ProtoWriter.State.Create(dest, this, userState);
            try
            {
                return SerializeImpl<T>(ref state, value);
            }
            finally
            {
                state.Dispose();
            }
        }

        /// <summary>
        /// Calculates the length of a protocol-buffer payload for an item
        /// </summary>
        public MeasureState<T> Measure<[DynamicallyAccessedMembers(DynamicAccess.ContractType)] T>(T value, object? userState = null, long abortAfter = -1)
            => new MeasureState<T>(this, value, userState, abortAfter);

        /// <summary>
        /// Writes a protocol-buffer representation of the given instance to the supplied writer.
        /// </summary>
        /// <param name="value">The existing instance to be serialized (cannot be null).</param>
        /// <param name="dest">The destination writer to write to.</param>
        [Obsolete(ProtoReader.PreferStateAPI, false)]
        public void Serialize(ProtoWriter dest, object value)
        {
            var state = dest.DefaultState();
            SerializeRootFallback(ref state, value);
            dest.Solidify(ref state);
        }

        internal static long SerializeImpl<[DynamicallyAccessedMembers(DynamicAccess.ContractType)] T>(ref ProtoWriter.State state, T value)
        {
            if (TypeHelper<T>.CanBeNull && TypeHelper<T>.ValueChecker.IsNull(value)) return 0;

            var serializer = TryGetSerializer<T>(state.Model);
            if (serializer is null)
            {
                var model = state.Model;
                ThrowHelper.ThrowIfNullReference(model); // with no model there is nothing to fall back to
                long position = state.GetPosition();
#pragma warning disable CS8604 // the null test at the top of this method is what excludes null here; the compiler cannot correlate it with TypeHelper<T>
                model.SerializeRootFallback(ref state, value);
#pragma warning restore CS8604
                return state.GetPosition() - position;
            }
            else
            {
                return state.SerializeRoot<T>(value, serializer);
            }
        }

        /// <summary>
        /// Applies a protocol-buffer stream to an existing instance (or null), using length-prefixed
        /// data - useful with network IO.
        /// </summary>
        /// <param name="type">The type being merged.</param>
        /// <param name="value">The existing instance to be modified (can be null).</param>
        /// <param name="source">The binary stream to apply to the instance (cannot be null).</param>
        /// <param name="style">How to encode the length prefix.</param>
        /// <param name="fieldNumber">The tag used as a prefix to each record (only used with base-128 style prefixes).</param>
        /// <returns>The updated instance; this may be different to the instance argument if
        /// either the original instance was null, or the stream defines a known sub-type of the
        /// original instance.</returns>
        public object? DeserializeWithLengthPrefix(Stream source, object? value, [DynamicallyAccessedMembers(DynamicAccess.ContractType)] Type? type, PrefixStyle style, int fieldNumber)
            => DeserializeWithLengthPrefix(source, value, type, style, fieldNumber, null, out long _);

        /// <summary>
        /// Applies a protocol-buffer stream to an existing instance (or null), using length-prefixed
        /// data - useful with network IO.
        /// </summary>
        /// <param name="type">The type being merged.</param>
        /// <param name="value">The existing instance to be modified (can be null).</param>
        /// <param name="source">The binary stream to apply to the instance (cannot be null).</param>
        /// <param name="style">How to encode the length prefix.</param>
        /// <param name="expectedField">The tag used as a prefix to each record (only used with base-128 style prefixes).</param>
        /// <param name="resolver">Used to resolve types on a per-field basis.</param>
        /// <returns>The updated instance; this may be different to the instance argument if
        /// either the original instance was null, or the stream defines a known sub-type of the
        /// original instance.</returns>
        public object? DeserializeWithLengthPrefix(Stream source, object? value, [DynamicallyAccessedMembers(DynamicAccess.ContractType)] Type? type, PrefixStyle style, int expectedField, TypeResolver? resolver)
            => DeserializeWithLengthPrefix(source, value, type, style, expectedField, resolver, out long _);

        /// <summary>
        /// Applies a protocol-buffer stream to an existing instance (or null), using length-prefixed
        /// data - useful with network IO.
        /// </summary>
        /// <param name="type">The type being merged.</param>
        /// <param name="value">The existing instance to be modified (can be null).</param>
        /// <param name="source">The binary stream to apply to the instance (cannot be null).</param>
        /// <param name="style">How to encode the length prefix.</param>
        /// <param name="expectedField">The tag used as a prefix to each record (only used with base-128 style prefixes).</param>
        /// <param name="resolver">Used to resolve types on a per-field basis.</param>
        /// <param name="bytesRead">Returns the number of bytes consumed by this operation (includes length-prefix overheads and any skipped data).</param>
        /// <returns>The updated instance; this may be different to the instance argument if
        /// either the original instance was null, or the stream defines a known sub-type of the
        /// original instance.</returns>
        public object? DeserializeWithLengthPrefix(Stream source, object? value, [DynamicallyAccessedMembers(DynamicAccess.ContractType)] Type? type, PrefixStyle style, int expectedField, TypeResolver? resolver, out int bytesRead)
        {
            object? result = DeserializeWithLengthPrefix(source, value, type, style, expectedField, resolver, out long bytesRead64, out bool _, null);
            bytesRead = checked((int)bytesRead64);
            return result;
        }

        /// <summary>
        /// Applies a protocol-buffer stream to an existing instance (or null), using length-prefixed
        /// data - useful with network IO.
        /// </summary>
        /// <param name="type">The type being merged.</param>
        /// <param name="value">The existing instance to be modified (can be null).</param>
        /// <param name="source">The binary stream to apply to the instance (cannot be null).</param>
        /// <param name="style">How to encode the length prefix.</param>
        /// <param name="expectedField">The tag used as a prefix to each record (only used with base-128 style prefixes).</param>
        /// <param name="resolver">Used to resolve types on a per-field basis.</param>
        /// <param name="bytesRead">Returns the number of bytes consumed by this operation (includes length-prefix overheads and any skipped data).</param>
        /// <returns>The updated instance; this may be different to the instance argument if
        /// either the original instance was null, or the stream defines a known sub-type of the
        /// original instance.</returns>
        public object? DeserializeWithLengthPrefix(Stream source, object? value, [DynamicallyAccessedMembers(DynamicAccess.ContractType)] Type? type, PrefixStyle style, int expectedField, TypeResolver? resolver, out long bytesRead) => DeserializeWithLengthPrefix(source, value, type, style, expectedField, resolver, out bytesRead, out bool _, null);

        private object? DeserializeWithLengthPrefix(Stream source, object? value, [DynamicallyAccessedMembers(DynamicAccess.ContractType)] Type? type, PrefixStyle style, int expectedField, TypeResolver? resolver, out long bytesRead, out bool haveObject, SerializationContext? context)
        {
            haveObject = false;
            bool skip;
            long len;
            bytesRead = 0;
            if (type is null && (style != PrefixStyle.Base128 || resolver is null))
            {
                ThrowHelper.ThrowInvalidOperationException("A type must be provided unless base-128 prefixing is being used in combination with a resolver");
            }
            do
            {
                bool expectPrefix = expectedField > 0 || resolver is not null;
                len = ProtoReader.ReadLongLengthPrefix(source, expectPrefix, style, out int actualField, out int tmpBytesRead);
                if (tmpBytesRead == 0) return value;
                bytesRead += tmpBytesRead;
                if (len < 0) return value;

                switch (style)
                {
                    case PrefixStyle.Base128:
                        if (expectPrefix && expectedField == 0 && type is null && resolver is not null)
                        {
                            type = resolver(actualField);
                            skip = type is null;
                        }
                        else { skip = expectedField != actualField; }
                        break;
                    default:
                        skip = false;
                        break;
                }

                if (skip)
                {
                    if (len == long.MaxValue) ThrowHelper.ThrowInvalidOperationException();
                    ProtoReader.Seek(source, len, null);
                    bytesRead += len;
                }
            } while (skip);

            var state = ProtoReader.State.Create(source, this, context, len);
            try
            {
                if (IsDefined(type) && !type.IsEnum)
                {
                    value = Deserialize(ObjectScope.LikeRoot, ref state, type, value);
                }
                else
                {
                    if (!(TryDeserializeAuxiliaryType(ref state, DataFormat.Default, TypeModel.ListItemTag, type, ref value, true, false, true, false, null, isRoot: true) || len == 0))
                    {
                        TypeModel.ThrowUnexpectedType(type, this); // throws
                    }
                }
                bytesRead += state.GetPosition();
            }
            finally
            {
                state.Dispose();
            }
            haveObject = true;
            return value;
        }

        /// <summary>
        /// Reads a sequence of consecutive length-prefixed items from a stream, using
        /// either base-128 or fixed-length prefixes. Base-128 prefixes with a tag
        /// are directly comparable to serializing multiple items in succession
        /// (use the <see cref="TypeModel.ListItemTag"/> tag to emulate the implicit behavior
        /// when serializing a list/array). When a tag is
        /// specified, any records with different tags are silently omitted. The
        /// tag is ignored. The tag is ignores for fixed-length prefixes.
        /// </summary>
        /// <param name="source">The binary stream containing the serialized records.</param>
        /// <param name="style">The prefix style used in the data.</param>
        /// <param name="expectedField">The tag of records to return (if non-positive, then no tag is
        /// expected and all records are returned).</param>
        /// <param name="resolver">On a field-by-field basis, the type of object to deserialize (can be null if "type" is specified). </param>
        /// <param name="type">The type of object to deserialize (can be null if "resolver" is specified).</param>
        /// <returns>The sequence of deserialized objects.</returns>
        public IEnumerable DeserializeItems(System.IO.Stream source, [DynamicallyAccessedMembers(DynamicAccess.ContractType)] Type? type, PrefixStyle style, int expectedField, TypeResolver? resolver)
        {
            return DeserializeItems(source, type, style, expectedField, resolver, null);
        }
        /// <summary>
        /// Reads a sequence of consecutive length-prefixed items from a stream, using
        /// either base-128 or fixed-length prefixes. Base-128 prefixes with a tag
        /// are directly comparable to serializing multiple items in succession
        /// (use the <see cref="TypeModel.ListItemTag"/> tag to emulate the implicit behavior
        /// when serializing a list/array). When a tag is
        /// specified, any records with different tags are silently omitted. The
        /// tag is ignored. The tag is ignores for fixed-length prefixes.
        /// </summary>
        /// <param name="source">The binary stream containing the serialized records.</param>
        /// <param name="style">The prefix style used in the data.</param>
        /// <param name="expectedField">The tag of records to return (if non-positive, then no tag is
        /// expected and all records are returned).</param>
        /// <param name="resolver">On a field-by-field basis, the type of object to deserialize (can be null if "type" is specified). </param>
        /// <param name="type">The type of object to deserialize (can be null if "resolver" is specified).</param>
        /// <returns>The sequence of deserialized objects.</returns>
        /// <param name="context">Additional information about this serialization operation.</param>
        public IEnumerable DeserializeItems(System.IO.Stream source, [DynamicallyAccessedMembers(DynamicAccess.ContractType)] Type? type, PrefixStyle style, int expectedField, TypeResolver? resolver, SerializationContext? context)
        {
            return new DeserializeItemsIterator(this, source, type, style, expectedField, resolver, context);
        }

        /// <summary>
        /// Reads a sequence of consecutive length-prefixed items from a stream, using
        /// either base-128 or fixed-length prefixes. Base-128 prefixes with a tag
        /// are directly comparable to serializing multiple items in succession
        /// (use the <see cref="TypeModel.ListItemTag"/> tag to emulate the implicit behavior
        /// when serializing a list/array). When a tag is
        /// specified, any records with different tags are silently omitted. The
        /// tag is ignored. The tag is ignores for fixed-length prefixes.
        /// </summary>
        /// <typeparam name="T">The type of object to deserialize.</typeparam>
        /// <param name="source">The binary stream containing the serialized records.</param>
        /// <param name="style">The prefix style used in the data.</param>
        /// <param name="expectedField">The tag of records to return (if non-positive, then no tag is
        /// expected and all records are returned).</param>
        /// <returns>The sequence of deserialized objects.</returns>
        public IEnumerable<T> DeserializeItems<[DynamicallyAccessedMembers(DynamicAccess.ContractType)] T>(Stream source, PrefixStyle style, int expectedField)
        {
            return DeserializeItems<T>(source, style, expectedField, null);
        }
        /// <summary>
        /// Reads a sequence of consecutive length-prefixed items from a stream, using
        /// either base-128 or fixed-length prefixes. Base-128 prefixes with a tag
        /// are directly comparable to serializing multiple items in succession
        /// (use the <see cref="TypeModel.ListItemTag"/> tag to emulate the implicit behavior
        /// when serializing a list/array). When a tag is
        /// specified, any records with different tags are silently omitted. The
        /// tag is ignored. The tag is ignores for fixed-length prefixes.
        /// </summary>
        /// <typeparam name="T">The type of object to deserialize.</typeparam>
        /// <param name="source">The binary stream containing the serialized records.</param>
        /// <param name="style">The prefix style used in the data.</param>
        /// <param name="expectedField">The tag of records to return (if non-positive, then no tag is
        /// expected and all records are returned).</param>
        /// <returns>The sequence of deserialized objects.</returns>
        /// <param name="context">Additional information about this serialization operation.</param>
        public IEnumerable<T> DeserializeItems<[DynamicallyAccessedMembers(DynamicAccess.ContractType)] T>(Stream source, PrefixStyle style, int expectedField, SerializationContext? context)
        {
            return new DeserializeItemsIterator<T>(this, source, style, expectedField, context);
        }

        private sealed class DeserializeItemsIterator<T> : DeserializeItemsIterator,
            IEnumerator<T>,
            IEnumerable<T>
        {
            IEnumerator<T> IEnumerable<T>.GetEnumerator() { return this; }
            // only defined after a MoveNext that answered true, where it holds the item just read;
            // outside that window IEnumerator leaves Current undefined, as the BCL's own do
            #pragma warning disable CS8600, CS8603 // possible null conversion and return
            public new T Current { get { return (T)base.Current; } }
            #pragma warning restore CS8600, CS8603
            void IDisposable.Dispose() { }
            public DeserializeItemsIterator(TypeModel model, Stream source, PrefixStyle style, int expectedField, SerializationContext? context)
                : base(model, source, typeof(T), style, expectedField, null, context) { }
        }

        private class DeserializeItemsIterator : IEnumerator, IEnumerable
        {
            IEnumerator IEnumerable.GetEnumerator() { return this; }
            private bool haveObject;
            private object? current;
            public bool MoveNext()
            {
                if (haveObject)
                {
                    current = model.DeserializeWithLengthPrefix(source, null, type, style, expectedField, resolver, out long _, out haveObject, context);
                }
                return haveObject;
            }
            void IEnumerator.Reset() { ThrowHelper.ThrowNotSupportedException(); }
            public object? Current { get { return current; } }
            private readonly Stream source;
            private readonly Type? type;
            private readonly PrefixStyle style;
            private readonly int expectedField;
            private readonly TypeResolver? resolver;
            private readonly TypeModel model;
            private readonly SerializationContext? context;
            public DeserializeItemsIterator(TypeModel model, Stream source, Type? type, PrefixStyle style, int expectedField, TypeResolver? resolver, SerializationContext? context)
            {
                haveObject = true;
                this.source = source;
                this.type = type;
                this.style = style;
                this.expectedField = expectedField;
                this.resolver = resolver;
                this.model = model;
                this.context = context;
            }
        }

        /// <summary>
        /// Writes a protocol-buffer representation of the given instance to the supplied stream,
        /// with a length-prefix. This is useful for socket programming,
        /// as DeserializeWithLengthPrefix can be used to read the single object back
        /// from an ongoing stream.
        /// </summary>
        /// <param name="type">The type being serialized.</param>
        /// <param name="value">The existing instance to be serialized (cannot be null).</param>
        /// <param name="style">How to encode the length prefix.</param>
        /// <param name="dest">The destination stream to write to.</param>
        /// <param name="fieldNumber">The tag used as a prefix to each record (only used with base-128 style prefixes).</param>
        public void SerializeWithLengthPrefix(Stream dest, object value, [DynamicallyAccessedMembers(DynamicAccess.ContractType)] Type type, PrefixStyle style, int fieldNumber)
        {
            SerializeWithLengthPrefix(dest, value, type, style, fieldNumber, null);
        }

        /// <summary>
        /// Writes a protocol-buffer representation of the given instance to the supplied stream,
        /// with a length-prefix. This is useful for socket programming,
        /// as DeserializeWithLengthPrefix can be used to read the single object back
        /// from an ongoing stream.
        /// </summary>
        /// <param name="type">The type being serialized.</param>
        /// <param name="value">The existing instance to be serialized (cannot be null).</param>
        /// <param name="style">How to encode the length prefix.</param>
        /// <param name="dest">The destination stream to write to.</param>
        /// <param name="fieldNumber">The tag used as a prefix to each record (only used with base-128 style prefixes).</param>
        /// <param name="context">Additional information about this serialization operation.</param>
        public void SerializeWithLengthPrefix(Stream dest, object value, [DynamicallyAccessedMembers(DynamicAccess.ContractType)] Type type, PrefixStyle style, int fieldNumber, SerializationContext? context)
        {
            if (type is null)
            {
                ThrowHelper.ThrowIfNull(value, nameof(value));
                type = value.GetType();
            }

            var state = ProtoWriter.State.Create(dest, this, context);
            try
            {
                switch (style)
                {
                    case PrefixStyle.None:
                        if (!DynamicStub.TrySerializeRoot(type, this, ref state, value))
                            ThrowUnexpectedType(type, this);
                        break;
                    case PrefixStyle.Base128:
                    case PrefixStyle.Fixed32:
                    case PrefixStyle.Fixed32BigEndian:
                        state.WriteObject(value, type, style, fieldNumber);
                        break;
                    default:
                        ThrowHelper.ThrowArgumentOutOfRangeException(nameof(style));
                        break;
                }
                state.Flush();
                state.Close();
            }
            catch
            {
                state.Abandon();
                throw;
            }
            finally
            {
                state.Dispose();
            }
        }
        /// <summary>
        /// Applies a protocol-buffer stream to an existing instance (which may be null).
        /// </summary>
        /// <param name="type">The type (including inheritance) to consider.</param>
        /// <param name="value">The existing instance to be modified (can be null).</param>
        /// <param name="source">The binary stream to apply to the instance (cannot be null).</param>
        /// <returns>The updated instance; this may be different to the instance argument if
        /// either the original instance was null, or the stream defines a known sub-type of the
        /// original instance.</returns>
        [Browsable(false), EditorBrowsable(EditorBrowsableState.Never)]
        public object? Deserialize(Stream source, object? value, [DynamicallyAccessedMembers(DynamicAccess.ContractType)] Type? type)
        {
            using var state = ProtoReader.State.Create(source, this, null, ProtoReader.TO_EOF);
            return state.DeserializeRootFallback(value, type);
        }

        /// <summary>
        /// Applies a protocol-buffer stream to an existing instance (which may be null).
        /// </summary>
        /// <param name="type">The type (including inheritance) to consider.</param>
        /// <param name="value">The existing instance to be modified (can be null).</param>
        /// <param name="source">The binary stream to apply to the instance (cannot be null).</param>
        /// <returns>The updated instance; this may be different to the instance argument if
        /// either the original instance was null, or the stream defines a known sub-type of the
        /// original instance.</returns>
        /// <param name="context">Additional information about this serialization operation.</param>
        [Browsable(false), EditorBrowsable(EditorBrowsableState.Never)]
        public object? Deserialize(Stream source, object? value, [DynamicallyAccessedMembers(DynamicAccess.ContractType)] Type? type, SerializationContext? context)
        {
            using var state = ProtoReader.State.Create(source, this, context, ProtoReader.TO_EOF);
            return state.DeserializeRootFallback(value, type);
        }

        /// <summary>
        /// Applies a protocol-buffer stream to an existing instance (which may be null).
        /// </summary>
        /// <typeparam name="T">The type (including inheritance) to consider.</typeparam>
        /// <param name="userState">Additional information about this serialization operation.</param>
        /// <param name="source">The binary stream to apply to the instance (cannot be null).</param>
        /// <param name="value">The existing instance to be modified (can be null).</param>
        /// <returns>The updated instance; this may be different to the instance argument if
        /// either the original instance was null, or the stream defines a known sub-type of the
        /// original instance.</returns>
        public T Deserialize<[DynamicallyAccessedMembers(DynamicAccess.ContractType)] T>(Stream source, T? value = default, object? userState = null)
        {
            using var state = ProtoReader.State.Create(source, this, userState);
            return state.DeserializeRootImpl<T>(value);
        }

        /// <summary>
        /// Applies a protocol-buffer stream to an existing instance (which may be null).
        /// </summary>
        /// <typeparam name="T">The type (including inheritance) to consider.</typeparam>
        /// <param name="userState">Additional information about this serialization operation.</param>
        /// <param name="source">The binary stream to apply to the instance (cannot be null).</param>
        /// <param name="value">The existing instance to be modified (can be null).</param>
        /// <returns>The updated instance; this may be different to the instance argument if
        /// either the original instance was null, or the stream defines a known sub-type of the
        /// original instance.</returns>
        public T Deserialize<[DynamicallyAccessedMembers(DynamicAccess.ContractType)] T>(ReadOnlyMemory<byte> source, T? value = default, object? userState = null)
        {
            using var state = ProtoReader.State.Create(source, this, userState);
            return state.DeserializeRootImpl<T>(value);
        }

        /// <summary>
        /// Applies a protocol-buffer stream to an existing instance (which may be null).
        /// </summary>
        /// <typeparam name="T">The type (including inheritance) to consider.</typeparam>
        /// <param name="userState">Additional information about this serialization operation.</param>
        /// <param name="source">The binary stream to apply to the instance (cannot be null).</param>
        /// <param name="value">The existing instance to be modified (can be null).</param>
        /// <returns>The updated instance; this may be different to the instance argument if
        /// either the original instance was null, or the stream defines a known sub-type of the
        /// original instance.</returns>
        public unsafe T Deserialize<[DynamicallyAccessedMembers(DynamicAccess.ContractType)] T>(ReadOnlySpan<byte> source, T? value = default, object? userState = null)
        {
            // as an implementation detail, we sometimes need to be able to use iterator blocks etc - which
            // means we need to be able to persist the span as a memory; the only way to do this
            // *safely and reliably* is to pint the span for the duration of the deserialize, and throw the
            // pointer into a custom MemoryManager<byte> (pool the manager to reduce allocations)
            fixed (byte* ptr = source)
            {
                FixedMemoryManager? wrapper = null;
                ProtoReader.State state = default;
                try
                {
                    wrapper = Pool<FixedMemoryManager>.TryGet() ?? new FixedMemoryManager();
                    state = ProtoReader.State.Create(wrapper.Init(ptr, source.Length), this, userState);
                    return state.DeserializeRootImpl<T>(value);
                }
                finally
                {
                    state.Dispose();
                    Pool<FixedMemoryManager>.Put(wrapper);
                }
            }
        }

        /// <summary>
        /// Applies a protocol-buffer stream to an existing instance (which may be null).
        /// </summary>
        /// <typeparam name="T">The type (including inheritance) to consider.</typeparam>
        /// <param name="userState">Additional information about this serialization operation.</param>
        /// <param name="source">The binary stream to apply to the instance (cannot be null).</param>
        /// <param name="value">The existing instance to be modified (can be null).</param>
        /// <returns>The updated instance; this may be different to the instance argument if
        /// either the original instance was null, or the stream defines a known sub-type of the
        /// original instance.</returns>
        public T Deserialize<[DynamicallyAccessedMembers(DynamicAccess.ContractType)] T>(ReadOnlySequence<byte> source, T? value = default, object? userState = null)
        {
            using var state = ProtoReader.State.Create(source, this, userState);
            return state.DeserializeRootImpl<T>(value);
        }

        /// <summary>
        /// Applies a protocol-buffer stream to an existing instance (which may be null).
        /// </summary>
        /// <param name="type">The type (including inheritance) to consider.</param>
        /// <param name="userState">Additional information about this serialization operation.</param>
        /// <param name="source">The binary stream to apply to the instance (cannot be null).</param>
        /// <param name="value">The existing instance to be modified (can be null).</param>
        /// <param name="length">The number of bytes to consider (no limit if omitted).</param>
        /// <returns>The updated instance; this may be different to the instance argument if
        /// either the original instance was null, or the stream defines a known sub-type of the
        /// original instance.</returns>
        public object? Deserialize([DynamicallyAccessedMembers(DynamicAccess.ContractType)] Type? type, Stream source, object? value = default, object? userState = null, long length = ProtoReader.TO_EOF)
        {
            using var state = ProtoReader.State.Create(source, this, userState, length);
            return state.DeserializeRootFallback(value, type);
        }

        /// <summary>
        /// Applies a protocol-buffer stream to an existing instance (which may be null).
        /// </summary>
        /// <param name="type">The type (including inheritance) to consider.</param>
        /// <param name="userState">Additional information about this serialization operation.</param>
        /// <param name="source">The binary stream to apply to the instance (cannot be null).</param>
        /// <param name="value">The existing instance to be modified (can be null).</param>
        /// <returns>The updated instance; this may be different to the instance argument if
        /// either the original instance was null, or the stream defines a known sub-type of the
        /// original instance.</returns>
        public object? Deserialize([DynamicallyAccessedMembers(DynamicAccess.ContractType)] Type? type, ReadOnlyMemory<byte> source, object? value = default, object? userState = null)
        {
            using var state = ProtoReader.State.Create(source, this, userState);
            return state.DeserializeRootFallback(value, type);
        }

        /// <summary>
        /// Applies a protocol-buffer stream to an existing instance (which may be null).
        /// </summary>
        /// <param name="type">The type (including inheritance) to consider.</param>
        /// <param name="userState">Additional information about this serialization operation.</param>
        /// <param name="source">The binary stream to apply to the instance (cannot be null).</param>
        /// <param name="value">The existing instance to be modified (can be null).</param>
        /// <returns>The updated instance; this may be different to the instance argument if
        /// either the original instance was null, or the stream defines a known sub-type of the
        /// original instance.</returns>
        public unsafe object? Deserialize([DynamicallyAccessedMembers(DynamicAccess.ContractType)] Type? type, ReadOnlySpan<byte> source, object? value = default, object? userState = null)
        {
            // as an implementation detail, we sometimes need to be able to use iterator blocks etc - which
            // means we need to be able to persist the span as a memory; the only way to do this
            // *safely and reliably* is to pint the span for the duration of the deserialize, and throw the
            // pointer into a custom MemoryManager<byte> (pool the manager to reduce allocations)
            fixed (byte* ptr = source)
            {
                FixedMemoryManager? wrapper = null;
                ProtoReader.State state = default;
                try
                {
                    wrapper = Pool<FixedMemoryManager>.TryGet() ?? new FixedMemoryManager();
                    state = ProtoReader.State.Create(wrapper.Init(ptr, source.Length), this, userState);
                    return state.DeserializeRootFallback(value, type);
                }
                finally
                {
                    state.Dispose();
                    Pool<FixedMemoryManager>.Put(wrapper);
                }
            }
        }

        /// <summary>
        /// Applies a protocol-buffer stream to an existing instance (which may be null).
        /// </summary>
        /// <param name="type">The type (including inheritance) to consider.</param>
        /// <param name="userState">Additional information about this serialization operation.</param>
        /// <param name="source">The binary stream to apply to the instance (cannot be null).</param>
        /// <param name="value">The existing instance to be modified (can be null).</param>
        /// <returns>The updated instance; this may be different to the instance argument if
        /// either the original instance was null, or the stream defines a known sub-type of the
        /// original instance.</returns>
        public object? Deserialize([DynamicallyAccessedMembers(DynamicAccess.ContractType)] Type? type, ReadOnlySequence<byte> source, object? value = default, object? userState = null)
        {
            using var state = ProtoReader.State.Create(source, this, userState);
            return state.DeserializeRootFallback(value, type);
        }

        /// <remarks>
        /// The <c>[NotNull]</c> is a post-condition on the <c>ref</c>: on return <paramref name="type"/>
        /// is always set, either because the caller supplied it or because it was taken from
        /// <paramref name="value"/>. Saying so here is what stops every caller repeating the check.
        /// </remarks>
        internal static bool PrepareDeserialize(object? value, [NotNull] ref Type? type)
        {
            if (type is null || type == typeof(object))
            {
                // nameof(type) is deliberate: the caller supplied neither a type nor a value to
                // take one from, and `type` is the parameter they are being told about
                ThrowHelper.ThrowIfNull(value, nameof(type));
                type = value.GetType();
            }

            bool autoCreate = true;
            Type? underlyingType = Nullable.GetUnderlyingType(type);
            if (underlyingType is null)
            {
                type = DynamicStub.GetEffectiveType(type);
            }
            else
            {
                type = underlyingType;
                autoCreate = false;
            }
            return autoCreate;
        }

        /// <summary>
        /// Applies a protocol-buffer stream to an existing instance (which may be null).
        /// </summary>
        /// <param name="type">The type (including inheritance) to consider.</param>
        /// <param name="value">The existing instance to be modified (can be null).</param>
        /// <param name="source">The binary stream to apply to the instance (cannot be null).</param>
        /// <param name="length">The number of bytes to consume.</param>
        /// <returns>The updated instance; this may be different to the instance argument if
        /// either the original instance was null, or the stream defines a known sub-type of the
        /// original instance.</returns>
        [Browsable(false), EditorBrowsable(EditorBrowsableState.Never)]
        public object? Deserialize(Stream source, object? value, [DynamicallyAccessedMembers(DynamicAccess.ContractType)] Type? type, int length)
            => Deserialize(source, value, type, length, null);

        /// <summary>
        /// Applies a protocol-buffer stream to an existing instance (which may be null).
        /// </summary>
        /// <param name="type">The type (including inheritance) to consider.</param>
        /// <param name="value">The existing instance to be modified (can be null).</param>
        /// <param name="source">The binary stream to apply to the instance (cannot be null).</param>
        /// <param name="length">The number of bytes to consume.</param>
        /// <returns>The updated instance; this may be different to the instance argument if
        /// either the original instance was null, or the stream defines a known sub-type of the
        /// original instance.</returns>
        [Browsable(false), EditorBrowsable(EditorBrowsableState.Never)]
        public object? Deserialize(Stream source, object? value, [DynamicallyAccessedMembers(DynamicAccess.ContractType)] Type? type, long length)
            => Deserialize(source, value, type, length, null);

        /// <summary>
        /// Applies a protocol-buffer stream to an existing instance (which may be null).
        /// </summary>
        /// <param name="type">The type (including inheritance) to consider.</param>
        /// <param name="value">The existing instance to be modified (can be null).</param>
        /// <param name="source">The binary stream to apply to the instance (cannot be null).</param>
        /// <param name="length">The number of bytes to consume (or -1 to read to the end of the stream).</param>
        /// <returns>The updated instance; this may be different to the instance argument if
        /// either the original instance was null, or the stream defines a known sub-type of the
        /// original instance.</returns>
        /// <param name="context">Additional information about this serialization operation.</param>
        [Browsable(false), EditorBrowsable(EditorBrowsableState.Never)]
        public object? Deserialize(Stream source, object? value, [DynamicallyAccessedMembers(DynamicAccess.ContractType)] Type? type, int length, SerializationContext? context)
            => Deserialize(source, value, type, length == int.MaxValue ? long.MaxValue : (long)length, context);

        /// <summary>
        /// Applies a protocol-buffer stream to an existing instance (which may be null).
        /// </summary>
        /// <param name="type">The type (including inheritance) to consider.</param>
        /// <param name="value">The existing instance to be modified (can be null).</param>
        /// <param name="source">The binary stream to apply to the instance (cannot be null).</param>
        /// <param name="length">The number of bytes to consume (or -1 to read to the end of the stream).</param>
        /// <returns>The updated instance; this may be different to the instance argument if
        /// either the original instance was null, or the stream defines a known sub-type of the
        /// original instance.</returns>
        /// <param name="context">Additional information about this serialization operation.</param>
        [Browsable(false), EditorBrowsable(EditorBrowsableState.Never)]
        public object? Deserialize(Stream source, object? value, [DynamicallyAccessedMembers(DynamicAccess.ContractType)] Type? type, long length, SerializationContext? context)
        {
            var state = ProtoReader.State.Create(source, this, context, length);
            try
            {
                bool autoCreate = PrepareDeserialize(value, ref type);
                if (!DynamicStub.TryDeserializeRoot(type, this, ref state, ref value, autoCreate))
                {
                    value = state.DeserializeRootFallback(value, type);
                }
                return value;
            }
            finally
            {
                state.Dispose();
            }
        }

        /// <summary>
        /// Applies a protocol-buffer stream to an existing instance (which may be null).
        /// </summary>
        /// <param name="type">The type (including inheritance) to consider.</param>
        /// <param name="value">The existing instance to be modified (can be null).</param>
        /// <param name="source">The binary payload  to apply to the instance.</param>
        /// <returns>The updated instance; this may be different to the instance argument if
        /// either the original instance was null, or the stream defines a known sub-type of the
        /// original instance.</returns>
        /// <param name="userState">Additional information about this serialization operation.</param>
        public object? Deserialize(ReadOnlyMemory<byte> source, [DynamicallyAccessedMembers(DynamicAccess.ContractType)] Type? type, object? value = default, object? userState = default)
        {
            var state = ProtoReader.State.Create(source, this, userState);
            try
            {
                bool autoCreate = PrepareDeserialize(value, ref type);
                if (!DynamicStub.TryDeserializeRoot(type, this, ref state, ref value, autoCreate))
                {
                    value = state.DeserializeRootFallback(value, type);
                }
                return value;
            }
            finally
            {
                state.Dispose();
            }
        }

        /// <summary>
        /// Applies a protocol-buffer stream to an existing instance (which may be null).
        /// </summary>
        /// <param name="type">The type (including inheritance) to consider.</param>
        /// <param name="value">The existing instance to be modified (can be null).</param>
        /// <param name="source">The binary payload  to apply to the instance.</param>
        /// <returns>The updated instance; this may be different to the instance argument if
        /// either the original instance was null, or the stream defines a known sub-type of the
        /// original instance.</returns>
        /// <param name="userState">Additional information about this serialization operation.</param>
        public object? Deserialize(ReadOnlySequence<byte> source, [DynamicallyAccessedMembers(DynamicAccess.ContractType)] Type? type, object? value = default, object? userState = default)
        {
            var state = ProtoReader.State.Create(source, this, userState);
            try
            {
                bool autoCreate = PrepareDeserialize(value, ref type);
                if (!DynamicStub.TryDeserializeRoot(type, this, ref state, ref value, autoCreate))
                {
                    value = state.DeserializeRootFallback(value, type);
                }
                return value;
            }
            finally
            {
                state.Dispose();
            }
        }

        /// <summary>
        /// Applies a protocol-buffer reader to an existing instance (which may be null).
        /// </summary>
        /// <param name="type">The type (including inheritance) to consider.</param>
        /// <param name="value">The existing instance to be modified (can be null).</param>
        /// <param name="source">The reader to apply to the instance (cannot be null).</param>
        /// <returns>The updated instance; this may be different to the instance argument if
        /// either the original instance was null, or the stream defines a known sub-type of the
        /// original instance.</returns>
        [Obsolete(ProtoReader.PreferStateAPI, false)]
        public object? Deserialize(ProtoReader source, object? value, [DynamicallyAccessedMembers(DynamicAccess.ContractType)] Type? type)
            => source.DefaultState().DeserializeRootFallbackWithModel(value, type, this);

        internal object? DeserializeRootAny(ref ProtoReader.State state, [DynamicallyAccessedMembers(DynamicAccess.ContractType)] Type type, object? value, bool autoCreate)
        {
            if (!DynamicStub.TryDeserializeRoot(type, this, ref state, ref value, autoCreate))
            {
                // this returns true to say we actively found something, but a value is assigned either way (or throws)
                TryDeserializeAuxiliaryType(ref state, DataFormat.Default, TypeModel.ListItemTag, type, ref value, true, false, autoCreate, false, null, isRoot: true);
            }
            return value;
        }

        private bool TryDeserializeList(ref ProtoReader.State state, DataFormat format, int tag, Type listType, Type itemType, ref object? value, bool isRoot)
        {
#if PLAT_DYNAMIC_ACCESS_ATTR
            // gap B48: this is the AUXILIARY list path - a bare list or array reached as a root or
            // as an aux item, with no contract behind it - and it cannot function without dynamic
            // code: the array surrogate below is Activator.CreateInstance over a MakeGenericType,
            // and CreateListInstance is more of the same. Under ILC that throws for any
            // instantiation nothing named statically, so the choice is not "works or throws" but
            // "throws clearly or throws obscurely".
            //
            // Throwing here is what Marc licensed for paths not expected under AOT, and unlike
            // DynamicStub.SlowGet there is no legitimate miss to preserve - reaching this method at
            // all means the aux path has already decided this IS a list. Gating also lets ILC
            // delete the body before trim analysis, which is what removes the demands rather than
            // relocating them.
            // thrown AT THE SITE rather than through a void helper: ILC substitutes the condition
            // with a constant, but it only deletes the rest of the method if it can see that control
            // does not continue - a void throw-helper it cannot, and the demands survive. Measured:
            // via a helper this removed nothing at all.
            if (!RuntimeFeature.IsDynamicCodeSupported)
            {
                ThrowAuxiliaryListNotSupported(listType);
                return default;
            }
#endif
            bool found = false;
            object? nextItem = null;
            // whenever the incoming value is not itself a list - which includes it being null -
            // items collect into a List<itemType> and become an array at the end; so exactly one of
            // the two receives every item, and it is known before the first one arrives
            IList? arraySurrogate = null;
            IList target;
            if (value is IList list)
            {
                target = list;
            }
            else
            {
                // CreateInstance answers null only for Nullable<T>, which a List<T> is not
                target = arraySurrogate = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(itemType), nonPublic: true)!;
            }

            while (TryDeserializeAuxiliaryType(ref state, format, tag, itemType, ref nextItem, true, true, true, true, value ?? listType, isRoot))
            {
                found = true;
                target.Add(nextItem);
                nextItem = null;
            }
            if (arraySurrogate is object)
            {
                Array newArray;
                if (value is not null)
                {
                    if (arraySurrogate.Count == 0)
                    {   // we'll stay with what we had, thanks
                    }
                    else
                    {
                        Array existing = (Array)value;
                        newArray = Array.CreateInstance(itemType, existing.Length + arraySurrogate.Count);
                        Array.Copy(existing, newArray, existing.Length);
                        arraySurrogate.CopyTo(newArray, existing.Length);
                        value = newArray;
                    }
                }
                else
                {
                    newArray = Array.CreateInstance(itemType, arraySurrogate.Count);
                    arraySurrogate.CopyTo(newArray, 0);
                    value = newArray;
                }
            }
            return found;
        }

        // THE RULE, measured rather than assumed (gap B48): a gated arm that wants ILC to delete
        // the rest of the method must TERMINATE IN IL - either `throw` at the site, or this shape,
        // a void helper followed by an explicit `return`. Both measure identically (8 warnings /
        // 3,839,488 bytes on AotSmoke win-x64).
        //
        // What does NOT work is the helper call on its own, even marked [DoesNotReturn]: that
        // attribute is C# flow analysis and does not change the emitted IL, so ILC sees the body
        // below the call as reachable and keeps every demand in it - 12 warnings / 3,887,104 bytes.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ThrowAuxiliaryConstructionNotSupported(Type type)
            => throw new NotSupportedException(
                $"Constructing '{type?.NormalizeName()}' through the auxiliary path requires dynamic code, which is not available in this runtime; add it to the model so it is known ahead of time.");

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ThrowAuxiliaryListNotSupported(Type listType)
            => throw new NotSupportedException(
                $"Deserializing '{listType?.NormalizeName()}' through the auxiliary list path requires dynamic code, which is not available in this runtime; declare it as a member of a contract the model knows, or serialize a contract that contains it.");

        private static object? CreateListInstance(Type listType, Type itemType)
        {
            Type concreteListType = listType;

            if (listType.IsArray)
            {
                return Array.CreateInstance(itemType, 0);
            }

            if (!listType.IsClass || listType.IsAbstract
                || Helpers.GetConstructor(listType, Type.EmptyTypes, true) is null)
            {
                string? fullName;
                bool handled = false;
                if (listType.IsInterface &&
                    (fullName = listType.FullName) is not null && fullName.Contains("Dictionary")) // have to try to be frugal here...
                {

                    if (listType.IsGenericType && listType.GetGenericTypeDefinition() == typeof(System.Collections.Generic.IDictionary<,>))
                    {
                        Type[] genericTypes = listType.GetGenericArguments();
                        concreteListType = typeof(System.Collections.Generic.Dictionary<,>).MakeGenericType(genericTypes);
                        handled = true;
                    }

                    if (!handled && listType == typeof(IDictionary))
                    {
                        concreteListType = typeof(Hashtable);
                        handled = true;
                    }
                }

                if (!handled)
                {
                    concreteListType = typeof(System.Collections.Generic.List<>).MakeGenericType(itemType);
                    handled = true;
                }

                if (!handled)
                {
                    concreteListType = typeof(ArrayList);
#pragma warning disable IDE0059 // unnecessary assignment; I can reason better with it here, in case we need to add more scenarios
                    handled = true;
#pragma warning restore IDE0059
                }
            }
            return Activator.CreateInstance(concreteListType, nonPublic: true);
        }

        /// <summary>
        /// Reads every occurrence of <paramref name="tag"/> from the current position into
        /// <paramref name="results"/>, accepting both the packed and the expanded encoding.
        /// </summary>
        /// <remarks>
        /// The one-value-per-call shape of <see cref="TryDeserializeAuxiliaryType"/> cannot straddle a
        /// packed run: it would return with the reader parked mid-run, and the next call would read the
        /// remaining element bytes as a field header. Packable scalars are therefore drained in one pass.
        /// </remarks>
        internal void ReadAuxValues(ref ProtoReader.State state, DataFormat format, int tag,
            [DynamicallyAccessedMembers(DynamicAccess.ContractType)] Type type, List<object?> results)
        {
            ThrowHelper.ThrowIfNull(type, nameof(type));
            WireType wiretype = GetWireType(this, format, type);
            if (!DynamicStub.CanSerialize(type, this, out var features))
                ThrowHelper.ThrowInvalidOperationException("Unable to deserialize aux type: " + type.NormalizeName());

            var scope = NormalizeAuxScope(features, false, type, false);
            int fieldNumber;
            while ((fieldNumber = state.ReadFieldHeader()) > 0)
            {
                if (fieldNumber != tag)
                {
                    state.SkipField();
                    continue;
                }

                // a length-delimited payload for a type whose own wire type is not length-delimited is
                // packed data - the same inference the repeated serializers make
                if (state.WireType == WireType.String && wiretype != WireType.String)
                {
                    var end = state.StartPackedScalar(wiretype, type);
                    while (state.ContinuePackedScalar(end, wiretype))
                    {
                        results.Add(Deserialize(scope, ref state, type, null));
                    }
                }
                else
                {
                    state.Hint(wiretype); // handle signed data etc
                    results.Add(Deserialize(scope, ref state, type, null));
                }
            }
        }

        internal void ReadAuxValues(ref ProtoReader.SolidState state, DataFormat format, int tag,
            [DynamicallyAccessedMembers(DynamicAccess.ContractType)] Type type, List<object?> results)
        {
            var liquid = state.Liquify();
            ReadAuxValues(ref liquid, format, tag, type, results);
            state = liquid.Solidify();
        }

        internal bool TryDeserializeAuxiliaryType(ref ProtoReader.SolidState state, DataFormat format, int tag, Type? type, ref object? value, bool skipOtherFields, bool asListItem, bool autoCreate, bool insideList, object? parentListOrType, bool isRoot)
        {
            var liquid = state.Liquify();
            var result = TryDeserializeAuxiliaryType(ref liquid, format, tag, type, ref value,
                skipOtherFields, asListItem, autoCreate, insideList, parentListOrType, isRoot);
            state = liquid.Solidify();
            return result;
        }
        /// <summary>
        /// <para>
        /// This is the more "complete" version of Deserialize, which handles single instances of mapped types.
        /// The value is read as a complete field, including field-header and (for sub-objects) a
        /// length-prefix..kmc  
        /// </para>
        /// <para>
        /// In addition to that, this provides support for:
        ///  - basic values; individual int / string / Guid / etc
        ///  - IList sets of any type handled by TryDeserializeAuxiliaryType
        /// </para>
        /// </summary>
        internal bool TryDeserializeAuxiliaryType(ref ProtoReader.State state, DataFormat format, int tag, Type? type, ref object? value, bool skipOtherFields, bool asListItem, bool autoCreate, bool insideList, object? parentListOrType, bool isRoot)
        {
            ThrowHelper.ThrowIfNull(type, nameof(type));
            WireType wiretype = GetWireType(this, format, type);

            bool found = false;
            if (wiretype == WireType.None)
            {
#pragma warning disable CS0618 // don't matter; we want to kill the entire aux flow
                if (!TypeHelper.ResolveUniqueEnumerableT(type, out Type? itemType))
#pragma warning restore CS0618
                    itemType = null;

                if (itemType is null && type.IsArray && type.GetArrayRank() == 1 && type != typeof(byte[]))
                {
                    itemType = type.GetElementType();
                }
                if (itemType is not null)
                {
                    if (insideList) TypeModel.ThrowNestedListsNotSupported((parentListOrType as Type) ?? (parentListOrType?.GetType()));
#if PLAT_DYNAMIC_ACCESS_ATTR
                    // gap B48: the aux LIST flow, which needs dynamic code from here down. Gating at
                    // this point rather than at the top of the branch is deliberate - by here we
                    // know it really is a list, so the message is accurate; higher up, a
                    // non-list-non-scalar would get "requires dynamic code" when the truth is
                    // "no contract for this type", which ThrowUnexpectedType already says well.
                    if (!RuntimeFeature.IsDynamicCodeSupported)
                    {
                        ThrowAuxiliaryListNotSupported(type);
                        return default;
                    }
#endif
                    found = TryDeserializeList(ref state, format, tag, type, itemType, ref value, isRoot);
                    if (!found && autoCreate)
                    {
                        value = CreateListInstance(type, itemType);
                    }
                    return found;
                }

                // otherwise, not a happy bunny...
                ThrowUnexpectedType(type, this);
            }

            if (!DynamicStub.CanSerialize(type, this, out var features))
                ThrowHelper.ThrowInvalidOperationException($"Unable to deserialize aux type: " + type.NormalizeName());

            // to treat correctly, should read all values
            while (true)
            {
                // for convenience (re complex exit conditions), additional exit test here:
                // if we've got the value, are only looking for one, and we aren't a list - then exit
                if (found && asListItem) break;

                // read the next item
                int fieldNumber = state.ReadFieldHeader();
                if (fieldNumber <= 0) break;
                if (fieldNumber != tag)
                {
                    if (skipOtherFields)
                    {
                        state.SkipField();
                        continue;
                    }
                    state.ThrowInvalidOperationException($"Expected field {tag}, but found {fieldNumber}");
                }
                found = true;
                state.Hint(wiretype); // handle signed data etc

                // this calls back into DynamicStub.TryDeserialize (with success assertion),
                // so will handle primitives etc
                var scope = NormalizeAuxScope(features, insideList, type, isRoot);
                value = Deserialize(scope, ref state, type, value);
            }
            if (!found && !asListItem && autoCreate)
            {
                if (type != typeof(string))
                {
#if PLAT_DYNAMIC_ACCESS_ATTR
                    // gap B48, "nightclub rules" (Marc): this constructs an arbitrary UNREGISTERED
                    // type by reflection, which is exactly what a name-on-the-list model excludes.
                    // ILC keeps no constructor for a type nothing named, so this cannot work there.
                    if (!RuntimeFeature.IsDynamicCodeSupported)
                    {
                        ThrowAuxiliaryConstructionNotSupported(type);
                        return found;
                    }
#endif
                    value = Activator.CreateInstance(type, nonPublic: true);
                }
            }
            return found;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static TypeModel SetDefaultModel(TypeModel? newValue)
        {
            switch (newValue)
            {
                case null:
                case NullModel _:
                    // set to the null instance, but only if the field is null
                    Interlocked.CompareExchange(ref s_defaultModel, NullModel.Singleton, null);
                    break;
                default:
                    // something more exotic? (presumably RuntimeTypeModel); yeah, OK
                    Interlocked.Exchange(ref s_defaultModel, newValue);
                    break;
            }
            // both arms leave the field set; only a concurrent ResetDefaultModel (test-only) can
            // clear it again before this read, and the null model is the right answer then too
            return Volatile.Read(ref s_defaultModel) ?? NullModel.Singleton;
        }
        private static TypeModel? s_defaultModel;

        internal static void ResetDefaultModel()
            => Volatile.Write(ref s_defaultModel, null);

        internal static TypeModel DefaultModel => s_defaultModel ?? SetDefaultModel(null);

        internal sealed class NullModel : TypeModel
        {
            private NullModel() { }
            private static readonly NullModel s_Singleton = new NullModel();

            public static TypeModel Singleton
            {
                [MethodImpl(MethodImplOptions.NoInlining)]
                get => s_Singleton;
            }
            protected override ISerializer<T>? GetSerializer<[DynamicallyAccessedMembers(DynamicAccess.ContractType)] T>() => null;
        }

        /// <summary>
        /// Creates a new runtime model, to which the caller
        /// can add support for a range of types. A model
        /// can be used "as is", or can be compiled for
        /// optimal performance.
        /// </summary>
        [Obsolete("Use RuntimeTypeModel.Create", true)]
        // the null-return below is unreachable: the helper above always throws. It is written as a
        // void helper + explicit return DELIBERATELY - see the note in TypeModel.cs on gap B48: that
        // shape terminates in IL, which is what lets ILC drop the rest of the method, and
        // [DoesNotReturn] does NOT (it is flow analysis only, and measured 12 warnings / 3.89MB
        // against 8 / 3.84MB). So the annotation is asserted here rather than changed.
        public static TypeModel Create()
        {
            ThrowHelper.ThrowNotSupportedException();
            #pragma warning disable CS8603 // possible null reference return
            return default;
            #pragma warning restore CS8603
        }

        /// <summary>
        /// Create a model that serializes all types from an
        /// assembly specified by type
        /// </summary>
        [Obsolete("Use RuntimeTypeModel.CreateForAssembly", true)]
        public static TypeModel CreateForAssembly<T>()
        {
            ThrowHelper.ThrowNotSupportedException();
            #pragma warning disable CS8603 // possible null reference return
            return default;
            #pragma warning restore CS8603
        }

        /// <summary>
        /// Create a model that serializes all types from an
        /// assembly specified by type
        /// </summary>
        [Obsolete("Use RuntimeTypeModel.CreateForAssembly", true)]
        public static TypeModel CreateForAssembly(Type type)
        {
            ThrowHelper.ThrowNotSupportedException();
            #pragma warning disable CS8603 // possible null reference return
            return default;
            #pragma warning restore CS8603
        }

        /// <summary>
        /// Create a model that serializes all types from an assembly
        /// </summary>
        [Obsolete("Use RuntimeTypeModel.CreateForAssembly", true)]
        public static TypeModel CreateForAssembly(Assembly assembly)
        {
            ThrowHelper.ThrowNotSupportedException();
            #pragma warning disable CS8603 // possible null reference return
            return default;
            #pragma warning restore CS8603
        }

        /// <summary>
        /// Indicates whether the supplied type is explicitly modelled by the model
        /// </summary>
        public bool IsDefined([NotNullWhen(true)] Type? type) => IsDefined(type, default);

        /// <summary>
        /// Indicates whether the supplied type is explicitly modelled by the model
        /// </summary>
        internal bool IsDefined([NotNullWhen(true)] Type? type, CompatibilityLevel ambient) => type is not null && DynamicStub.IsKnownType(type, this, ambient);

        /// <summary>
        /// Get a typed serializer for <typeparamref name="T"/>, or null if this model has none
        /// </summary>
        protected virtual ISerializer<T>? GetSerializer<[DynamicallyAccessedMembers(DynamicAccess.ContractType)] T>()
            => this as ISerializer<T>;

        internal virtual ISerializer<T>? GetSerializerCore<[DynamicallyAccessedMembers(DynamicAccess.ContractType)] T>(CompatibilityLevel ambient)
            => GetSerializer<T>();

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static ISerializer<T> NoSerializer<T>(TypeModel? model)
        {
            string? suffix = null;
            if (model is NullModel)
            {
                suffix = "; you may need to ensure that RuntimeTypeModel.Initialize has been invoked";
            }
            ThrowHelper.ThrowInvalidOperationException($"No serializer for type {typeof(T).NormalizeName()} is available for model {model?.ToString() ?? "(none)"}{suffix}");
            #pragma warning disable CS8603 // possible null reference return
            return default;
            #pragma warning restore CS8603
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static ISubTypeSerializer<T> NoSubTypeSerializer<T>(TypeModel? model) where T : class
        {
            ThrowHelper.ThrowInvalidOperationException($"No sub-type serializer for type {typeof(T).NormalizeName()} is available for model {model?.ToString() ?? "(none)"}");
            #pragma warning disable CS8603 // possible null reference return
            return default;
            #pragma warning restore CS8603
        }

        /// <remarks>
        /// gap B48: this used to demand <see cref="DynamicAccess.ContractType"/>, and it never
        /// needed it - the wide demand came from the <c>TryGetSerializer&lt;T&gt;</c> fallback
        /// below, which is now routed through the gated <c>TryResolveSerializer&lt;T&gt;</c>. What
        /// genuinely remains is <see cref="DynamicAccess.Activated"/>, because
        /// <see cref="ActivatorCreate{T}"/> really does construct - and that one is load-bearing
        /// under AOT rather than removable (see item 4b in notes/aot/findings.md).
        /// </remarks>
        internal static T CreateInstance<[DynamicallyAccessedMembers(DynamicAccess.Activated)] T>(ISerializationContext context, ISerializer<T>? serializer = null)
        {
            if (TypeHelper<T>.IsReferenceType)
            {
                serializer ??= TypeModel.TryResolveSerializer<T>(context.Model);
                T? obj = default;
                if (serializer is IFactory<T> factory) obj = factory.Create(context);

                // note we already know this is a ref-type
                obj ??= ActivatorCreate<T>();
                return obj;
            }
            else
            {
                // a value type, so default is a value and not null - which the compiler cannot see
                // through an unconstrained T
                #pragma warning disable CS8603 // possible null reference return
                return default;
                #pragma warning restore CS8603
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static T ActivatorCreate<[DynamicallyAccessedMembers(DynamicAccess.Activated)] T>()
        {
            try
            {
                return (T)Activator.CreateInstance(typeof(T), nonPublic: true)!;
            }
            catch (MissingMethodException mme)
            {
                TypeModel.ThrowCannotCreateInstance(typeof(T), mme);
                #pragma warning disable CS8603 // possible null reference return
                return default;
                #pragma warning restore CS8603
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static ISerializer<T> GetSerializer<[DynamicallyAccessedMembers(DynamicAccess.ContractType)] T>(TypeModel? model, CompatibilityLevel ambient = default)
           => SerializerCache<PrimaryTypeProvider, T>.InstanceField
            ?? model?.GetSerializerCore<T>(ambient)
            ?? NoSerializer<T>(model);

        /// <summary>
        /// Resolve a serializer for <typeparamref name="T"/> from a generic path that is only
        /// *sometimes* a fallback - i.e. one whose caller usually supplies the serializer outright.
        /// </summary>
        /// <remarks>
        /// <para>The point of this is trimming, not behaviour: the two arms are the same resolution.
        /// A generic utility that ends <c>serializer ??= GetSerializer&lt;T&gt;(model)</c> must
        /// declare <see cref="DynamicAccess.ContractType"/> on its own <c>T</c>, and every
        /// instantiation then inherits that demand - including generated models, which pass a
        /// serializer and never reach the fallback at all.</para>
        /// <para>Under native AOT ILC substitutes <c>IsDynamicCodeSupported</c> with a constant and
        /// removes the dynamic arm <em>before</em> trim analysis runs, so the demand disappears
        /// rather than moving to the caller - which is what distinguishes this from plain annotation
        /// removal, and from the <c>Requires*</c> attempt before it. Callers may therefore leave
        /// their own <c>T</c> unannotated.</para>
        /// </remarks>
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static ISerializer<T> ResolveSerializer<T>(TypeModel? model, CompatibilityLevel ambient = default)
        {
#if PLAT_DYNAMIC_ACCESS_ATTR
            if (!RuntimeFeature.IsDynamicCodeSupported) return GetSerializerWithoutReflection<T>(model, ambient);
#endif
            return GetSerializerAllowingReflection<T>(model, ambient);
        }

        // the "annotation demanded" arm; a separate method purely so that the suppression on the
        // other arm cannot accidentally cover this one
        [MethodImpl(MethodImplOptions.NoInlining)]
        [UnconditionalSuppressMessage("Trimming", "IL2091",
            Justification = "The annotation is genuinely required here, and this arm only survives trim analysis when dynamic code does too - see ResolveSerializer.")]
        private static ISerializer<T> GetSerializerAllowingReflection<T>(TypeModel? model, CompatibilityLevel ambient)
            => GetSerializer<T>(model, ambient);

        /// <summary>
        /// The resolution that remains available once dynamic code does not: the inbuilt serializers,
        /// then whatever the model hands out directly.
        /// </summary>
        /// <remarks>
        /// This is the same call chain as <see cref="GetSerializer{T}(TypeModel, CompatibilityLevel)"/>
        /// - deliberately, since a generated model resolves a repeated enum through it (we pass no
        /// serializer and rely on <c>ISerializerProxy&lt;TEnum&gt;</c>, so an arm that threw would
        /// break exactly the shapes AotSmoke covers). What differs is the annotation: the only
        /// override on this route that reflects over <typeparamref name="T"/> is
        /// <c>RuntimeTypeModel</c>'s, and it cannot build a serializer at all without dynamic code.
        /// Where both arms *are* live - ordinary trimming - the other one preserves
        /// <typeparamref name="T"/> anyway, so the suppression closes no hole that was open.
        /// </remarks>
        [MethodImpl(MethodImplOptions.NoInlining)]
        [UnconditionalSuppressMessage("Trimming", "IL2091",
            Justification = "Reached only where RuntimeTypeModel - the one override that reflects over T - cannot function; see the remarks.")]
        private static ISerializer<T> GetSerializerWithoutReflection<T>(TypeModel? model, CompatibilityLevel ambient)
            => SerializerCache<PrimaryTypeProvider, T>.InstanceField
            ?? model?.GetSerializerCore<T>(ambient)
            ?? NoSerializer<T>(model);

        /// <summary>
        /// Gets the inbuilt serializer relevant to a specific <see cref="CompatibilityLevel"/> (and <see cref="DataFormat"/>).
        /// Returns null if there is no defined inbuilt serializer.
        /// </summary>
#if DEBUG   // I always want these explicitly specified in the library code; so: enforce that
        public static ISerializer<T>? GetInbuiltSerializer<T>(CompatibilityLevel compatibilityLevel, DataFormat dataFormat)
#else
        public static ISerializer<T>? GetInbuiltSerializer<T>(CompatibilityLevel compatibilityLevel = default, DataFormat dataFormat = DataFormat.Default)
#endif
        {
            ISerializer<T>? serializer;
            if (compatibilityLevel >= CompatibilityLevel.Level300)
            {
                if (dataFormat == DataFormat.FixedSize)
                {
                    serializer = SerializerCache<Level300FixedSerializer, T>.InstanceField;
                    if (serializer is object) return serializer;
                }
                serializer = SerializerCache<Level300DefaultSerializer, T>.InstanceField;
                if (serializer is object) return serializer;
            }
#pragma warning disable CS0618
            else if (compatibilityLevel >= CompatibilityLevel.Level240 || dataFormat == DataFormat.WellKnown)
#pragma warning restore CS0618
            {
                serializer = SerializerCache<Level240DefaultSerializer, T>.InstanceField;
                if (serializer is object) return serializer;
            }

            return SerializerCache<PrimaryTypeProvider, T>.InstanceField;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static IRepeatedSerializer<T>? GetRepeatedSerializer<T>(TypeModel? model)
        {
            if (model?.GetSerializer<T>() is IRepeatedSerializer<T> serializer) return serializer;
            NoSerializer<T>(model);
            return default;
        }


        [MethodImpl(MethodImplOptions.NoInlining)]
        /// <summary>
        /// Creates a new instance.
        /// </summary>
        /// <remarks>
        /// The <see cref="RegisterRootTypes"/> call is the choke point for the non-generic entry
        /// points: any model that exists has registered its roots, which is the semantic wanted and
        /// is not obtainable from a static initializer (a <c>beforefieldinit</c> type's initializer
        /// is only guaranteed before a <b>static field access</b>, and nothing on the non-generic
        /// path makes one).
        /// </remarks>
        protected TypeModel()
        {
            // a virtual call from a constructor, deliberately and safely: the override exists only
            // to call static registration helpers and must not touch instance state. That is
            // documented on RegisterRootTypes, and the generated override honours it.
            RegisterRootTypes();
        }

        /// <summary>
        /// Registers the root types this model can serialize, so that the non-generic,
        /// <see cref="Type"/>-based entry points can reach them without reflection.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>Called from the <see cref="TypeModel"/> constructor</b>, so an override must not touch
        /// instance state - it runs before the derived type's own field initializers. It exists to
        /// call <see cref="RegisterRootType{T}"/>, which is static, and nothing else.
        /// </para>
        /// <para>
        /// The default does nothing: a reflection-based model resolves types dynamically anyway, so
        /// it has nothing to declare.
        /// </para>
        /// </remarks>
        protected virtual void RegisterRootTypes() { }

        /// <summary>
        /// Declares that this model can serialize <typeparamref name="T"/> as a root, so the
        /// non-generic entry points can reach it without <c>MakeGenericType</c>.
        /// </summary>
        /// <remarks>
        /// Only useful under AOT, where the reflective route silently degrades - see the remarks on
        /// the internal registration this forwards to. Harmless and idempotent elsewhere.
        /// </remarks>
        protected static void RegisterRootType<T>()
            => DynamicStub.Register<T>();

        internal static ISerializer<T>? TryGetSerializer<[DynamicallyAccessedMembers(DynamicAccess.ContractType)] T>(TypeModel? model)
          => SerializerCache<PrimaryTypeProvider, T>.InstanceField
            ?? model?.GetSerializer<T>();

        /// <summary>
        /// <see cref="TryGetSerializer{T}(TypeModel)"/> without inflicting its annotation on the
        /// caller - the same split, and for the same reason, as
        /// <see cref="ResolveSerializer{T}(TypeModel, CompatibilityLevel)"/>.
        /// </summary>
        /// <remarks>
        /// <c>DynamicStub.ConcreteStub&lt;T&gt;</c> is the caller that matters (gap B48): it holds
        /// no annotation of its own, so every one of its members inherited an <c>IL2091</c> the
        /// moment the stub became statically reachable through <c>RegisterRootType&lt;T&gt;</c> -
        /// five warnings, and a demand that would have kept every registered contract fully
        /// reflectable had it been satisfied by annotation instead.
        /// </remarks>
        internal static ISerializer<T>? TryResolveSerializer<T>(TypeModel? model)
        {
#if PLAT_DYNAMIC_ACCESS_ATTR
            if (!RuntimeFeature.IsDynamicCodeSupported) return TryGetSerializerWithoutReflection<T>(model);
#endif
            return TryGetSerializerAllowingReflection<T>(model);
        }

        // as with ResolveSerializer, the two arms are separate methods purely so that the
        // suppression on one cannot accidentally cover the other
        [MethodImpl(MethodImplOptions.NoInlining)]
        [UnconditionalSuppressMessage("Trimming", "IL2091",
            Justification = "The annotation is genuinely required here, and this arm only survives trim analysis when dynamic code does too - see TryResolveSerializer.")]
        private static ISerializer<T>? TryGetSerializerAllowingReflection<T>(TypeModel? model)
            => TryGetSerializer<T>(model);

        [MethodImpl(MethodImplOptions.NoInlining)]
        [UnconditionalSuppressMessage("Trimming", "IL2091",
            Justification = "Reached only where RuntimeTypeModel - the one override that reflects over T - cannot function; see GetSerializerWithoutReflection.")]
        private static ISerializer<T>? TryGetSerializerWithoutReflection<T>(TypeModel? model)
            => SerializerCache<PrimaryTypeProvider, T>.InstanceField
            ?? model?.GetSerializer<T>();

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static ISubTypeSerializer<T> GetSubTypeSerializer<[DynamicallyAccessedMembers(DynamicAccess.ContractType)] T>(TypeModel? model) where T : class
           => model?.GetSerializer<T>() as ISubTypeSerializer<T>
            ?? NoSubTypeSerializer<T>(model);

        /// <summary>
        /// Applies a protocol-buffer stream to an existing instance (which may be null).
        /// </summary>
        /// <param name="type">Represents the type (including inheritance) to consider.</param>
        /// <param name="value">The existing instance to be modified (can be null).</param>
        /// <param name="state">Reader state</param>
        /// <param name="scope">The style of serialization to adopt</param>
        /// <returns>The updated instance; this may be different to the instance argument if
        /// either the original instance was null, or the stream defines a known sub-type of the
        /// original instance.</returns>
        internal object? Deserialize(ObjectScope scope, ref ProtoReader.State state, Type type, object? value)
        {
            if (!DynamicStub.TryDeserialize(scope, type, this, ref state, ref value))
            {
                ThrowHelper.ThrowNotSupportedException($"{nameof(Deserialize)} is not supported for {type.NormalizeName()} by {this}");
            }
            return value;
        }

        /// <summary>
        /// Indicates the type of callback to be used
        /// </summary>
        protected internal enum CallbackType
        {
            /// <summary>
            /// Invoked before an object is serialized
            /// </summary>
            BeforeSerialize,
            /// <summary>
            /// Invoked after an object is serialized
            /// </summary>
            AfterSerialize,
            /// <summary>
            /// Invoked before an object is deserialized (or when a new instance is created)
            /// </summary>            
            BeforeDeserialize,
            /// <summary>
            /// Invoked after an object is deserialized
            /// </summary>
            AfterDeserialize
        }

        /// <summary>
        /// Create a deep clone of the supplied instance; any sub-items are also cloned.
        /// </summary>
        public T DeepClone<[DynamicallyAccessedMembers(DynamicAccess.ContractType)] T>(T value, object? userState = null)
        {
#if PLAT_ISREF
            if (!System.Runtime.CompilerServices.RuntimeHelpers.IsReferenceOrContainsReferences<T>())
                return value; // whether it is trivial or complex, we already have a full clone of a value-type
#endif
            if (TypeHelper<T>.CanBeNull && TypeHelper<T>.ValueChecker.IsNull(value)) return value;

            var serializer = TryGetSerializer<T>(this);
            if (serializer is null)
            {
                // value is not null by here, and the fallback reads back with autoCreate, so a
                // non-null value always comes back as a non-null clone
                #pragma warning disable CS8600, CS8603 // possible null conversion and return
                return (T)DeepCloneFallback(typeof(T), value);
                #pragma warning restore CS8600, CS8603
            }
            else if ((serializer.Features & SerializerFeatures.CategoryScalar) != 0)
            {
                // scalars should be immutable; if not: that's on you!
                return value;
            }
            else
            {
                using var ms = new MemoryStream();
                Serialize<T>(ms, value, userState);
                ms.Position = 0;
                return Deserialize<T>(ms, default, userState);
            }
        }

        /// <summary>
        /// Create a deep clone of the supplied instance; any sub-items are also cloned.
        /// </summary>
        public object? DeepClone(object? value)
        {
            if (value is null) return null;
            Type type = value.GetType();
            return DynamicStub.TryDeepClone(type, this, ref value)
                ? value : DeepCloneFallback(type, value);
        }

        private object? DeepCloneFallback(Type type, object? value)
        {
            // must be some kind of aux scenario, then
            using MemoryStream ms = new MemoryStream();
            var writeState = ProtoWriter.State.Create(ms, this, null);
            PrepareDeserialize(value, ref type);
            try
            {
                if (!TrySerializeAuxiliaryType(ref writeState, type, DataFormat.Default, TypeModel.ListItemTag, value, false, null, isRoot: true))
                    ThrowUnexpectedType(type, this);
                writeState.Close();
            }
            catch
            {
                writeState.Abandon();
                throw;
            }
            finally
            {
                writeState.Dispose();
            }
            ms.Position = 0;
            var readState = ProtoReader.State.Create(ms, this, null, ProtoReader.TO_EOF);
            try
            {
                value = null; // start from scratch!
                TryDeserializeAuxiliaryType(ref readState, DataFormat.Default, TypeModel.ListItemTag, type, ref value, true, false, true, false, null, isRoot: true);
            }
            finally
            {
                readState.Dispose();
            }

            return value;
        }

        /// <summary>
        /// Indicates that while an inheritance tree exists, the exact type encountered was not
        /// specified in that hierarchy and cannot be processed.
        /// </summary>
        protected internal static void ThrowUnexpectedSubtype(Type expected, Type actual)
        {
            if (!DynamicStub.IsTypeEquivalent(expected, actual))
            {
                ThrowHelper.ThrowInvalidOperationException("Unexpected sub-type: " + actual.FullName);
            }
        }

        /// <summary>
        /// Indicates that while an inheritance tree exists, the exact type encountered was not
        /// specified in that hierarchy and cannot be processed.
        /// </summary>
        // T is deliberately *not* annotated: nothing here inspects its members. IsSubType<T> is
        // `typeof(T) != value.GetType()`, and the pair then goes to the Type-based overload, whose
        // parameters carry no demand of their own. A ContractType demand here was expensive rather
        // than idle - the mask includes PublicNestedTypes, and a .proto DTO nests its enums inside
        // the message, so it kept those enums' members reflectable, inherited statics included; that
        // is where the IL3050s naming Enum.GetValues came from. This call is emitted for every
        // non-sealed reference-type contract, so the demand applied to the whole model.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void ThrowUnexpectedSubtype<T>(T value) where T : class
        {
            if (IsSubType<T>(value)) ThrowUnexpectedSubtype(typeof(T), value.GetType());
        }

        /// <summary>
        /// Indicates that while an inheritance tree exists, the exact type encountered was not
        /// specified in that hierarchy and cannot be processed.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void ThrowUnexpectedSubtype<T, TConstruct>(T value)
            where T : class
            where TConstruct : class, T
        {
            if (IsSubType<T>(value) && value.GetType() != typeof(TConstruct))
                ThrowUnexpectedSubtype(typeof(T), value.GetType());
        }

        /// <summary>
        /// Returns whether the object provided is a subtype of the expected type
        /// </summary>
        public static bool IsSubType<T>(T value) where T : class
            => value is object && typeof(T) != value.GetType();

        /// <summary>
        /// Indicates that the given type was not expected, and cannot be processed.
        /// </summary>
        protected internal static void ThrowUnexpectedType(Type? type, TypeModel? model)
        {
            string? fullName = type is null ? "(unknown)" : type.FullName;

            if (type is not null)
            {
                Type? baseType = type.BaseType;
                if (baseType is not null && baseType
                    .IsGenericType && baseType.GetGenericTypeDefinition().Name == "GeneratedMessage`2")
                {
                    ThrowHelper.ThrowInvalidOperationException(
                        "Are you mixing protobuf-net and protobuf-csharp-port? See https://stackoverflow.com/q/11564914/23354; type: " + fullName);
                }
            }

            try
            {
                ThrowHelper.ThrowInvalidOperationException("Type is not expected, and no contract can be inferred: " + fullName);
            }
            catch (Exception ex) when (model is not null)
            {
                ex.Data["TypeModel"] = model.ToString();
                throw;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void ThrowNestedListsNotSupported(Type? type)
            => ThrowHelper.ThrowNestedDataNotSupported(type);

        /// <summary>
        /// Indicates that the given type cannot be constructed; it may still be possible to 
        /// deserialize into existing instances.
        /// </summary>
        public static void ThrowCannotCreateInstance(Type type, Exception? inner = null)
        {
            ThrowHelper.ThrowProtoException("No parameterless constructor found for " + (type?.FullName ?? "(null)"), inner);
        }

        internal static string SerializeType(TypeModel? model, System.Type type)
        {
            if (model is not null)
            {
                TypeFormatEventHandler? handler = model.DynamicTypeFormatting;
                if (handler is not null)
                {
                    TypeFormatEventArgs args = new TypeFormatEventArgs(type);
                    handler(model, args);
                    if (args.FormattedName is { Length: > 0 } name) return name;
                }
            }
            // null only for a type that is not a real closed type - a generic parameter, or something
            // constructed over one - which could never be resolved by name on the way back in
            return type.AssemblyQualifiedName ?? ThrowTypeHasNoName(type);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string ThrowTypeHasNoName(Type type)
            => throw new InvalidOperationException($"The type '{type}' has no assembly-qualified name, so cannot be serialized; it may be an open generic parameter.");

        internal static Type? DeserializeType(TypeModel? model, string value)
        {
            if (model is not null)
            {
                TypeFormatEventHandler? handler = model.DynamicTypeFormatting;
                if (handler is not null)
                {
                    TypeFormatEventArgs args = new TypeFormatEventArgs(value);
                    handler(model, args);
                    if (args.Type is not null) return args.Type;
                }
            }
#if PLAT_DYNAMIC_ACCESS_ATTR
            // gap B48: resolving a type BY NAME is the one demand nothing can annotate - the
            // trimmer sees a string. Note what is NOT gated: the DynamicTypeFormatting handler
            // above, which is consumer-supplied and needs no reflection, so a consumer who wires
            // one up keeps working. This gates only the reflective fallback, which under AOT can
            // only find a type ILC happened to keep for some other reason - i.e. it is unreliable
            // rather than merely unsupported, which is the worse failure of the two.
            if (!RuntimeFeature.IsDynamicCodeSupported)
            {
                ThrowTypeByNameNotSupported(value);
                #pragma warning disable CS8603 // possible null reference return
                return default;
                #pragma warning restore CS8603
            }
#endif
            return Type.GetType(value);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ThrowTypeByNameNotSupported(string value)
            => throw new NotSupportedException(
                $"Resolving the type '{value}' by name requires dynamic code, which is not available in this runtime; "
                + $"supply a {nameof(DynamicTypeFormatting)} handler on the model to map names to types explicitly.");

        /// <summary>
        /// Returns true if the type supplied is either a recognised contract type,
        /// or a *list* of a recognised contract type. 
        /// </summary>
        /// <remarks>Note that primitives always return false, even though the engine
        /// will, if forced, try to serialize such</remarks>
        /// <returns>True if this type is recognised as a serializable entity, else false</returns>
        public bool CanSerializeContractType(Type type) => CanSerialize(type, false, true, true, out _);

        /// <summary>
        /// Returns true if the type supplied is a basic type with inbuilt handling,
        /// a recognised contract type, or a *list* of a basic / contract type. 
        /// </summary>
        public bool CanSerialize(Type type) => CanSerialize(type, true, true, true, out _);

        /// <summary>
        /// Returns true if the type supplied is a basic type with inbuilt handling,
        /// or a *list* of a basic type with inbuilt handling
        /// </summary>
        public bool CanSerializeBasicType(Type type) => CanSerialize(type, true, false, true, out _);


        internal bool CanSerialize(Type type, bool allowBasic, bool allowContract, bool allowLists, out SerializerFeatures category)
        {
            ThrowHelper.ThrowIfNull(type, nameof(type));

            static bool CheckIfNullableT(ref Type type)
            {
                Type? tmp = Nullable.GetUnderlyingType(type);
                if (tmp is not null)
                {
                    type = tmp;
                    return true;
                }
                return false;
            }

            do
            {
                if (DynamicStub.CanSerialize(type, this, out var features))
                {
                    category = features.GetCategory();
                    switch (category)
                    {
                        case SerializerFeatures.CategoryRepeated:
                            return allowLists && DoCheckLists(type, this, allowBasic, allowContract);
                        case SerializerFeatures.CategoryMessage:
                            return allowContract;
                        case SerializerFeatures.CategoryScalar:
                        case SerializerFeatures.CategoryMessageWrappedAtRoot:
                            return allowBasic;
                    }
                }
            } while (CheckIfNullableT(ref type));

            static bool DoCheckLists(Type type, TypeModel model, bool allowBasic, bool allowContract)
            {
                // is it a list?
#pragma warning disable CS0618 // this is a legit usage
                return TypeHelper.ResolveUniqueEnumerableT(type, out var itemType)
                    && model.CanSerialize(itemType, allowBasic, allowContract, false, out _);
#pragma warning restore CS0618
            }
            category = default;
            return false;
        }

        /// <summary>
        /// Suggest a .proto definition for the given type
        /// </summary>
        /// <param name="type">The type to generate a .proto definition for, or <c>null</c> to generate a .proto that represents the entire model</param>
        /// <returns>The .proto definition as a string</returns>
        public string GetSchema([DynamicallyAccessedMembers(DynamicAccess.ContractType)] Type type) => GetSchema(type, ProtoSyntax.Default);

        /// <summary>
        /// Suggest a .proto definition for the given type
        /// </summary>
        /// <param name="type">The type to generate a .proto definition for, or <c>null</c> to generate a .proto that represents the entire model</param>
        /// <returns>The .proto definition as a string</returns>
        /// <param name="syntax">The .proto syntax to use for the operation</param>
        public string GetSchema([DynamicallyAccessedMembers(DynamicAccess.ContractType)] Type type, ProtoSyntax syntax)
        {
            SchemaGenerationOptions options;
            if (type is null && syntax == ProtoSyntax.Default)
            {
                options = SchemaGenerationOptions.Default;
            }
            else
            {
                options = new SchemaGenerationOptions { Syntax = syntax };
                if (type is not null) options.Types.Add(type);
            }
            return GetSchema(options);
        }


        /// <summary>
        /// Suggest a .proto definition for the given configuration
        /// </summary>
        /// <returns>The .proto definition as a string</returns>
        /// <param name="options">Options for schema generation</param>
        public virtual string GetSchema(SchemaGenerationOptions options)
        {
            ThrowHelper.ThrowNotSupportedException();
            #pragma warning disable CS8603 // possible null reference return
            return default;
            #pragma warning restore CS8603
        }

        /// <summary>
        /// Used to provide custom services for writing and parsing type names when using dynamic types. Both parsing and formatting
        /// are provided on a single API as it is essential that both are mapped identically at all times.
        /// </summary>
        public event TypeFormatEventHandler? DynamicTypeFormatting;

#pragma warning disable SYSLIB0011 // binary formatter - legacy only

        /// <summary>
        /// Creates a new IFormatter that uses protocol-buffer [de]serialization.
        /// </summary>
        /// <returns>A new IFormatter to be used during [de]serialization.</returns>
        /// <param name="type">The type of object to be [de]deserialized by the formatter.</param>
        public System.Runtime.Serialization.IFormatter CreateFormatter([DynamicallyAccessedMembers(DynamicAccess.ContractType)] Type type)
        {
            return new Formatter(this, type);
        }

        internal sealed class Formatter : System.Runtime.Serialization.IFormatter
        {
            private readonly TypeModel model;
            private readonly Type type;
            internal Formatter(TypeModel? model, Type type)
            {
                ThrowHelper.ThrowIfNull(model, nameof(model));
                ThrowHelper.ThrowIfNull(type, nameof(type)); // was nameof(model) - the guard named the wrong parameter
                this.model = model;
                this.type = type;
            }

            public System.Runtime.Serialization.SerializationBinder? Binder { get; set; }

            public System.Runtime.Serialization.StreamingContext Context { get; set; }

            // IFormatter (annotated from net5) promises object, but a root read of a non-message
            // type from an empty payload genuinely answers null, so the honest type stays and the
            // mismatch is suppressed here, where the reason can sit beside it
            #pragma warning disable CS8766 // nullability of return type does not match implemented member
            public object? Deserialize(Stream serializationStream)
            #pragma warning restore CS8766
            {
                using var state = ProtoReader.State.Create(serializationStream, model, Context);
                return state.DeserializeRootFallback(null, type);
            }

            public void Serialize(Stream serializationStream, object graph)
            {
                var state = ProtoWriter.State.Create(serializationStream, model, Context);
                try
                {
                    model.SerializeRootFallback(ref state, graph);
                }
                finally
                {
                    state.Dispose();
                }
            }

#pragma warning disable SYSLIB0050 // binary formatter - legacy only
            public System.Runtime.Serialization.ISurrogateSelector? SurrogateSelector { get; set; }
#pragma warning restore SYSLIB0050 // binary formatter - legacy only
        }

#pragma warning restore SYSLIB0011 // binary formatter - legacy only

#if DEBUG // this is used by some unit tests only, to ensure no buffering when buffering is disabled
        /// <summary>
        /// If true, buffering of nested objects is disabled
        /// </summary>
        public bool ForwardsOnly { get; set; }
#endif

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        internal static Type? ResolveKnownType(string name, Assembly? assembly)
        {
            if (string.IsNullOrEmpty(name)) return null;
            try
            {
                Type? type = Type.GetType(name);

                if (type is not null) return type;
            }
            catch { }
            try
            {
                int i = name.IndexOf(',');
                string fullName = (i > 0 ? name.Substring(0, i) : name).Trim();

                assembly ??= Assembly.GetCallingAssembly();

                Type? type = assembly?.GetType(fullName);
                if (type is not null) return type;
            }
            catch { }
            return null;
        }

        /// <summary>
        /// The field number that is used as a default when serializing/deserializing a list of objects.
        /// The data is treated as repeated message with field number 1.
        /// </summary>
        public const int ListItemTag = 1;
    }
}