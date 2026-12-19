using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using ProtoBuf.BuildTools.Generators;
using System;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Xunit;

namespace BuildToolsUnitTests
{
    /// <summary>
    /// Edition 2026's <c>(pb.csharp).nullable_reference_types</c> against protogen's own nullable
    /// annotations. Precedence, strongest first: a person's explicit <c>NullableReferenceType</c>;
    /// then the schema, per file, message and field, in either direction; then what the build
    /// infers from the consuming project. A message or field that resolves differently from its
    /// enclosing scope is bracketed with <c>#nullable</c> directives.
    /// </summary>
    public class NullableReferenceTypesOptionTests : GeneratorTestBase<ProtoFileGenerator>
    {
        private readonly ITestOutputHelper _log;
        public NullableReferenceTypesOptionTests(ITestOutputHelper testOutputHelper) : base(testOutputHelper) => _log = testOutputHelper;

        private static string Schema(string? fileValue) => $@"edition = ""2026"";
import option ""google/protobuf/c_sharp_features.proto"";
{(fileValue is null ? "" : $"option features.(pb.csharp).nullable_reference_types = {fileValue};")}
message Child {{
  int32 x = 1;
}}
message Plain {{
  Child inherited = 1;
}}
message Flipped {{
  option features.(pb.csharp).nullable_reference_types = {(fileValue == "false" ? "true" : "false")};
  Child turned = 1;
  Child back = 2 [features.(pb.csharp).nullable_reference_types = {(fileValue == "false" ? "false" : "true")}];
}}
";

        private static Func<Project, Project> ProjectNullable(bool enabled) => p => p.WithCompilationOptions(
            ((CSharpCompilationOptions)p.CompilationOptions!).WithNullableContextOptions(
                enabled ? NullableContextOptions.Enable : NullableContextOptions.Disable));

        private async Task<string> GenerateAndCompile(string schema, bool projectNullable, (string key, string value)[]? metadata = null)
        {
            (var result, var diagnostics) = await GenerateAsync(Texts(("test.proto", schema, metadata)),
                projectModifier: ProjectNullable(projectNullable));
            Assert.Empty(diagnostics);
            var tree = Assert.Single(result.GeneratedTrees);
            var code = tree.ToString();
            _log.WriteLine(code);

            // whatever was chosen, the directives must balance and the annotations must be legal
            // where they land - a '?' outside an annotations context is CS8632
            (_, var compilation) = await ObtainProjectAndCompilationAsync(ProjectNullable(projectNullable));
            var problems = compilation.AddSyntaxTrees(tree).GetDiagnostics()
                .Where(d => d.Id.StartsWith("CS86", StringComparison.Ordinal) || d.Severity == DiagnosticSeverity.Error)
                .Select(d => $"{d.Id}: {d.GetMessage()}");
            Assert.Empty(problems);
            return code;
        }

        // the property declaration for a message-typed member, which is what gains a '?'
        private static string Member(string code, string name)
            => Regex.Match(code, @"public (global::)?Child\??\s+" + name + @"\b").Value;

        private static bool Annotated(string code, string name)
        {
            var member = Member(code, name);
            Assert.False(member.Length == 0, $"no member {name}");
            return member.Contains("Child?");
        }

        [Fact]
        public async Task SchemaTurnsAnnotationsOffInANullableProject()
        {
            var code = await GenerateAndCompile(Schema("false"), projectNullable: true);

            Assert.False(Annotated(code, "Inherited"));   // the file says no
            Assert.True(Annotated(code, "Turned"));      // the message says yes
            Assert.False(Annotated(code, "Back"));        // and the field inside it says no again
            Assert.DoesNotContain("#nullable restore", code);
        }

        [Fact]
        public async Task SchemaTurnsAnnotationsOnInAProjectWithoutThem()
        {
            var code = await GenerateAndCompile(Schema("true"), projectNullable: false);

            Assert.True(Annotated(code, "Inherited"));
            Assert.False(Annotated(code, "Turned"));
            Assert.True(Annotated(code, "Back"));
        }

        [Fact]
        public async Task UnstatedInheritsWhatTheProjectInfers()
        {
            var on = await GenerateAndCompile(Schema(null), projectNullable: true);
            Assert.True(Annotated(on, "Inherited"));
            Assert.False(Annotated(on, "Turned"));       // the message still says false
            Assert.True(Annotated(on, "Back"));

            var off = await GenerateAndCompile(Schema(null), projectNullable: false);
            Assert.False(Annotated(off, "Inherited"));
            Assert.False(Annotated(off, "Turned"));
            Assert.True(Annotated(off, "Back"));          // the field says true, so it wins
        }

        [Theory]
        [InlineData("false", true)]
        [InlineData("true", false)]
        public async Task AnExplicitChoiceBeatsTheSchemaEverywhere(string metadata, bool projectNullable)
        {
            var code = await GenerateAndCompile(Schema(metadata == "true" ? "false" : "true"), projectNullable,
                new[] { ("NullableReferenceType", metadata) });

            var expected = metadata == "true";
            Assert.Equal(expected, Annotated(code, "Inherited"));
            Assert.Equal(expected, Annotated(code, "Turned"));
            Assert.Equal(expected, Annotated(code, "Back"));
            // a uniform answer needs nothing beyond the file-level directive
            Assert.True(Regex.Matches(code, "#nullable").Count <= 1, code);
        }
    }
}
