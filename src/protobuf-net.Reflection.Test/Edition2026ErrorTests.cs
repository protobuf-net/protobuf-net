using System.IO;
using System.Linq;
using Google.Protobuf.Reflection;
using ProtoBuf.Reflection;
using ProtoBuf.Reflection.Internal;
using Xunit;

namespace ProtoBuf.Schemas
{
    /// <summary>
    /// The protoc comparison harness proves that protoc and we both reject each error fixture,
    /// but not that we reject it for the reason the fixture exists for. This pins the reason,
    /// so a fixture cannot keep passing on some unrelated error.
    /// </summary>
    public class Edition2026ErrorTests
    {
        [Theory]
        [InlineData("e2026_collision_has.proto", (int)ErrorCode.NamingCollision)]
        [InlineData("e2026_collision_value.proto", (int)ErrorCode.NamingCollision)]
        [InlineData("e2026_collision_oneof.proto", (int)ErrorCode.NamingCollision)]
        [InlineData("e2026_collision_against_oneof.proto", (int)ErrorCode.NamingCollision)]
        [InlineData("e2026_descriptor.proto", (int)ErrorCode.NamingCollision)]
        [InlineData("e2024_style2026_collision.proto", (int)ErrorCode.NamingCollision)]
        [InlineData("e2026_strict_nested_message.proto", (int)ErrorCode.NestedExportNotAllowed)]
        [InlineData("e2026_strict_nested_enum.proto", (int)ErrorCode.NestedExportNotAllowed)]
        [InlineData("e2026_strict_namespace_not_local.proto", (int)ErrorCode.NestedExportNotAllowed)]
        [InlineData("e2026_limit_enum.proto", (int)ErrorCode.ProtoLimitExceeded)]
        [InlineData("e2026_limit_fields.proto", (int)ErrorCode.ProtoLimitExceeded)]
        [InlineData("e2026_limit_oneof_fields.proto", (int)ErrorCode.ProtoLimitExceeded)]
        [InlineData("e2026_limit_oneofs.proto", (int)ErrorCode.ProtoLimitExceeded)]
        [InlineData("e2024_proto_limits_not_introduced.proto", (int)ErrorCode.FeatureNotIntroduced)]
        [InlineData("e2024_naming_double_underscore.proto", (int)ErrorCode.NamingStyle)]
        [InlineData("e2024_naming_underscore_digit.proto", (int)ErrorCode.NamingStyle)]
        [InlineData("e2024_naming_trailing_underscore.proto", (int)ErrorCode.NamingStyle)]
        [InlineData("e2024_naming_enum_value_underscore.proto", (int)ErrorCode.NamingStyle)]
        public void FailsForTheIntendedReason(string fixture, int expected)
        {
            var set = new FileDescriptorSet();
            set.AddImportPath(Path.Combine(Directory.GetCurrentDirectory(), "Schemas"));
            set.Add("editions/errors/" + fixture, includeInOutput: true);
            set.Process();

            var errors = set.GetErrors().Where(e => e.IsError).ToArray();
            Assert.NotEmpty(errors);
            Assert.All(errors, e => Assert.Equal(expected, e.ErrorNumber));
        }
    }
}
