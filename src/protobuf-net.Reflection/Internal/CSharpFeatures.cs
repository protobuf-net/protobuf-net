#nullable enable
using Google.Protobuf.Reflection;

namespace ProtoBuf.Reflection.Internal
{
    /// <summary>
    /// Reads Google's <c>pb.CSharpFeatures</c> (<c>google/protobuf/csharp_features.proto</c>), which
    /// arrives as extension 1004 of <see cref="FeatureSet"/>.
    /// </summary>
    /// <remarks>
    /// Decoded by hand rather than through a contract: the AOT model behind protogen's options only
    /// takes public contracts, and one bool is not worth public API. Reading the extension as
    /// <c>bytes</c> is also exactly right for repeats - protobuf-net appends repeated bytes, and
    /// concatenating an embedded message's occurrences IS protobuf's merge, so the last value of
    /// field 1 wins, as it should.
    /// </remarks>
    internal static class CSharpFeatures
    {
        private const int ExtensionField = 1004, NullableReferenceTypesField = 1;

        /// <summary>
        /// <c>nullable_reference_types</c> as <paramref name="features"/> states it, or null when it
        /// does not - so the scope inherits.
        /// </summary>
        internal static bool? NullableReferenceTypesOf(FeatureSet? features)
        {
            if (features is null) return null;
            var model = CustomProtogenSerializer.Instance;
            if (!Extensible.TryGetValue<byte[]>(model, features, ExtensionField, out var payload) || payload is null) return null;

            bool? result = null;
            using var state = ProtoReader.State.Create(payload, model);
            int field;
            while ((field = state.ReadFieldHeader()) > 0)
            {
                if (field == NullableReferenceTypesField) result = state.ReadBoolean();
                else state.SkipField();
            }
            return result;
        }
    }
}
