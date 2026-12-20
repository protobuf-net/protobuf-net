using Microsoft.CodeAnalysis;
using ProtoBuf.BuildTools.Analyzers;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace BuildToolsUnitTests
{
    // PBN0027: a bytes member appends repeated occurrences unless OverwriteList says otherwise
    public partial class ProtobufFieldAnalyzerTests
    {
        private async Task<string[]> BytesAppendMembers(string body)
        {
            var diagnostics = await AnalyzeAsync($@"
                using ProtoBuf;
                using System;
                using System.Collections.Generic;

                {body}
            ");
            var diags = diagnostics.Where(x => x.Descriptor == DataContractAnalyzer.BytesAppendByDefault).ToArray();
            Assert.All(diags, diag => Assert.Equal(DiagnosticSeverity.Warning, diag.Severity));
            return diags.Select(diag => diag.GetMessage().Split('\'')[1]).OrderBy(x => x).ToArray();
        }

        [Theory]
        [InlineData("byte[]")]
        [InlineData("Memory<byte>")]
        [InlineData("ReadOnlyMemory<byte>")]
        [InlineData("ArraySegment<byte>")]
        public async Task ReportsBytesWithoutOverwriteList(string type)
        {
            var members = await BytesAppendMembers($@"
                [ProtoContract]
                public class Foo {{
                    [ProtoMember(1)] public {type} Field;
                    [ProtoMember(2)] public {type} Property {{ get; set; }}
                    [ProtoMember(3, OverwriteList = true)] public {type} Last {{ get; set; }}
                    [ProtoMember(4, OverwriteList = false)] public {type} Appends {{ get; set; }}
                }}");
            Assert.Equal(new[] { "Field", "Property" }, members);
        }

        [Fact]
        public async Task IgnoresNonBytesMembers()
        {
            var members = await BytesAppendMembers(@"
                [ProtoContract]
                public class Foo {
                    [ProtoMember(1)] public string Text { get; set; }
                    [ProtoMember(2)] public int[] Numbers { get; set; }
                    [ProtoMember(3)] public List<byte> ByteList { get; set; }
                    [ProtoMember(4)] public List<byte[]> Blobs { get; set; }
                    [ProtoMember(5)] public byte[,] Grid { get; set; }
                    [ProtoMember(6)] public sbyte[] Signed { get; set; }
                }");
            Assert.Empty(members);
        }

        [Fact]
        public async Task ReportsPartialMember()
        {
            var members = await BytesAppendMembers(@"
                [ProtoContract]
                [ProtoPartialMember(1, nameof(Plain))]
                [ProtoPartialMember(2, nameof(Stated), OverwriteList = true)]
                public partial class Foo {
                    public byte[] Plain { get; set; }
                    public byte[] Stated { get; set; }
                }");
            Assert.Equal(new[] { "Plain" }, members);
        }
    }
}
