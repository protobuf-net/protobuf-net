using ProtoBuf.Meta;
using System;

namespace ProtoBuf
{
    /// <summary>
    /// Represents common state during a serialization operation; this instance should not be stored - it may be reused later with different meaning
    /// </summary>
    public interface ISerializationContext
    {
        /// <summary>
        /// The type-model that represents the operation, if any
        /// </summary>
        /// <remarks>Null is a supported state, not a missing value: with no model, only the inbuilt
        /// serializers resolve, and depth, buffer size and options take their defaults.</remarks>
        TypeModel? Model { get; }

        /// <summary>
        /// Additional information about this serialization operation.
        /// </summary>
        object? UserState { get; }
    }
}
