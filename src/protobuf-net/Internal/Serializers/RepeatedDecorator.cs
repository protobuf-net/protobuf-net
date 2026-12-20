using ProtoBuf.Compiler;
using ProtoBuf.Meta;
using ProtoBuf.Serializers;
using System;
using System.Reflection;

namespace ProtoBuf.Internal.Serializers
{
    /// <summary>
    /// A node whose read can be split into "collect one occurrence" (in the field loop) and "build the
    /// collection" (once, after it) - see <see cref="RepeatedCollector{T}"/>.
    /// </summary>
    internal interface IRepeatedCollecting
    {
        Type CollectorType { get; }
        void EmitCollect(CompilerContext ctx, Local collector);

        // the reflection path: the collector lives in a class (see CollectorBox<T>) and is only
        // ever reached by ref, so the mutable struct is never boxed or copied
        object CreateBox();
        void Collect(ref ProtoReader.State state, object box);
        bool HasValue(object box);
        object Complete(ref ProtoReader.State state, object oldValue, object box);
        void Release(object box);
    }

    /// <summary>
    /// A member-level node (property, field, Specified) that can finish a collected repeated member:
    /// the reflection path's equivalent of re-running the read chain with the repeated node
    /// redirected to CompleteRepeated.
    /// </summary>
    internal interface IMemberCompleting
    {
        void Complete(ref ProtoReader.State state, object entity, object box);
    }

    /// <summary>
    /// Holds a <see cref="RepeatedCollector{T}"/> for the reflection path. A class rather than a boxed
    /// struct: the collector is mutable, and boxing it would make every access a copy - a mutation
    /// made through one copy and lost from the next. Here it is only ever touched as
    /// <c>ref box.Value</c>.
    /// </summary>
    internal sealed class CollectorBox<T>
    {
        public RepeatedCollector<T> Value;
    }

    internal readonly struct CollectedMember
    {
        public CollectedMember(IRepeatedCollecting node, Local collector)
        {
            Node = node;
            Collector = collector;
        }
        public IRepeatedCollecting Node { get; }
        public Local Collector { get; }
    }

    internal static class RepeatedDecorator
    {
        /// <summary>
        /// The reflection path's (stricter) test: the member node must be exactly a property or field
        /// over a repeated node, optionally under a Specified decorator - the only shapes whose
        /// <see cref="IMemberCompleting"/> casts are known to hold. Anything else is read per
        /// occurrence, as before.
        /// </summary>
        internal static IRepeatedCollecting FindMemberCollecting(IRuntimeProtoSerializerNode node)
        {
            if (node is MemberSpecifiedDecorator specified) node = specified.TailNode;
            if (node is PropertyDecorator or FieldDecorator
                && ((ProtoDecoratorBase)node).TailNode is IRepeatedCollecting collecting)
            {
                return collecting;
            }
            return null;
        }

        /// <summary>
        /// Finds the repeated node at the bottom of a member's read chain, walking only through the
        /// decorators that a repeated member can carry; anything else (maps included) is read per
        /// occurrence as before.
        /// </summary>
        internal static IRepeatedCollecting FindCollecting(IRuntimeProtoSerializerNode node)
        {
            while (true)
            {
                switch (node)
                {
                    case IRepeatedCollecting collecting:
                        return collecting;
                    case MemberSpecifiedDecorator or PropertyDecorator or FieldDecorator:
                        node = ((ProtoDecoratorBase)node).TailNode;
                        break;
                    default:
                        return null;
                }
            }
        }

        public static IRuntimeProtoSerializerNode Create(RepeatedSerializerStub stub, int fieldNumber, SerializerFeatures features, CompatibilityLevel compatibilityLevel, DataFormat dataFormat)
        {
            if (stub is null) ThrowHelper.ThrowArgumentNullException(nameof(stub), $"No suitable repeated serializer resolved for stub");
            _ = stub.Serializer; // primes and validates
            return (IRuntimeProtoSerializerNode)Activator.CreateInstance(typeof(RepeatedDecorator<,>).MakeGenericType(stub.ForType, stub.ItemType),
                new object[] { fieldNumber, features, compatibilityLevel, dataFormat, stub });
        }
        internal static IRepeatedSerializer<T> GetSerializer<T>(MemberInfo original)
        {
            var provider = RuntimeTypeModel.GetUnderlyingProvider(original, typeof(T));
            object obj = provider switch
            {
                FieldInfo field when field.IsStatic => field.GetValue(null),
                MethodInfo method when method.IsStatic => method.Invoke(null, null),
                _ => null,
            };
            if (obj is IRepeatedSerializer<T> serializer) return serializer;
            ThrowHelper.ThrowInvalidOperationException($"No suitable repeated serializer resolved for {typeof(T).NormalizeName()}");
            return default;
        }
    }
    internal sealed class RepeatedDecorator<TCollection, T> : IRuntimeProtoSerializerNode, ICompiledSerializer, IRepeatedCollecting
    {
        private readonly int _fieldNumber;
        private readonly SerializerFeatures _features;
        private readonly CompatibilityLevel _compatibilityLevel;
        private readonly DataFormat _dataFormat;

