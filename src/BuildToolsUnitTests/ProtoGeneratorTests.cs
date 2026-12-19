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
