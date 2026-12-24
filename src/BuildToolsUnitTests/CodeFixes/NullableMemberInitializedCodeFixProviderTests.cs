using BuildToolsUnitTests.CodeFixes.Abstractions;
using Microsoft.CodeAnalysis.Testing;
using ProtoBuf.BuildTools.Analyzers;
using ProtoBuf.CodeFixes;
using System.Threading.Tasks;
using Xunit;

namespace BuildToolsUnitTests.CodeFixes
{
    public class NullableMemberInitializedCodeFixProviderTests : CodeFixProviderTestsBase<NullableMemberInitializedCodeFixProvider>
    {
        private readonly DiagnosticResult[] _standardExpectedDiagnostics = new[] {
            new DiagnosticResult(DataContractAnalyzer.MissingCompatibilityLevel)
        };

        private static string Wrap(string body) => @"#nullable enable
using ProtoBuf;
using System.ComponentModel;
" + body;

        [Theory]
        [InlineData(
            "[ProtoContract] public class Foo { [ProtoMember(1)] public int? {|PBN0029:Timeout|} { get; set; } = 30; }",
            "[ProtoContract] public class Foo { [ProtoMember(1)] public int? Timeout { get; set; } }")]
        [InlineData(
            "[ProtoContract] public class Foo { [ProtoMember(1)] public int? {|PBN0029:Timeout|} = 30; }",
            "[ProtoContract] public class Foo { [ProtoMember(1)] public int? Timeout; }")]
        // with [NullWrappedValue] the initializer costs a zero as well, and goes the same way
        [InlineData(
            "[ProtoContract] public class Foo { [ProtoMember(1), NullWrappedValue] public bool? {|PBN0029:Enabled|} { get; set; } = true; }",
            "[ProtoContract] public class Foo { [ProtoMember(1), NullWrappedValue] public bool? Enabled { get; set; } }")]
        // what followed the `;` stays where it was
        [InlineData(
            "[ProtoContract] public class Foo { [ProtoMember(1)] public int? {|PBN0029:Timeout|} { get; set; } = 30; // seconds\n}",
            "[ProtoContract] public class Foo { [ProtoMember(1)] public int? Timeout { get; set; } // seconds\n}")]
        // ...and so does a comment before the `=`
        [InlineData(
            "[ProtoContract] public class Foo { [ProtoMember(1)] public int? {|PBN0029:Timeout|} /* seconds */ = 30; }",
            "[ProtoContract] public class Foo { [ProtoMember(1)] public int? Timeout /* seconds */; }")]
        [InlineData(
            "[ProtoContract] public class Foo { [ProtoMember(1)] public int? {|PBN0029:Timeout|} { get; set; } /* seconds */ = 30; }",
            "[ProtoContract] public class Foo { [ProtoMember(1)] public int? Timeout { get; set; } /* seconds */ }")]
        // a declared default stops its own value being written, so it goes too - or it would come back null
        [InlineData(
            "[ProtoContract] public class Foo { [ProtoMember(1), DefaultValue(30)] public int? {|PBN0029:Timeout|} { get; set; } = 30; }",
            "[ProtoContract] public class Foo { [ProtoMember(1)] public int? Timeout { get; set; } }")]
        [InlineData(
            "[ProtoContract] public class Foo { [ProtoMember(1)][DefaultValue(30)] public int? {|PBN0029:Timeout|} = 30; }",
            "[ProtoContract] public class Foo { [ProtoMember(1)] public int? Timeout; }")]
        public Task RemovesInitializer(string source, string expected)
            => RunCodeFixTestAsync<DataContractAnalyzer>(Wrap(source), Wrap(expected),
                codeActionEquivalenceKey: NullableMemberInitializedCodeFixProvider.RemoveInitializerKey,
                standardExpectedDiagnostics: _standardExpectedDiagnostics);