        bool IRuntimeProtoSerializerNode.IsScalar
        {
            get
            {
                var inbuilt = TypeModel.GetInbuiltSerializer<T>(_compatibilityLevel, _dataFormat);
                return inbuilt is not null && inbuilt.Features.IsScalar();
            }
        }

        private readonly RepeatedSerializerStub _stub;
        private RepeatedSerializer<TCollection, T> Serializer => (RepeatedSerializer<TCollection, T>)_stub.Serializer;

        public RepeatedDecorator(int fieldNumber, SerializerFeatures features, CompatibilityLevel compatibilityLevel, DataFormat dataFormat, RepeatedSerializerStub stub)
        {
            _stub = stub;
            _fieldNumber = fieldNumber;
            _features = features;
            _compatibilityLevel = ValueMember.GetEffectiveCompatibilityLevel(compatibilityLevel, dataFormat);
            _dataFormat = dataFormat;
        }

        public Type ExpectedType => typeof(TCollection);
        public bool RequiresOldValue => true;
        bool IRuntimeProtoSerializerNode.ReturnsValue => true;

        public object Read(ref ProtoReader.State state, object value)
            => Serializer.ReadRepeated(ref state, _features, (TCollection)value, TypeModel.GetInbuiltSerializer<T>(_compatibilityLevel, _dataFormat));

        public Type CollectorType => typeof(RepeatedCollector<T>);

        public void EmitCollect(CompilerContext ctx, Local collector)
        {
            _ = Serializer; // this is to force a type-check
            var method = typeof(RepeatedSerializer<TCollection, T>).GetMethod(nameof(RepeatedSerializer<TCollection, T>.CollectRepeated));

            _stub.EmitProvider(ctx);
            ctx.LoadState();
            ctx.LoadValue((int)_features);
            ctx.LoadAddress(collector, CollectorType);
            ctx.LoadSelfAsService<ISerializer<T>, T>(_compatibilityLevel, _dataFormat);
            ctx.EmitCall(method);
        }

        object IRepeatedCollecting.CreateBox() => new CollectorBox<T>();

        void IRepeatedCollecting.Collect(ref ProtoReader.State state, object box)
            => Serializer.CollectRepeated(ref state, _features, ref ((CollectorBox<T>)box).Value, TypeModel.GetInbuiltSerializer<T>(_compatibilityLevel, _dataFormat));

        bool IRepeatedCollecting.HasValue(object box) => ((CollectorBox<T>)box).Value.HasValue;

        object IRepeatedCollecting.Complete(ref ProtoReader.State state, object oldValue, object box)
            => Serializer.CompleteRepeated(ref ((CollectorBox<T>)box).Value, _features, (TCollection)oldValue, state.Context);

        // idempotent: CompleteRepeated has usually released it already, and this is the safety net
        // for a read that throws before completion
        void IRepeatedCollecting.Release(object box) => ((CollectorBox<T>)box).Value.Dispose();

        public void EmitRead(CompilerContext ctx, Local valueFrom)
        {
            _ = Serializer; // this is to force a type-check
            using var loc = ctx.GetLocalWithValue(ExpectedType, valueFrom);

            if (ctx.TryGetCollector(this, out var collector))
            {
                // completing a collected member: build the collection once, merged onto the old value
                var complete = typeof(RepeatedSerializer<TCollection, T>).GetMethod(nameof(RepeatedSerializer<TCollection, T>.CompleteRepeated));
                _stub.EmitProvider(ctx);
                ctx.LoadAddress(collector, CollectorType);
                ctx.LoadValue((int)_features);
                ctx.LoadValue(loc);
                ctx.LoadSerializationContext(typeof(ISerializationContext));
                ctx.EmitCall(complete);
                return;
            }

            var method = typeof(RepeatedSerializer<TCollection, T>).GetMethod(nameof(RepeatedSerializer<TCollection, T>.ReadRepeated));
            _stub.EmitProvider(ctx);
            ctx.LoadState();
            ctx.LoadValue((int)_features);
            ctx.LoadValue(loc);
            ctx.LoadSelfAsService<ISerializer<T>, T>(_compatibilityLevel, _dataFormat);
            ctx.EmitCall(method);
        }

        public void Write(ref ProtoWriter.State state, object value)
            => Serializer.WriteRepeated(ref state, _fieldNumber, _features, (TCollection)value, TypeModel.GetInbuiltSerializer<T>(_compatibilityLevel, _dataFormat));

        public void EmitWrite(CompilerContext ctx, Local valueFrom)
        {
            var method = typeof(RepeatedSerializer<TCollection, T>).GetMethod(nameof(RepeatedSerializer<TCollection, T>.WriteRepeated));

            using var loc = ctx.GetLocalWithValue(ExpectedType, valueFrom);
            _stub.EmitProvider(ctx);
            ctx.LoadState();
            ctx.LoadValue(_fieldNumber);
            ctx.LoadValue((int)_features);
            ctx.LoadValue(loc);
            ctx.LoadSelfAsService<ISerializer<T>, T>(_compatibilityLevel, _dataFormat);
            ctx.EmitCall(method);
        }
    }
}
