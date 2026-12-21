using Google.Protobuf.Reflection;
using Microsoft.VisualBasic;
using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace ProtoBuf.Reflection.Test
{
    // The VB twin of #1416 (issue #1177): inside a class with a property "Shock", the enum default
    // "Shock.ShockType.Type1" binds to the property and fails with BC30369. VB names are
    // case-insensitive, so a property "shock" hides the type "Shock" too, which C# does not suffer.
    // As in C#, a property whose type is the very type the name denotes is fine ("Color As Color"),
    // and must not be qualified, or regenerating output that already compiles produces a diff.
    public class VBEnumDefaultShadowingTests
    {
        private readonly ITestOutputHelper _log;
        public VBEnumDefaultShadowingTests(ITestOutputHelper log) => _log = log;

        public static TheoryData<string, string> Cases => new()
        {
            // "Color As Color": already resolves, so stays relative
            { @"syntax = ""proto2"";
enum Color { RED = 1; BLUE = 2; }
message Paint { optional Color color = 1; optional Color tint = 2; }", "Color.Red" },
            { @"syntax = ""proto2""; package example;
enum Color { RED = 1; BLUE = 2; }
message Paint { optional .example.Color color = 1; optional Color tint = 2; }", "Color.Red" },
            { @"syntax = ""proto2""; package example;
message Color { enum Shade { RED = 1; BLUE = 2; } }
message Paint { optional .example.Color color = 1; optional Color.Shade tint = 2; }", "Color.Shade.Red" },
            { @"syntax = ""proto2"";
enum Color { RED = 1; BLUE = 2; }
message Paint { oneof choice { Color color = 1; } optional Color tint = 2; }", "Color.Red" },
            { @"edition = ""2023"";
enum Color { option features.enum_type = CLOSED; RED = 1; BLUE = 2; }
message Paint { Color color = 1; Color tint = 2; }", "Color.Red" },

            // a genuine clash: qualified
            { @"syntax = ""proto2""; package example;
message Other { message Color {} }
message Color { enum Shade { RED = 1; BLUE = 2; } }
message Paint { optional Other.Color color = 1; optional Color.Shade tint = 2; }", "Global.Example.Color.Shade.Red" },
            { @"syntax = ""proto2"";
import ""protobuf-net/protogen.proto"";
enum Color { RED = 1; BLUE = 2; }
message Paint { repeated Color color = 1 [(.protobuf_net.fieldopt).name = ""Color""]; optional Color tint = 2; }", "Global.Color.Red" },
            { @"syntax = ""proto2"";
enum Color { RED = 1; BLUE = 2; }
message Paint { oneof choice { int32 color = 1; } optional Color tint = 2; }", "Global.Color.Red" },
            { @"edition = ""2023"";
enum Color { option features.enum_type = CLOSED; RED = 1; BLUE = 2; }
message Paint { int32 color = 1; Color tint = 2; }", "Global.Color.Red" },
            { @"syntax = ""proto2"";
message Shock {
    enum ShockType { TYPE1 = 1; TYPE2 = 2; }
    message GenericShock { optional double shock = 2; optional ShockType a_type = 1; }
}", "Global.Shock.ShockType.Type1" },
            { @"syntax = ""proto2""; package example;
message Shock {
    enum ShockType { TYPE1 = 1; TYPE2 = 2; }
    message GenericShock { message Nested { optional double shock = 2; optional ShockType a_type = 1; } optional double shock = 2; }
}", "Global.Example.Shock.ShockType.Type1" },
            { @"syntax = ""proto2"";
message Shock {
    enum ShockType { TYPE1 = 1; TYPE2 = 2; }
    message GenericShock { optional ShockType shock = 1; optional ShockType a_type = 2; }
}", "Global.Shock.ShockType.Type1" },

            // VB only: "shock" hides "Shock", since VB names ignore case
            { @"syntax = ""proto2"";
import ""protobuf-net/protogen.proto"";
message Shock {
    enum ShockType { TYPE1 = 1; TYPE2 = 2; }
    message GenericShock { optional double x = 2 [(.protobuf_net.fieldopt).name = ""shock""]; optional ShockType a_type = 1; }
}", "Global.Shock.ShockType.Type1" },

            // no clash at all: unchanged
            { @"syntax = ""proto2"";
message Shock {
    enum ShockType { TYPE1 = 1; TYPE2 = 2; }
    message GenericShock { optional double unrelated = 2; optional ShockType a_type = 1; }
}", "Shock.ShockType.Type1" },
        };

        [Theory]
        [MemberData(nameof(Cases))]
        public void EnumDefaultCompilesAndOnlyQualifiesAGenuineClash(string schema, string defaultValue)
        {
            var set = new FileDescriptorSet();
            Assert.True(set.Add("test.proto", source: new StringReader(schema)));
            set.Process();
            Assert.Empty(set.GetErrors());

            // langver 9 keeps the output inside what .NET Framework's VB compiler accepts
            // (no "#Disable Warning"), as the schema tests do
            var options = new Dictionary<string, string> { ["langver"] = "9" };
#pragma warning disable CS0618
            var code = VBCodeGenerator.Default.Generate(set, options: options).Single(x => x.Name == "test.vb").Text;
#pragma warning restore CS0618
            _log.WriteLine(code);

            Assert.Contains($"<Global.System.ComponentModel.DefaultValue({defaultValue})>", code);
            if (!defaultValue.StartsWith("Global.", StringComparison.Ordinal))
            {
                Assert.DoesNotContain("Global." + defaultValue, code);
            }

            // VB output can only be compiled where CodeDom has a VB compiler (.NET Framework)
            using var vb = new VBCodeProvider(new Dictionary<string, string>());
            var p = new CompilerParameters { GenerateInMemory = true };
            p.ReferencedAssemblies.Add(typeof(ProtoContractAttribute).Assembly.Location);
            p.ReferencedAssemblies.Add("System.dll");
            p.ReferencedAssemblies.Add("System.Core.dll");
            CompilerResults results;
            try
            {
                results = vb.CompileAssemblyFromSource(p, code);
            }
            catch (PlatformNotSupportedException)
            {
                return;
            }
            Assert.Empty(results.Errors.Cast<CompilerError>().Select(e => $"{e.ErrorNumber} line {e.Line}: {e.ErrorText}"));
        }
    }
}
