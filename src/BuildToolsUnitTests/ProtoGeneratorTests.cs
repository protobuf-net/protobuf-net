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
            var (_, compilation) = await ObtainProjectAndCompilationAsync(project => project.AddMetadataReference(
                MetadataReference.CreateFromFile(typeof(System.ComponentModel.DefaultValueAttribute).Assembly.Location)));
            compilation = compilation.AddSyntaxTrees(result.GeneratedTrees);
            Assert.DoesNotContain(compilation.GetDiagnostics(TestContext.Current.CancellationToken), x => x.Severity == DiagnosticSeverity.Error);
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