        // a doc comment belongs to the first token there is, so it has to survive that token going
        [Theory]
        [InlineData("[DefaultValue(30)]\n    [ProtoMember(1)]\n    public int? {|PBN0029:Timeout|} { get; set; } = 30;",
            "[ProtoMember(1)]\n    public int? Timeout { get; set; }")]
        [InlineData("[ProtoMember(1)]\n    [DefaultValue(30)]\n    public int? {|PBN0029:Timeout|} { get; set; } = 30;",
            "[ProtoMember(1)]\n    public int? Timeout { get; set; }")]
        [InlineData("[DefaultValue(30), ProtoMember(1)]\n    public int? {|PBN0029:Timeout|} { get; set; } = 30;",
            "[ProtoMember(1)]\n    public int? Timeout { get; set; }")]
        [InlineData("[DefaultValue(30)]\n    [ProtoMember(1)]\n    public int? {|PBN0029:Timeout|} = 30;",
            "[ProtoMember(1)]\n    public int? Timeout;")]
        // and so does whatever is written above the next one
        [InlineData("[DefaultValue(30)]\n    // the number\n    [ProtoMember(1)]\n    public int? {|PBN0029:Timeout|} { get; set; } = 30;",
            "// the number\n    [ProtoMember(1)]\n    public int? Timeout { get; set; }")]
        [InlineData("[ProtoMember(1)]\n    [DefaultValue(30)]\n    // the type\n    public int? {|PBN0029:Timeout|} { get; set; } = 30;",
            "[ProtoMember(1)]\n    // the type\n    public int? Timeout { get; set; }")]
        public Task KeepsTheDocComment(string member, string expected)
        {
            const string Before = "[ProtoContract] public class Foo\n{\n    #region Limits\n    /// <summary>Seconds.</summary>\n    ", After = "\n    #endregion\n}";
            // the line endings the formatter writes, so that they are not what differs
            return RunCodeFixTestAsync<DataContractAnalyzer>(Wrap((Before + member + After).Replace("\n", "\r\n")), Wrap((Before + expected + After).Replace("\n", "\r\n")),
                codeActionEquivalenceKey: NullableMemberInitializedCodeFixProvider.RemoveInitializerKey,
                standardExpectedDiagnostics: _standardExpectedDiagnostics);
        }

        // a callback that resets the member is there to keep the initializer, so that is what the fix does
        [Theory]
        [InlineData("[ProtoMember(1), DefaultValue(30)]\n    public int? {|PBN0029:Timeout|} { get; set; } = 30;",
            "[ProtoMember(1)]\n    public int? Timeout { get; set; } = 30;")]
        [InlineData("[DefaultValue(30)]\n    [ProtoMember(1)]\n    public int? {|PBN0029:Timeout|} = 30;",
            "[ProtoMember(1)]\n    public int? Timeout = 30;")]
        public Task RemovesOnlyTheDeclaredDefaultWhereACallbackResets(string member, string expected)
        {
            const string Before = "[ProtoContract] public class Foo\n{\n    /// <summary>Seconds.</summary>\n    ",
                After = "\n\n    [ProtoBeforeDeserialization] public void Reset() => Timeout = null;\n}";
            return RunCodeFixTestAsync<DataContractAnalyzer>(Wrap((Before + member + After).Replace("\n", "\r\n")), Wrap((Before + expected + After).Replace("\n", "\r\n")),
                codeActionEquivalenceKey: NullableMemberInitializedCodeFixProvider.RemoveDeclaredDefaultKey,
                standardExpectedDiagnostics: _standardExpectedDiagnostics);
        }

        // a declared default that is out of reach, on the property this one overrides: with the initializer
        // alone gone, its value would come back as null
        [Fact]
        public Task OffersNothingWithTheDeclaredDefaultElsewhere()
        {
            var source = Wrap(@"[ProtoContract, ProtoInclude(10, typeof(D))] public abstract class B { [ProtoMember(1), DefaultValue(30)] public virtual int? Timeout { get; set; } }
[ProtoContract] public class D : B { public override int? {|PBN0029:Timeout|} { get; set; } = 30; }");
            return RunCodeFixTestAsync<DataContractAnalyzer>(source, source,
                codeActionEquivalenceKey: NullableMemberInitializedCodeFixProvider.RemoveInitializerKey,
                standardExpectedDiagnostics: _standardExpectedDiagnostics);
        }
    }
}
