using ProtoBuf.Internal;
using ProtoBuf.Meta;
using ProtoBuf.Serializers;
using System;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Runtime.CompilerServices;

namespace ProtoBuf
{
    partial class ProtoWriter
    {
        ref partial struct State
        {
            /// <summary>
            /// Writes a string to the stream
            /// </summary>
            public void WriteString(int fieldNumber, string value, StringMap? map = null)
            {
                if (value is not null)
                {
                    WriteFieldHeader(fieldNumber, WireType.String);
                    WriteStringWithLengthPrefix(value, map);
                }
            }

#pragma warning disable IDE0060 // map isn't implemented yet, but we definitely want it
            private void WriteStringWithLengthPrefix(string value, StringMap? map)
#pragma warning restore IDE0060
            {
                var writer = _writer;
                if (string.IsNullOrEmpty(value))
                {
                    writer.ImplWriteVarint32(ref this, 0);
                    writer.ResetWireType();
                }
                else
                {
                    var len = UTF8.GetByteCount(value);
                    writer.ImplWriteVarint32(ref this, (uint)len);
                    writer.ResetWireType();
                    writer.ImplWriteString(ref this, value, len);
                }
            }
            /// <summary>
            /// Writes a string to the stream; supported wire-types: String
            /// </summary>
            public void WriteString(string value, StringMap? map = null)
            {
                switch (_writer.WireType)
                {
                    case WireType.String:
                        WriteStringWithLengthPrefix(value, map);
                        break;
                    default:
                        ThrowInvalidSerializationOperation();
                        break;
                }
            }

            /// <summary>
            /// Writes a Type to the stream, using the model's DynamicTypeFormatting if appropriate; supported wire-types: String
            /// </summary>
            public void WriteType(Type value)
            {
                WriteString(_writer.SerializeType(value));
            }

            /// <summary>
            /// Writes a field-header, indicating the format of the next data we plan to write.
            /// </summary>
            public void WriteFieldHeader(int fieldNumber, WireType wireType)
            {
                var writer = _writer;
                if (writer.WireType != WireType.None) FailPendingField(writer, fieldNumber, wireType);
                if (fieldNumber < 0) ThrowHelper.ThrowArgumentOutOfRangeException(nameof(fieldNumber));
                writer._needFlush = true;
                if (writer.packedFieldNumber == 0)
                {
                    writer.fieldNumber = fieldNumber;
                    writer.WireType = wireType;
                    WriteHeaderCore(fieldNumber, wireType);
                }
                else
                {
                    WritePackedField(writer, fieldNumber, wireType);
                }

                static void FailPendingField(ProtoWriter writer, int fieldNumber, WireType wireType)
                {
                    ThrowHelper.ThrowInvalidOperationException($"Cannot write a {wireType}/{fieldNumber} header until the {writer.WireType}/{writer.fieldNumber} data has been written; writer: {writer}");
                }
                static void WritePackedField(ProtoWriter writer, int fieldNumber, WireType wireType)
                {
                    if (writer.packedFieldNumber == fieldNumber)
                    { // we'll set things up, but note we *don't* actually write the header here
                        switch (wireType)
                        {
                            case WireType.Fixed32:
                            case WireType.Fixed64:
                            case WireType.Varint:
                            case WireType.SignedVarint:
                                break; // fine
                            default:
                                ThrowHelper.ThrowInvalidOperationException("Wire-type cannot be encoded as packed: " + wireType.ToString());
                                break;
                        }
                        writer.fieldNumber = fieldNumber;
                        writer.WireType = wireType;
                    }
                    else
                    {
                        ThrowHelper.ThrowInvalidOperationException("Field mismatch during packed encoding; expected " + writer.packedFieldNumber.ToString() + " but received " + fieldNumber.ToString());
                    }
                }
            }

            /// <summary>
            /// Writes a signed 32-bit integer to the stream; supported wire-types: Variant, Fixed32, Fixed64, SignedVariant
            /// </summary>
            public void WriteInt32Varint(int fieldNumber, int value)
            {
                WriteFieldHeader(fieldNumber, WireType.Varint);
                WriteInt32VarintImpl(value);
            }

            private void WriteInt32VarintImpl(int value)
            {
                var writer = _writer;
                if (value >= 0)
                {
                    writer.ImplWriteVarint32(ref this, (uint)value);
                    writer.ResetWireType();
                }
                else
                {
                    writer.ImplWriteVarint64(ref this, (ulong)(long)value);
                    writer.ResetWireType();
                }
            }

            /// <summary>
            /// Writes a signed 32-bit integer to the stream; supported wire-types: Variant, Fixed32, Fixed64, SignedVariant
            /// </summary>
            public void WriteInt32(int value)
            {
                var writer = _writer;
                switch (writer.WireType)
                {
                    case WireType.Fixed32:
                        writer.ImplWriteFixed32(ref this, (uint)value);
                        writer.ResetWireType();
                        return;
                    case WireType.Fixed64:
                        writer.ImplWriteFixed64(ref this, (ulong)(long)value);
                        writer.ResetWireType();
                        return;
                    case WireType.Varint:
                        WriteInt32VarintImpl(value);
                        return;
                    case WireType.SignedVarint:
                        writer.ImplWriteVarint32(ref this, Zig(value));
                        writer.ResetWireType();
                        return;
                    default:
                        ThrowInvalidSerializationOperation();
                        break;
                }
            }

            /// <summary>
            /// Writes a signed 8-bit integer to the stream; supported wire-types: Variant, Fixed32, Fixed64, SignedVariant
            /// </summary>
            public void WriteSByte(sbyte value) => WriteInt32(value);

            /// <summary>
            /// Writes a signed 16-bit integer to the stream; supported wire-types: Variant, Fixed32, Fixed64, SignedVariant
            /// </summary>
            public void WriteInt16(short value) => WriteInt32(value);

            /// <summary>
            /// Writes an unsigned 16-bit integer to the stream; supported wire-types: Variant, Fixed32, Fixed64
            /// </summary>
            public void WriteUInt16(ushort value) => WriteUInt32(value);

            /// <summary>
            /// Writes an unsigned 8-bit integer to the stream; supported wire-types: Variant, Fixed32, Fixed64
            /// </summary>
            public void WriteByte(byte value) => WriteUInt32(value);

            /// <summary>
            /// Writes a boolean to the stream; supported wire-types: Variant, Fixed32, Fixed64
            /// </summary>
            public void WriteBoolean(bool value) => WriteUInt32(value ? (uint)1 : (uint)0);

            /// <summary>
            /// Writes a native integer from the stream; supported wire-types: Variant, Fixed32, Fixed64
            /// </summary>
            [MethodImpl(HotPath)]
            public void WriteIntPtr(IntPtr value) => WriteInt64(value.ToInt64());

            /// <summary>
            /// Writes a native integer from the stream; supported wire-types: Variant, Fixed32, Fixed64
            /// </summary>
            [MethodImpl(HotPath)]
            public void WriteUIntPtr(UIntPtr value) => WriteUInt64(value.ToUInt64());

            /// <summary>
            /// Writes an unsigned 16-bit integer to the stream; supported wire-types: Variant, Fixed32, Fixed64
            /// </summary>
            public void WriteUInt32(uint value)
            {
                var writer = _writer;
                switch (writer.WireType)
                {
                    case WireType.Fixed32:
                        writer.ImplWriteFixed32(ref this, value);
                        writer.ResetWireType();
                        return;
                    case WireType.Fixed64:
                        writer.ImplWriteFixed64(ref this, value);
                        writer.ResetWireType();
                        return;
                    case WireType.Varint:
                        writer.ImplWriteVarint32(ref this, value);
                        writer.ResetWireType();
                        return;
                    default:
                        ThrowInvalidSerializationOperation();
                        break;
                }
            }

            /// <summary>
            /// Writes a double-precision number to the stream; supported wire-types: Fixed32, Fixed64
            /// </summary>
            public void WriteDouble(double value)
            {
                var writer = _writer;
                switch (writer.WireType)
                {
                    case WireType.Fixed32:
                        float f = (float)value;
                        if (float.IsInfinity(f) && !double.IsInfinity(value))
                        {
                            ThrowHelper.ThrowOverflowException();
                        }
                        WriteSingle(f);
                        return;
                    case WireType.Fixed64:
                        unsafe { writer.ImplWriteFixed64(ref this, *(ulong*)&value); }
                        writer.ResetWireType();
                        return;
                    default:
                        ThrowInvalidSerializationOperation();
                        return;
                }
            }

            /// <summary>
            /// Writes a single-precision number to the stream; supported wire-types: Fixed32, Fixed64
            /// </summary>
            public void WriteSingle(float value)
            {
                var writer = _writer;
                switch (writer.WireType)
                {
                    case WireType.Fixed32:
                        unsafe { writer.ImplWriteFixed32(ref this, *(uint*)&value); }
                        writer.ResetWireType();
                        return;
                    case WireType.Fixed64:
                        WriteDouble(value);
                        return;
                    default:
                        ThrowInvalidSerializationOperation();
                        break;
                }
            }

            /// <summary>
            /// Writes a signed 64-bit integer to the stream; supported wire-types: Variant, Fixed32, Fixed64, SignedVariant
            /// </summary>
            public void WriteInt64(long value)
            {
                var writer = _writer;
                switch (writer.WireType)
                {
                    case WireType.Fixed64:
                        writer.ImplWriteFixed64(ref this, (ulong)value);
                        writer.ResetWireType();
                        return;
                    case WireType.Varint:
                        writer.ImplWriteVarint64(ref this, (ulong)value);
                        writer.ResetWireType();
                        return;
                    case WireType.SignedVarint:
                        writer.ImplWriteVarint64(ref this, Zig(value));
                        writer.ResetWireType();
                        return;
                    case WireType.Fixed32:
                        writer.ImplWriteFixed32(ref this, checked((uint)(int)value));
                        writer.ResetWireType();
                        return;
                    default:
                        ThrowInvalidSerializationOperation();
                        break;
                }
            }

            /// <summary>
            /// Writes an unsigned 64-bit integer to the stream; supported wire-types: Variant, Fixed32, Fixed64
            /// </summary>
            public void WriteUInt64(ulong value)
            {
                var writer = _writer;
                switch (writer.WireType)
                {
                    case WireType.Fixed64:
                        writer.ImplWriteFixed64(ref this, value);
                        writer.ResetWireType();
                        return;
                    case WireType.Varint:
                        writer.ImplWriteVarint64(ref this, value);
                        writer.ResetWireType();
                        return;
                    case WireType.Fixed32:
                        writer.ImplWriteFixed32(ref this, checked((uint)value));
                        writer.ResetWireType();
                        return;
                    default:
                        ThrowInvalidSerializationOperation();
                        break;
                }
            }

            /// <summary>
            /// Writes a sub-item to the writer
            /// </summary>
            [MethodImpl(ProtoReader.HotPath)]
            public void WriteMessage<T>(SerializerFeatures features, T value, ISerializer<T>? serializer = null)
                => _writer.WriteMessage<T>(ref this, value, serializer, PrefixStyle.Base128, features.ApplyRecursionCheck());

            /// <summary>
            /// Writes a sub-item to the writer
            /// </summary>
            [MethodImpl(ProtoReader.HotPath)]
            public void WriteMessage<T>(int fieldNumber, SerializerFeatures features, T? value, ISerializer<T>? serializer = null)
            {
                Debug.Assert(!features.HasAny(SerializerFeatures.OptionWrappedValue), "wrapped value handling has not been processed correctly");
                if (!(TypeHelper<T>.CanBeNull && TypeHelper<T>.ValueChecker.IsNull(value)))
                {
                    WriteFieldHeader(fieldNumber, features.IsGroup() ? WireType.StartGroup : WireType.String);
#pragma warning disable CS8604 // the null test above is what excludes null here; the compiler cannot correlate it with TypeHelper<T>
                    _writer.WriteMessage<T>(ref this, value, serializer, PrefixStyle.Base128, features.ApplyRecursionCheck());
#pragma warning restore CS8604
                }
            }

            /// <summary>
            /// Writes a sub-item to the writer
            /// </summary>
            public void WriteGroup<T>(int fieldNumber, SerializerFeatures features, T value, ISerializer<T>? serializer = null)
            {
                if (!(TypeHelper<T>.CanBeNull && TypeHelper<T>.ValueChecker.IsNull(value)))
                {
                    WriteFieldHeader(fieldNumber, WireType.StartGroup);
                    _writer.WriteMessage<T>(ref this, value, serializer, PrefixStyle.Base128, features.ApplyRecursionCheck());
                }
            }

            /// <summary>
            /// Writes a value or sub-item to the writer
            /// </summary>
            public void WriteAny<T>(int fieldNumber, T value, ISerializer<T>? serializer = null)
            {
                serializer ??= TypeModel.ResolveSerializer<T>(Model);
                WriteAny<T>(fieldNumber, serializer.Features, value, serializer);
            }

            internal static WireType AssertWrappedAndGetWireType(ref SerializerFeatures features, out bool fieldPresence)
            {
                if (features.IsRepeated())
                {
                    fieldPresence = false;
                    return AssertWrappedAndGetWireType(ref features, SerializerFeatures.OptionWrappedCollection, SerializerFeatures.OptionWrappedCollectionGroup);
                }
                else
                {
                    fieldPresence = features.HasAny(SerializerFeatures.OptionWrappedValueFieldPresence);
                    return AssertWrappedAndGetWireType(ref features, SerializerFeatures.OptionWrappedValue, SerializerFeatures.OptionWrappedValueGroup);
                }
                static WireType AssertWrappedAndGetWireType(ref SerializerFeatures features,
                    SerializerFeatures demanded, SerializerFeatures group)
                {
                    if (!features.HasAny(demanded))
                    {
                        ThrowHelper.ThrowInvalidOperationException($"{nameof(WriteWrapped)} called for {features.GetCategory()}, but {demanded} was not specified");
                    }
                    features &= ~demanded; // we then *remove* that option, to prevent recursion from WriteAny
                    return features.HasAny(group) ? WireType.StartGroup : WireType.String;
                }
            }

            /// <summary>
            /// Write a value or sub-item with an additional level of message wrapping, that can be used to express <c>null</c> values of arbitrary types (as field 1)
            /// </summary>
            public void WriteWrapped<T>(int fieldNumber, SerializerFeatures features, T? value, ISerializer<T>? serializer = null)
            {
                serializer ??= TypeModel.ResolveSerializer<T>(Model);
                features.InheritFrom(serializer.Features);

                var wrapperFormat = AssertWrappedAndGetWireType(ref features, out var fieldPresence);
                bool isNull = TypeHelper<T>.CanBeNull && TypeHelper<T>.ValueChecker.IsNull(value);
                if (!fieldPresence && isNull)
                {
                    // nothing to do
                    return;
                }
                WriteFieldHeader(fieldNumber, wrapperFormat);

#pragma warning disable CS8604 // isNull excludes null below; the compiler cannot correlate it with TypeHelper<T>
                if (!isNull && (fieldPresence || TypeHelper<T>.ValueChecker.HasNonTrivialValue(value)))
                {   // only write the field if it has a meaningful value (note: we already remove the relevant wrap options,
                    // so: not recursive); if we're using field-presence, we write any non-null value; otherwise,
                    // (think 'wrappers.proto') we only write non-zero values

                    Debug.Assert(!features.HasAny(SerializerFeatures.OptionWrappedValue), "should not be wrapped");
                    GetWriter().WriteWrappedItem<T>(ref this, features, value, serializer);
#pragma warning restore CS8604
                }
                else
                {
                    GetWriter().WriteEmptyWrappedItem(ref this);
                }
            }

            /// <summary>
            /// Writes a value or sub-item to the writer
            /// </summary>
            public void WriteAny<T>(int fieldNumber, SerializerFeatures features, T? value, ISerializer<T>? serializer = null)
            {
                serializer ??= TypeModel.ResolveSerializer<T>(Model);
                features.InheritFrom(serializer.Features);

                if (features.HasAny(SerializerFeatures.OptionWrappedValue))
                {
                    WriteWrapped<T>(fieldNumber, features, value, serializer);
                    return;
                }
                if (!(TypeHelper<T>.CanBeNull && TypeHelper<T>.ValueChecker.IsNull(value)))
                {
#pragma warning disable CS8604 // the null test above is what excludes null here; the compiler cannot correlate it with TypeHelper<T>
                    switch (features.GetCategory())
                    {
                        case SerializerFeatures.CategoryRepeated:
                            // note we leave the field header to the interior in this case
                            ((IRepeatedSerializer<T>)serializer).WriteRepeated(ref this, fieldNumber, features, value);
                            break;
                        case SerializerFeatures.CategoryMessageWrappedAtRoot:
                        case SerializerFeatures.CategoryMessage:
                            WriteFieldHeader(fieldNumber, features.GetWireType());
                            _writer.WriteMessage<T>(ref this, value, serializer, PrefixStyle.Base128, features.ApplyRecursionCheck());
                            break;
                        case SerializerFeatures.CategoryScalar:
                            WriteFieldHeader(fieldNumber, features.GetWireType());
                            serializer.Write(ref this, value);
                            break;
                        default:
                            features.ThrowInvalidCategory();
                            break;
                    }
#pragma warning restore CS8604
                }
            }

            /// <summary>
            /// Writes a sub-type to the input writer
            /// </summary>
            public void WriteSubType<[DynamicallyAccessedMembers(DynamicAccess.ContractType)] T>(T value, ISubTypeSerializer<T>? serializer = null) where T : class
            {
                _writer.WriteSubType<T>(ref this, value, serializer ?? TypeModel.GetSubTypeSerializer<T>(Model));
            }

            /// <summary>
            /// Writes a sub-type to the input writer
            /// </summary>
            public void WriteSubType<[DynamicallyAccessedMembers(DynamicAccess.ContractType)] T>(int fieldNumber, T value, ISubTypeSerializer<T>? serializer = null) where T : class
            {
                WriteFieldHeader(fieldNumber, WireType.String);
                _writer.WriteSubType<T>(ref this, value, serializer ?? TypeModel.GetSubTypeSerializer<T>(Model));
            }

            /// <summary>
            /// Writes a base-type to the input writer
            /// </summary>
            // the annotation belongs on the generic parameter, not on 'value': applied to a parameter
            // whose type is neither Type nor string it does nothing at all, and reports IL2098
            public void WriteBaseType<[DynamicallyAccessedMembers(DynamicAccess.ContractType)] T>(T value, ISubTypeSerializer<T>? serializer = null) where T : class
                => (serializer ?? TypeModel.GetSubTypeSerializer<T>(Model)).WriteSubType(ref this, value);

            internal readonly TypeModel? Model => _writer?.Model;

            /// <summary>
            /// Gets the serializer associated with a specific type
            /// </summary>
            [MethodImpl(HotPath)]
            public ISerializer<T> GetSerializer<[DynamicallyAccessedMembers(DynamicAccess.ContractType)] T>() => TypeModel.GetSerializer<T>(Model);

            internal readonly WireType WireType
            {
                get => _writer.WireType;
                set => _writer.WireType = value;
            }

            internal readonly int Depth => _writer.Depth;

            internal readonly int FieldNumber
            {
                get => _writer.fieldNumber;
                private set => _writer.fieldNumber = value;
            }

            internal readonly long GetPosition() => Position64;

            internal readonly ProtoWriter GetWriter() => _writer;

            /// <summary>
            /// The serialization context associated with this instance
            /// </summary>
            public readonly ISerializationContext Context => _writer;

            /// <summary>
            /// Writes a byte-array to the stream; supported wire-types: String
            /// </summary>
            public void WriteBytes(System.Buffers.ReadOnlySequence<byte> data)
            {
                var writer = _writer;
                int length = checked((int)data.Length);
                switch (writer.WireType)
                {
                    case WireType.Fixed32:
                        if (length != 4) ThrowHelper.ThrowArgumentException(nameof(length));
                        writer.ImplWriteBytes(ref this, data);
                        writer.ResetWireType();
                        return;
                    case WireType.Fixed64:
                        if (length != 8) ThrowHelper.ThrowArgumentException(nameof(length));
                        writer.ImplWriteBytes(ref this, data);
                        writer.ResetWireType();
                        return;
                    case WireType.String:
                        writer.ImplWriteVarint32(ref this, (uint)length);
                        writer.ResetWireType();
                        if (length == 0) return;
                        writer.ImplWriteBytes(ref this, data);
                        break;
                    default:
                        ThrowInvalidSerializationOperation();
                        break;
                }
            }

            /// <summary>
            /// Writes a byte-array to the stream; supported wire-types: String
            /// </summary>
            [MethodImpl(HotPath)]
            public void WriteBytes(ArraySegment<byte> data)
                => WriteBytes(new ReadOnlyMemory<byte>(data.Array, data.Offset, data.Count));

            /// <summary>
            /// Writes a byte-array to the stream; supported wire-types: String
            /// </summary>
            [MethodImpl(HotPath)]
            public void WriteBytes(byte[] data)
                => WriteBytes(new ReadOnlyMemory<byte>(data));

            /// <summary>
            /// Writes a binary chunk to the stream; supported wire-types: String
            /// </summary>
            [MethodImpl(HotPath)]
            public void WriteBytes<TStorage>(TStorage value, IMemoryConverter<TStorage, byte>? converter = null)
                => WriteBytes((ReadOnlyMemory<byte>)(
                    converter ?? DefaultMemoryConverter<byte>.GetFor<TStorage>(Model)
                    ).GetMemory(value));

            /// <summary>
            /// Writes a binary chunk to the stream; supported wire-types: String
            /// </summary>
            [MethodImpl(HotPath)]
            public void WriteBytes(Memory<byte> data)
                => WriteBytes(data.Span);

            /// <summary>
            /// Writes a binary chunk to the stream; supported wire-types: String
            /// </summary>
            public void WriteBytes(ReadOnlyMemory<byte> data)
                => WriteBytes(data.Span);

            /// <summary>
            /// Writes a binary chunk to the stream; supported wire-types: String
            /// </summary>
            public void WriteBytes(ReadOnlySpan<byte> data)
            {
                var writer = _writer;
                var length = data.Length;
                switch (writer.WireType)
                {
                    case WireType.Fixed32:
                        if (length != 4) ThrowHelper.ThrowArgumentException(nameof(length));
                        writer.ImplWriteBytes(ref this, data);
                        writer.ResetWireType();
                        return;
                    case WireType.Fixed64:
                        if (length != 8) ThrowHelper.ThrowArgumentException(nameof(length));
                        writer.ImplWriteBytes(ref this, data);
                        writer.ResetWireType();
                        return;
                    case WireType.String:
                        writer.ImplWriteVarint32(ref this, (uint)length);
                        writer.ResetWireType();
                        if (length == 0) return;
                        writer.ImplWriteBytes(ref this, data);
                        break;
                    default:
                        ThrowInvalidSerializationOperation();
                        break;
                }
            }

            /// <summary>
            /// Writes an object to the input writer as a root value; if the
            /// object is determined to be a scalar, it is written as though it were
            /// part of a message with field-number 1
            /// </summary>
            public long SerializeRoot<[DynamicallyAccessedMembers(DynamicAccess.ContractType)] T>(T? value, ISerializer<T>? serializer = null)
            {
                try
                {
                    CheckClear();
                    serializer ??= TypeModel.GetSerializer<T>(Model);
                    // NOTE: the root is deliberately NOT measured here to presize the buffer.
                    // Measure() is user-visible - consumers implement it, Issue1232 pins the
                    // exact call counts, and an implementation may measure BY WRITING - so
                    // asking a root that nothing else was going to measure is neither free nor
                    // invisible. notes/nano-writer.md, "the presized lease, and why it is parked".
                    long before = GetPosition();
#if FEAT_DYNAMIC_REF
                    if (TypeHelper<T>.IsReferenceType && value is object)
                        SetRootObject(value);
#endif
                    WriteAsRoot<T>(value, serializer);
                    CheckClear();
                    long after = GetPosition();
                    return after - before;
                }
                catch
                {
                    Abandon();
                    throw;
                }
            }

            internal void WriteAsRoot<[DynamicallyAccessedMembers(DynamicAccess.ContractType)] T>(T? value, ISerializer<T> serializer)
            {
                var features = serializer.Features;
                var category = features.GetCategory();

                if (category == SerializerFeatures.CategoryMessageWrappedAtRoot)
                {
                    // to preserve legacy behavior of DateTime/TimeSpan etc
                    WriteMessage<T>(1, default, value, serializer);
                }
                else if (TypeHelper<T>.CanBeNull && TypeHelper<T>.ValueChecker.IsNull(value))
                {
                    // nothing to do
                }
                else
                {
#pragma warning disable CS8604 // the null test above is what excludes null here; the compiler cannot correlate it with TypeHelper<T>
                    switch (category)
                    {
                        case SerializerFeatures.CategoryScalar:
                            WriteFieldHeader(1, features.GetWireType());
                            serializer.Write(ref this, value);
                            break;
                        case SerializerFeatures.CategoryMessage:
                            serializer.Write(ref this, value);
                            break;
                        case SerializerFeatures.CategoryRepeated:
                            if (Model.OmitsOption(TypeModel.TypeModelOptions.AllowPackedEncodingAtRoot))
                                features |= SerializerFeatures.OptionPackedDisabled;
                            ((IRepeatedSerializer<T>)serializer).WriteRepeated(ref this, 1, features, value);
                            break;
                        default:
                            features.ThrowInvalidCategory();
                            break;
                    }
#pragma warning restore CS8604
                }
            }

            //[MethodImpl(HotPath)]
            //internal void SerializeRaw<T>(T value, ISerializer<T> serializer)
            //    => (serializer ?? TypeModel.GetSerializer<T>(Model)).Write(ref this, value);

#if FEAT_DYNAMIC_REF
            /// <summary>
            /// Specifies a known root object to use during reference-tracked serialization
            /// </summary>
            [MethodImpl(HotPath)]
            internal void SetRootObject(object value) => _writer.SetRootObject(value);

            [MethodImpl(HotPath)]
            internal int AddObjectKey(object value, out bool existing) => _writer.AddObjectKey(value, out existing);
#endif

            /// <summary>
            /// Abandon any pending unflushed data
            /// </summary>
            [MethodImpl(HotPath)]
            public readonly void Abandon() => _writer?.Abandon();

            void CheckClear() => _writer?.CheckClear(ref this);

            /// <summary>
            /// Used for packed encoding; writes the length prefix using fixed sizes rather than using
            /// buffering. Only valid for fixed-32 and fixed-64 encoding.
            /// </summary>
            internal void WritePackedPrefix(int elementCount, WireType wireType)
            {
                if (WireType != WireType.String) ThrowHelper.ThrowInvalidOperationException("Invalid wire-type: " + WireType);
                if (elementCount < 0) ThrowHelper.ThrowArgumentOutOfRangeException(nameof(elementCount));
                ulong bytes;
                switch (wireType)
                {
                    // use long in case very large arrays are enabled
                    case WireType.Fixed32: bytes = ((ulong)elementCount) << 2; break; // x4
                    case WireType.Fixed64: bytes = ((ulong)elementCount) << 3; break; // x8
                    default:
                        ThrowHelper.ThrowArgumentOutOfRangeException(nameof(wireType), "Invalid wire-type: " + wireType);
                        bytes = default;
                        break;
                };
                _writer.ImplWriteVarint64(ref this, bytes);
                _writer.ResetWireType();
            }

#if FEAT_DYNAMIC_REF
            /// <summary>
            /// Write an encapsulated sub-object, using the supplied unique key (reprasenting a type).
            /// </summary>
            /// <param name="value">The object to write.</param>
            /// <param name="type">The type that uniquely identifies the type within the model.</param>
            public void WriteObject(object value, Type type)
            {
                var model = Model;
                if (model is null)
                {
                    ThrowHelper.ThrowInvalidOperationException("Cannot serialize sub-objects unless a model is provided");
                }
                if (type is null) type = value.GetType();

                
                if (model.CanSerialize(type)
                    && DynamicStub.TrySerialize(ObjectScope.WrappedMessage, type, model, ref this, value))
                {
                    // done!
                }
                else
                {
#pragma warning disable CS0618
                    SubItemToken token = StartSubItem(value);
                    if (model.TrySerializeAuxiliaryType(ref this, type, DataFormat.Default, TypeModel.ListItemTag, value, false, null))
                    {
                        // all ok
                    }
                    else
                    {
                        TypeModel.ThrowUnexpectedType(value.GetType());
                    }
                    EndSubItem(token);
#pragma warning restore CS0618
                }

            }
#endif

            internal void WriteObject(object value, [DynamicallyAccessedMembers(DynamicAccess.ContractType)] Type type, PrefixStyle style, int fieldNumber)
            {
                var model = Model;
                if (model is null)
                {
                    ThrowHelper.ThrowInvalidOperationException("Cannot serialize sub-objects unless a model is provided");
                }
                type ??= value.GetType();
                if (WireType != WireType.None) ThrowInvalidSerializationOperation();

                switch (style)
                {
                    case PrefixStyle.Base128:
                        WireType = WireType.String;
                        FieldNumber = fieldNumber;
                        if (fieldNumber > 0) WriteHeaderCore(fieldNumber, WireType.String);
                        break;
                    case PrefixStyle.Fixed32:
                    case PrefixStyle.Fixed32BigEndian:
                        FieldNumber = 0;
                        WireType = WireType.Fixed32;
                        break;
                    default:
                        ThrowHelper.ThrowArgumentOutOfRangeException(nameof(style));
                        break;
                }

#pragma warning disable CS0618
                SubItemToken token = StartSubItem(value, style);
                if (!DynamicStub.TrySerializeAny(TypeModel.ListItemTag, SerializerFeatures.CategoryMessageWrappedAtRoot, type, Model, ref this, value))
                {
                    TypeModel.ThrowUnexpectedType(value.GetType(), Model);
                }
                EndSubItem(token, style);
#pragma warning restore CS0618
            }
            internal void WriteHeaderCore(int fieldNumber, WireType wireType)
            {
                uint header = (((uint)fieldNumber) << 3)
                    | (((uint)wireType) & 7);
                _writer.ImplWriteVarint32(ref this, header);
            }

            /// <summary>
            /// Indicates the start of a nested record.
            /// </summary>
            /// <param name="instance">The instance to write.</param>
            /// <returns>A token representing the state of the stream; this token is given to EndSubItem.</returns>
            [Obsolete(PreferWriteMessage, false)]
            public SubItemToken StartSubItem(object? instance) => StartSubItem(instance, PrefixStyle.Base128);

            /// <summary>
            /// Releases any resources associated with this instance
            /// </summary>
            public void Dispose()
            {
                var writer = _writer;
                this = default;
                writer?.Dispose();
            }

            [Obsolete(PreferWriteMessage, false)]
            internal SubItemToken StartSubItem(object? instance, PrefixStyle style)
            {
                _writer.PreSubItem(ref this, instance);
                switch (WireType)
                {
                    case WireType.StartGroup:
                        WireType = WireType.None;
                        return new SubItemToken((long)(-FieldNumber));
                    case WireType.Fixed32:
                        switch (style)
                        {
                            case PrefixStyle.Fixed32:
                            case PrefixStyle.Fixed32BigEndian:
                                break; // OK
                            default:
                                ThrowInvalidSerializationOperation();
                                return default;
                        }
                        goto case WireType.String;
                    case WireType.String:
#if DEBUG
                        if (Model is not null && Model.ForwardsOnly)
                        {
                            ThrowHelper.ThrowProtoException("Should not be buffering data: " + instance ?? "(null)");
                        }
#endif
                        return _writer.ImplStartLengthPrefixedSubItem(ref this, instance, style);
                    default:
                        ThrowInvalidSerializationOperation();
                        return default;
                }
            }

            [Obsolete(PreferWriteMessage, false)]
            internal void EndSubItem(SubItemToken token, PrefixStyle style)
            {
                _writer.PostSubItem(ref this);
                int value = (int)token.value64;
                if (value < 0)
                {   // group - very simple append
                    WriteHeaderCore(-value, WireType.EndGroup);
                    WireType = WireType.None;
                }
                else
                {
                    _writer.ImplEndLengthPrefixedSubItem(ref this, token, style);
                }
            }

            /// <summary>
            /// Flushes data to the underlying stream, and releases any resources. The underlying stream is *not* disposed
            /// by this operation.
            /// </summary>
            public void Close()
            {
                CheckClear();
                _writer?.Cleanup();
            }

            /// <summary>
            /// Indicates the end of a nested record.
            /// </summary>
            /// <param name="token">The token obtained from StartubItem.</param>
            [Obsolete(PreferWriteMessage, false)]
            public void EndSubItem(SubItemToken token)
                => EndSubItem(token, PrefixStyle.Base128);

            /// <summary>
            /// Copies any extension data stored for the instance to the underlying stream
            /// </summary>
            public void AppendExtensionData(IExtensible instance)
            {
                ThrowHelper.ThrowIfNull(instance, nameof(instance));
                // we expect the writer to be raw here; the extension data will have the
                // header detail, so we'll copy it implicitly
                if (WireType != WireType.None) ThrowInvalidSerializationOperation();

                AppendExtensionDataImpl(instance.GetExtensionObject(false));
            }

            private void AppendExtensionDataImpl(IExtension? extn)
            {
                if (extn is object)
                {
                    // unusually we *don't* want "using" here; the "finally" does that, with
                    // the extension object being responsible for disposal etc
                    Stream source = extn.BeginQuery();
                    try
                    {
                        if (ProtoReader.TryConsumeSegmentRespectingPosition(source, out var data, ProtoReader.TO_EOF))
                        {
                            _writer.ImplWriteBytes(ref this, new ReadOnlySpan<byte>(data.Array, data.Offset, data.Count));
                        }
                        else
                        {
                            _writer.ImplCopyRawFromStream(ref this, source);
                        }
                    }
                    finally { extn.EndQuery(source); }
                }
            }

            /// <summary>
            /// Copies any extension data stored for the instance to the underlying stream
            /// </summary>
            public void AppendExtensionData(ITypedExtensible instance, Type type)
            {
                ThrowHelper.ThrowIfNull(instance, nameof(instance));
                // we expect the writer to be raw here; the extension data will have the
                // header detail, so we'll copy it implicitly
                if (WireType != WireType.None) ThrowInvalidSerializationOperation();

                AppendExtensionDataImpl(instance.GetExtensionObject(type, false));
            }

            // general purpose serialization exception message
            [MethodImpl(MethodImplOptions.NoInlining)]
            internal void ThrowInvalidSerializationOperation()
            {
                if (_writer is null) ThrowHelper.ThrowProtoException("No underlying writer");
                ThrowHelper.ThrowProtoException($"Invalid serialization operation with wire-type {WireType} at position {GetPosition()}, depth {Depth}");
            }

            [MethodImpl(MethodImplOptions.NoInlining)]
            internal readonly void ThrowTooDeep(int depth) => ThrowHelper.ThrowInvalidOperationException("Maximum model depth exceeded (see " + nameof(TypeModel) + "." + nameof(TypeModel.MaxDepth) + "): " + depth.ToString());

            /// <summary>
            /// Used for packed encoding; indicates that the next field should be skipped rather than
            /// a field header written. Note that the field number must match, else an exception is thrown
            /// when the attempt is made to write the (incorrect) field. The wire-type is taken from the
            /// subsequent call to WriteFieldHeader. Only primitive types can be packed.
            /// </summary>
            public readonly void SetPackedField(int fieldNumber)
            {
                if (fieldNumber <= 0) ThrowHelper.ThrowArgumentOutOfRangeException(nameof(fieldNumber));
                _writer.packedFieldNumber = fieldNumber;
            }

            /// <summary>
            /// Used for packed encoding; explicitly reset the packed field marker; this is not required
            /// if using StartSubItem/EndSubItem
            /// </summary>
            public readonly void ClearPackedField(int fieldNumber)
            {
                if (fieldNumber != _writer.packedFieldNumber)
                    ThrowWrongPackedField(fieldNumber, _writer);
                _writer.packedFieldNumber = 0;

                static void ThrowWrongPackedField(int fieldNumber, ProtoWriter writer)
                {
                    ThrowHelper.ThrowInvalidOperationException("Field mismatch during packed encoding; expected " + writer.packedFieldNumber.ToString() + " but received " + fieldNumber.ToString());
                }
            }

            /// <summary>
            /// Throws an exception indicating that the given enum cannot be mapped to a serialized value.
            /// </summary>
            public void ThrowEnumException(object enumValue)
            {
                string rhs = enumValue is null ? "<null>" : (enumValue.GetType().FullName + "." + enumValue.ToString());
                ThrowHelper.ThrowProtoException($"No wire-value is mapped to the enum {rhs} at position {GetPosition()}");
            }
        }

        internal void InitializeFrom(ProtoWriter writer) => netCache?.InitializeFrom(writer?.netCache);

        internal void CopyBack(ProtoWriter writer) => netCache?.CopyBack(writer?.netCache);

        internal int GetLengthHits(out int misses)
        {
            misses = netCache?.LengthMisses ?? 0;
            return netCache?.LengthHits ?? 0;
        }
    }
}
