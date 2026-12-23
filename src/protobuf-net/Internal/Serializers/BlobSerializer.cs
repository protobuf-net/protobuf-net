using System;

namespace ProtoBuf.Internal.Serializers
{
    internal sealed class BlobSerializer<T> : IRuntimeProtoSerializerNode
    {
        bool IRuntimeProtoSerializerNode.IsScalar => true;
        public Type ExpectedType { get { return expectedType; } }

        private static readonly Type expectedType = typeof(T);

        public BlobSerializer(bool overwriteList)
        {
            this.overwriteList = overwriteList;
        }

        private readonly bool overwriteList;

        public object Read(ref ProtoReader.State state, object value)
        {
            return state.AppendBytes(overwriteList ? default : (T)value);
        }

        public void Write(ref ProtoWriter.State state, object value)
        {
            state.WriteBytes((T)value);
        }

        bool IRuntimeProtoSerializerNode.RequiresOldValue { get { return !overwriteList; } }
        bool IRuntimeProtoSerializerNode.ReturnsValue { get { return true; } }

        void IRuntimeProtoSerializerNode.EmitWrite(Compiler.CompilerContext ctx, Compiler.Local valueFrom)
        {
            ctx.EmitStateBasedWrite(nameof(ProtoWriter.State.WriteBytes), valueFrom, argType: typeof(T));
        }
        void IRuntimeProtoSerializerNode.EmitRead(Compiler.CompilerContext ctx, Compiler.Local entity)
        {
            // replacing passes default(T): null for byte[], but a zeroed struct for the struct
            // shapes (ArraySegment<byte>, Memory<byte>, ReadOnlyMemory<byte>) - a null reference
            // there is invalid IL, which went unnoticed while replace was opt-in
            using var tmp = overwriteList ? (typeof(T).IsValueType ? new Compiler.Local(ctx, typeof(T)) : default)
                : ctx.GetLocalWithValue(typeof(T), entity);
            if (overwriteList && tmp is not null) ctx.InitLocal(typeof(T), tmp); // locals are pooled, so not necessarily zeroed
            ctx.LoadState();
            if (tmp is null)
            {
                ctx.LoadNullRef();
            }
            else
            {
                ctx.LoadValue(tmp);
            }
            ctx.EmitCall(typeof(ProtoReader.State)
               .GetMethod(nameof(ProtoReader.State.AppendBytes),
               new[] { typeof(T)}));
        }
    }
}