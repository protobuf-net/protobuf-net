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
        [InlineData("e2026_cc_enable_arenas.proto", (int)ErrorCode.OptionRemoved)]
        [InlineData("e2024_java_multiple_files.proto", (int)ErrorCode.OptionRemoved)]
        [InlineData("e2024_java_nest_legacy_removed.proto", (int)ErrorCode.OptionRemoved)]
        [InlineData("e2024_cpp_namespace_not_introduced.proto", (int)ErrorCode.OptionNotIntroduced)]
        [InlineData("e2024_json_enumvalue_not_introduced.proto", (int)ErrorCode.OptionNotIntroduced)]
        [InlineData("e2024_csharp_nrt_not_introduced.proto", (int)ErrorCode.OptionNotIntroduced)]
        [InlineData("e2023_cpp_unstable_feature.proto", (int)ErrorCode.OptionNotIntroduced)]
        [InlineData("e2023_feature_extension_target.proto", (int)ErrorCode.OptionInvalidTarget)]
        [InlineData("e2_custom_option_target.proto", (int)ErrorCode.OptionInvalidTarget)]
        [InlineData("e2_option_dup_sub_block.proto", (int)ErrorCode.OptionSpecifiedMultipleTimes)]
        [InlineData("e2_option_dup_scalar_block.proto", (int)ErrorCode.OptionSpecifiedMultipleTimes)]
        [InlineData("e2_option_dup_scalar_stmts.proto", (int)ErrorCode.OptionAlreadySet)]
        [InlineData("e2_option_dup_two_blocks.proto", (int)ErrorCode.OptionAlreadySet)]
        [InlineData("e2_option_dup_stmt_then_block.proto", (int)ErrorCode.OptionAlreadySet)]
        [InlineData("e2_option_dup_leaf_then_sub.proto", (int)ErrorCode.OptionAlreadySet)]
        [InlineData("e2_option_dup_sub_twice.proto", (int)ErrorCode.OptionAlreadySet)]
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

        [Fact]
        public void DeprecatedFeatureWarnsButIsNotAnError()
        {
            var set = new FileDescriptorSet();
            set.AddImportPath(Path.Combine(Directory.GetCurrentDirectory(), "Schemas"));
            set.Add("editions/deprecated_feature2023.proto", includeInOutput: true);
            set.Process();

            var all = set.GetErrors();
            Assert.DoesNotContain(all, e => e.IsError);
            var warning = Assert.Single(all, e => e.ErrorNumber == (int)ErrorCode.OptionDeprecated);
            Assert.Contains("pb.CppFeatures.legacy_closed_enum", warning.Message);
        }

        /// <summary>
        /// The built-in option windows are a table rather than read from descriptor.proto at run
        /// time; this fails if the table and the embedded descriptor.proto ever disagree, which is
        /// what a future refresh of descriptor.proto would otherwise silently cause.
        /// </summary>
        [Fact]
        public void BuiltInOptionLifetimesMatchDescriptorProto()
        {
            var set = new FileDescriptorSet();
            set.Add("google/protobuf/descriptor.proto", includeInOutput: true);
            set.Process();
            Assert.DoesNotContain(set.GetErrors(), e => e.IsError);

            var file = set.Files.Single(f => f.Name == "google/protobuf/descriptor.proto");
            foreach (var options in file.MessageTypes.Where(m => m.Name.EndsWith("Options")))
            {
                foreach (var field in options.Fields)
                {
                    var support = field.Options?.feature_support;
                    if (options.Name == "FieldOptions" && field.Name == "feature_support") continue;
                    var listed = FileDescriptorProto.BuiltInFileOptionLifetimes.Where(x => options.Name == "FileOptions" && x.Name == field.Name).ToArray();
                    if (support is null)
                    {
                        Assert.Empty(listed);
                        continue;
                    }
                    Assert.True(options.Name == "FileOptions", $"{options.Name}.{field.Name} declares feature_support, and only FileOptions is checked");
                    var entry = Assert.Single(listed);
                    Assert.Equal(support.ShouldSerializeEditionIntroduced() ? support.EditionIntroduced : (Edition?)null, entry.Introduced);
                    Assert.Equal(support.ShouldSerializeEditionRemoved() ? support.EditionRemoved : (Edition?)null, entry.Removed);
                    Assert.Equal(support.ShouldSerializeRemovalError() ? support.RemovalError : null, entry.RemovalError);
                }
            }
        }
    }
}
