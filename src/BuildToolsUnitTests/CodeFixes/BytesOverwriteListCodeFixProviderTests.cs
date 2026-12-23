using BuildToolsUnitTests.CodeFixes.Abstractions;
using Microsoft.CodeAnalysis.Testing;
using ProtoBuf.BuildTools.Analyzers;
using ProtoBuf.CodeFixes;
using System.Threading.Tasks;
using Xunit;

namespace BuildToolsUnitTests.CodeFixes
{
    public class BytesOverwriteListCodeFixProviderTests : CodeFixProviderTestsBase<BytesOverwriteListCodeFixProvider>
    {
        private readonly DiagnosticResult[] _standardExpectedDiagnostics = new[] {
            new DiagnosticResult(DataContractAnalyzer.MissingCompatibilityLevel)
        };

        [Theory]
        [InlineData("byte[]")]
        [InlineData("Memory<byte>")]
        [InlineData("ReadOnlyMemory<byte>")]
        [InlineData("ArraySegment<byte>")]
        public async Task AddsOverwriteList(string type)
        {
            var sourceCode = $@"
using ProtoBuf;
using System;

[ProtoContract]
public class Foo
{{
    [ProtoMember(1)]
    public {type} Bar {{ get; set; }}
}}";

            var expectedCode = $@"
using ProtoBuf;
using System;

[ProtoContract]
public class Foo
{{
    [ProtoMember(1, OverwriteList = true)]
    public {type} Bar {{ get; set; }}
}}";

            var diagnosticResult = new DiagnosticResult(DataContractAnalyzer.BytesAppendByDefault)
                .WithSpan(8, 6, 8, 20)
                .WithArguments("Bar");

            await RunCodeFixTestAsync<DataContractAnalyzer>(
                sourceCode,
                expectedCode,
                diagnosticResult,
                standardExpectedDiagnostics: _standardExpectedDiagnostics);
        }
    }
}
