using Microsoft.CodeAnalysis;
using ProtoBuf.BuildTools.Generators;
using System;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace BuildToolsUnitTests
{
    public class ProtoGeneratorTests : GeneratorTestBase<ProtoFileGenerator>
    {
        public ProtoGeneratorTests(ITestOutputHelper testOutputHelper) : base(testOutputHelper) { }

        [Fact]
        public async Task BasicGenerateWorks()
        {
            (var result, var diagnostics) = await GenerateAsync(Text("test.proto", @"syntax = ""proto3""; message Foo {}"));

            Assert.Empty(diagnostics);
            Assert.Single(result.GeneratedTrees);
        }

        /// <summary>
        /// PBN1900: a typo in item metadata is reported rather than silently ignored.
        /// </summary>
        /// <remarks>
        /// Every one of these option parsers falls back rather than throwing - which is right for
        /// a build, but means <c>SubTypes="seald"</c> does nothing and says nothing. The negative
        /// cases matter as much as the positive: a VALID value must stay silent, or the warning
        /// becomes noise and gets suppressed wholesale.
        /// </remarks>
        [Theory]
        [InlineData("SubTypes", "sealed", false)]
        [InlineData("SubTypes", "Sealed", false)]     // case-insensitive, as MSBuild metadata is
        [InlineData("SubTypes", "seald", true)]
        [InlineData("OneOf", "enum", false)]
        [InlineData("OneOf", "enums", true)]
        [InlineData("Names", "noplural", false)]
        [InlineData("Names", "no-plural", true)]
        [InlineData("ListSet", "off", false)]         // IsEnabledValue lumps this with "anything
        [InlineData("ListSet", "of", true)]           // else"; only PBN1900 can tell them apart
        [InlineData("LangVersion", "whatever", false)] // free-form: must NOT be second-guessed
        public async Task UnrecognisedOptionValueIsReported(string key, string value, bool expectWarning)
        {
            var (_, diagnostics) = await GenerateAsync(Texts(
                ("test.proto", @"syntax = ""proto3""; message Foo { int32 id = 1; }",
                 // the harness adds the build_metadata.AdditionalFiles. prefix itself
                 new[] { (key, value) })));

            var reported = diagnostics.Where(d => d.Id == "PBN1900").ToArray();
            Assert.Equal(expectWarning ? 1 : 0, reported.Length);
            if (expectWarning)
            {
                Assert.Equal(DiagnosticSeverity.Warning, reported[0].Severity);
                // the message has to be actionable: it names the option AND the accepted spellings
                var text = reported[0].GetMessage();
                Assert.Contains(key, text);
                Assert.Contains(value, text);
            }
        }

        /// <summary>
        /// A build resolves the well-known imports from protobuf-net.Reflection's embedded copies, as
        /// protogen and the website do. BuildTools compiles Reflection's sources in and used to embed a
        /// hand-kept list of those files, which fell behind: every <c>*_features.proto</c>, the JSON and
        /// C++ option files, and <c>google/api</c>/<c>google/rpc</c> worked everywhere except in a build.
        /// </summary>
        [Theory]
        [InlineData("google/protobuf/c_sharp_features.proto")]
        [InlineData("google/protobuf/json_options.proto")]
        [InlineData("google/protobuf/cpp_features.proto")]
        [InlineData("google/api/annotations.proto")]
        [InlineData("google/rpc/status.proto")]
        [InlineData("google/protobuf/descriptor.proto")] // was always there; pins the resource names unchanged
        [InlineData("protobuf-net/bcl.proto")]
        public async Task WellKnownImportsResolveInABuild(string import)
        {
            (var result, var diagnostics) = await GenerateAsync(Text("test.proto",
                $@"syntax = ""proto3""; import ""{import}""; message Foo {{}}"));

            Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
            Assert.Single(result.GeneratedTrees);
        }

        [Fact]
        public async Task GenerateWithImport()
        {
            (var result, var diagnostics) = await GenerateAsync(
                Texts(
                    ("/code/x/y/foo.proto", @"
syntax = ""proto3"";
import ""import/bar.proto"";

message Foo {
    Bar bar = 1;
}
"),
                    ("/code/x/y/import/bar.proto", @"
syntax = ""proto3"";

message Bar {
    int32 i = 1;
}")
                ));
            Assert.Empty(diagnostics);
            Assert.Equal(2, result.GeneratedTrees.Length);
        }

        [Fact]
        public async Task EmbeddedImportWorks()
        {
            (var result, var diagnostics) = await GenerateAsync(Text("test.proto", @"
syntax = ""proto3"";
import ""google/protobuf/timestamp.proto"";
message Foo {
    .google.protobuf.Timestamp when = 1;
}"));
            Assert.Empty(diagnostics);
            Assert.Single(result.GeneratedTrees);
        }

        [Fact]
        public async Task DeepImportWorksWithExtraImport()
        {
            (var result, var diagnostics) = await GenerateAsync(Texts(
                ("/foo/google/protobuf/a.proto", @"
syntax = ""proto3"";
import ""google/protobuf/b.proto"";
message Foo {
    Bar bar = 1;
}", new[] { ("ImportPaths", "../../") }),
("/foo/google/protobuf/b.proto", @"
syntax = ""proto3"";
message Bar {}", null)
));
            Assert.Empty(diagnostics);
            Assert.Equal(2, result.GeneratedTrees.Length);
        }

        [Fact]
        public async Task DefinitionIsNotIncludedInOutput()
        {
            (var result, var diagnostics) = await GenerateAsync(Texts(
                ("/foo/google/protobuf/a.proto", @"
syntax = ""proto3"";
import ""google/protobuf/b.proto"";
message Foo {
    Bar bar = 1;
}", new[] { ("ImportPaths", "../../") }),
("/foo/google/protobuf/b.proto", @"
syntax = ""proto3"";
message Bar {}", new[] { ("IncludeInOutput", "False") }
)));
            Assert.Empty(diagnostics);
            Assert.Single(result.GeneratedTrees);
        }

        [Fact]
        public async Task IncludeInOutputGarbageInput()
        {
            (var result, var diagnostics) = await GenerateAsync(Texts(
                ("/foo/google/protobuf/a.proto", @"
syntax = ""proto3"";
import ""google/protobuf/b.proto"";
message Foo {
    Bar bar = 1;
}", new[] { ("ImportPaths", "../../") }),
                ("/foo/google/protobuf/b.proto", @"
syntax = ""proto3"";
message Bar {}", new[] { ("IncludeInOutput", "Garbage") }
                )));
            Assert.Empty(diagnostics);
            Assert.Equal(2, result.GeneratedTrees.Length);
        }

        [Fact]
        public async Task IncludeInOutputNoInput()
        {
            (var result, var diagnostics) = await GenerateAsync(Texts(
                ("/foo/google/protobuf/a.proto", @"
syntax = ""proto3"";
import ""google/protobuf/b.proto"";
message Foo {
    Bar bar = 1;
}", new[] { ("ImportPaths", "../../") }),
                ("/foo/google/protobuf/b.proto", @"
syntax = ""proto3"";
message Bar {}", new[] { ("IncludeInOutput", "") }
                )));
            Assert.Empty(diagnostics);
            Assert.Equal(2, result.GeneratedTrees.Length);
        }

        [Fact]
        public async Task PreservesUnknownFieldsByDefault()
        {
            (var result, var diagnostics) = await GenerateAsync(Text("test.proto", @"syntax = ""proto3""; message Foo {}"));

            Assert.Empty(diagnostics);
            var code = Assert.Single(result.GeneratedTrees).ToString();
            Assert.Contains("global::ProtoBuf.IExtensible", code);
        }

        /// <summary>
        /// The generated output is <c>#nullable enable</c>, so it has to agree with Core's annotations
        /// as well as compile against them. <c>IExtensible.GetExtensionObject</c> returns the extension
        /// field, which is null until an unknown field arrives; when Core declared the static it
        /// forwards to as <c>IExtension?</c> and the emitted method still said <c>IExtension</c>, every
        /// extensible message reported CS8603 in the consumer's build - and nothing here compiled the
        /// output with warnings visible, so it was found by counting BuildTools' own warnings.
        /// </summary>
        [Fact]
        public async Task ExtensibleOutputHasNoNullableWarnings()
        {
            // the generator annotates only for a project that has nullable on, as a consumer would
            static Project Nullable(Project p) => p.WithCompilationOptions(
                ((Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions)p.CompilationOptions!)
                    .WithNullableContextOptions(NullableContextOptions.Enable));
            (var result, var diagnostics) = await GenerateAsync(Text("test.proto",
                @"syntax = ""proto2""; message Foo { optional string name = 1; extensions 100 to 200; }"),
                projectModifier: Nullable);
            Assert.Empty(diagnostics);
            var tree = Assert.Single(result.GeneratedTrees);
            Assert.Contains("#nullable enable", tree.ToString());
            Assert.Contains("global::ProtoBuf.IExtension? global::ProtoBuf.IExtensible.GetExtensionObject", tree.ToString());

            (_, var compilation) = await ObtainProjectAndCompilationAsync(Nullable);
            var nullable = compilation.AddSyntaxTrees(tree).GetDiagnostics()
                .Where(d => d.Id.StartsWith("CS86", StringComparison.Ordinal) || d.Severity == DiagnosticSeverity.Error)
                .Select(d => $"{d.Id}: {d.GetMessage()}"); // as strings, so a failure names each one
            Assert.Empty(nullable);
        }

        [Fact]
        public async Task CanOptOutOfUnknownFieldPreservation()
        {
            (var result, var diagnostics) = await GenerateAsync(Texts(
                ("test.proto", @"syntax = ""proto3""; message Foo {}",
                new[] { ("PreserveUnknownFields", "false") })));

            Assert.Empty(diagnostics);
            var code = Assert.Single(result.GeneratedTrees).ToString();
            Assert.DoesNotContain("IExtensible", code);
            Assert.DoesNotContain("__pbn__extensionData", code);
        }

        [Theory]
        [InlineData("", "shock", false, "3.0")]
        [InlineData("package example;", "shock", false, "3.0")]
        [InlineData("option csharp_namespace = \"Example.Models\";", "shock", false, "3.0")]
        [InlineData("option csharp_namespace = \"Shock\";", "shock", false, "3.0")]
        [InlineData("", "shock", true, "3.0")]
        [InlineData("", "unrelated", false, "3.0")]
        [InlineData("", "unrelated", true, "3.0")]
        [InlineData("", "shock", false, "12.0")]
        [InlineData("", "unrelated", false, "12.0")]
        public async Task EnumDefaultCompilesWhenPropertyShadowsType(string fileOptions, string propertyName, bool nested, string langVersion)
        {
            (var result, var diagnostics) = await GenerateAsync(Texts(("test.proto", $@"
syntax = ""proto2"";
{fileOptions}
message Shock {{
    enum ShockType {{ TYPE1 = 1; TYPE2 = 2; }}
    message GenericShock {{
        optional double {propertyName} = 2;
        {(nested ? "message Nested {" : "")}
        optional ShockType a_type = 1;
        optional ShockType explicit_type = 3 [default = TYPE2];
        required ShockType required_type = 4 [default = TYPE2];
        repeated ShockType types = 5;
        {(nested ? "}" : "")}
    }}
}}", new[] { ("LangVersion", langVersion) })));

            Assert.Empty(diagnostics);
            var code = Assert.Single(result.GeneratedTrees).ToString();
            Assert.Contains("public Shock.ShockType AType", code);
            if (propertyName == "unrelated")
            {
                Assert.Contains("Shock.ShockType.", code);
                Assert.DoesNotContain("global::Shock.ShockType", code);
            }
            else
            {
                Assert.Contains("[global::System.ComponentModel.DefaultValue(global::", code);
            }
            var (_, compilation) = await ObtainProjectAndCompilationAsync(project => project.AddMetadataReference(
                MetadataReference.CreateFromFile(typeof(System.ComponentModel.DefaultValueAttribute).Assembly.Location)));
            compilation = compilation.AddSyntaxTrees(result.GeneratedTrees);
            Assert.DoesNotContain(compilation.GetDiagnostics(TestContext.Current.CancellationToken), x => x.Severity == DiagnosticSeverity.Error);
        }

        public static TheoryData<string, string, string> EnumDefaultQualificationCases
        {
            get
            {
                var data = new TheoryData<string, string, string>();
                foreach (var langVersion in new[] { "3.0", "12.0" })
                {
                    foreach (var (schema, defaultValue) in new[]
                    {
                        (@"syntax = ""proto2"";
enum Color { RED = 1; BLUE = 2; }
message Paint { optional Color color = 1; optional Color tint = 2; }", "Color.Red"),
                        (@"syntax = ""proto2""; package example;
enum Color { RED = 1; BLUE = 2; }
message Paint { optional .example.Color color = 1; optional Color tint = 2; }", "Color.Red"),
                        (@"syntax = ""proto2""; option csharp_namespace = ""Example.Models"";
enum Color { RED = 1; BLUE = 2; }
message Paint { optional Color color = 1; optional Color tint = 2; }", "Color.Red"),
                        (@"syntax = ""proto2""; package example;
message Color { enum Shade { RED = 1; BLUE = 2; } }
message Paint { optional .example.Color color = 1; optional Color.Shade tint = 2; }", "Color.Shade.Red"),
                        (@"syntax = ""proto2""; package example;
message Other { message Color {} }
message Color { enum Shade { RED = 1; BLUE = 2; } }
message Paint { optional Other.Color color = 1; optional Color.Shade tint = 2; }", "global::Example.Color.Shade.Red"),
                        (@"syntax = ""proto2"";
import ""protobuf-net/protogen.proto"";
enum Color { RED = 1; BLUE = 2; }
message Paint { repeated Color color = 1 [(.protobuf_net.fieldopt).name = ""Color""]; optional Color tint = 2; }", "global::Color.Red"),
                        (@"syntax = ""proto2"";
enum Color { RED = 1; BLUE = 2; }
message Paint { oneof choice { Color color = 1; } optional Color tint = 2; }", "Color.Red"),
                        (@"syntax = ""proto2"";
enum Color { RED = 1; BLUE = 2; }
message Paint { oneof choice { int32 color = 1; } optional Color tint = 2; }", "global::Color.Red"),
                        (@"edition = ""2023"";
enum Color { option features.enum_type = CLOSED; RED = 1; BLUE = 2; }
message Paint { Color color = 1; Color tint = 2; }", "Color.Red"),
                        (@"edition = ""2023"";
enum Color { option features.enum_type = CLOSED; RED = 1; BLUE = 2; }
message Paint { int32 color = 1; Color tint = 2; }", "global::Color.Red"),
                        (@"syntax = ""proto2"";
message Shock {
    enum ShockType { TYPE1 = 1; TYPE2 = 2; }
    message GenericShock { optional ShockType shock = 1; optional ShockType a_type = 2; }
}", "global::Shock.ShockType.Type1"),
                    })
                    {
                        data.Add(schema, defaultValue, langVersion);
                    }
                }
                return data;
            }
        }

        [Theory]
        [MemberData(nameof(EnumDefaultQualificationCases))]
        public async Task EnumDefaultOnlyQualifiesWhenMemberHasDifferentType(string schema, string defaultValue, string langVersion)
        {
            var (result, diagnostics) = await GenerateAsync(Texts(("test.proto", schema, new[] { ("LangVersion", langVersion) })));

            Assert.Empty(diagnostics);
            var code = Assert.Single(result.GeneratedTrees).ToString();
            var (_, compilation) = await ObtainProjectAndCompilationAsync(project => project.AddMetadataReference(
                MetadataReference.CreateFromFile(typeof(System.ComponentModel.DefaultValueAttribute).Assembly.Location)));
            compilation = compilation.AddSyntaxTrees(result.GeneratedTrees);
            Assert.DoesNotContain(compilation.GetDiagnostics(TestContext.Current.CancellationToken), x => x.Severity == DiagnosticSeverity.Error);
            Assert.Contains($"[global::System.ComponentModel.DefaultValue({defaultValue})]", code);
            if (!defaultValue.StartsWith("global::", StringComparison.Ordinal))
            {
                Assert.DoesNotContain("global::" + defaultValue, code);
            }
        }

        [Theory]
        [InlineData("", "Shock")]
        [InlineData("package original;", "Shock")]
        [InlineData("", "double")]
        [InlineData("package original;", "double")]
        public async Task ShadowedEnumDefaultHonorsMessageNamespace(string fileOptions, string propertyType)
        {
            var (result, diagnostics) = await GenerateAsync(Texts(("test.proto", $@"
syntax = ""proto2"";
import ""protobuf-net/protogen.proto"";
{fileOptions}
message Shock {{
    option (.protobuf_net.msgopt).namespace = ""Alternative"";
    enum ShockType {{ TYPE1 = 1; }}
    message GenericShock {{
        optional ShockType a_type = 1;
        optional {propertyType} shock = 2;
    }}
}}", new[] { ("LangVersion", "12.0") })));

            Assert.Empty(diagnostics);
            var code = Assert.Single(result.GeneratedTrees).ToString();
            Assert.Contains(propertyType == "Shock"
                ? "[global::System.ComponentModel.DefaultValue(Shock.ShockType.Type1)]"
                : "[global::System.ComponentModel.DefaultValue(global::Alternative.Shock.ShockType.Type1)]", code);
            var (_, compilation) = await ObtainProjectAndCompilationAsync(project => project.AddMetadataReference(
                MetadataReference.CreateFromFile(typeof(System.ComponentModel.DefaultValueAttribute).Assembly.Location)));
            compilation = compilation.AddSyntaxTrees(result.GeneratedTrees);
            Assert.DoesNotContain(compilation.GetDiagnostics(TestContext.Current.CancellationToken), x => x.Severity == DiagnosticSeverity.Error);
        }

        [Fact]
        public async Task DeepImportFailsWithoutExtraImport()
        {
            (var result, var diagnostics) = await GenerateAsync(Texts(
                ("/foo/google/protobuf/a.proto", @"
syntax = ""proto3"";
import ""google/protobuf/b.proto"";
message Foo {
    Bar bar = 1;
}", Array.Empty<(string,string)>()),
("/foo/google/protobuf/b.proto", @"
syntax = ""proto3"";
message Bar {}", null)
));
            Assert.Equal(3, diagnostics.Length);
            Assert.Single(diagnostics.Where(x => x.Id == "PBN1004" && x.GetMessage() == "unable to find: 'google/protobuf/b.proto'" && x.Severity == DiagnosticSeverity.Error));
            Assert.Single(diagnostics.Where(x => x.Id == "PBN1002" && x.GetMessage() == "type not found: 'Bar'" && x.Severity == DiagnosticSeverity.Error));
            Assert.Single(diagnostics.Where(x => x.Id == "PBN1020" && x.GetMessage() == "import not used: 'google/protobuf/b.proto'" && x.Severity == DiagnosticSeverity.Warning));
        }
    }
}
