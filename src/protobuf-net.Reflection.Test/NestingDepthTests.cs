using Google.Protobuf.Reflection;
using ProtoBuf.Reflection;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Xunit;

namespace ProtoBuf
{
    /// <summary>
    /// The schema parser recurses once per '{' block. Deeply nested input must be refused with
    /// an error rather than overflowing the stack, which would end the whole process.
    /// </summary>
    public class NestingDepthTests
    {
        private const int Limit = 100; // ParserContext.MaxNestingDepth

        private static string NestedMessages(int depth, string after = "")
        {
            var sb = new StringBuilder("syntax = \"proto3\";\n");
            for (int i = 0; i < depth; i++) sb.Append("message M").Append(i).Append(" {");
            for (int i = 0; i < depth; i++) sb.Append('}');
            return sb.Append('\n').Append(after).ToString();
        }

        private static string NestedAggregate(int depth, bool asList = false)
        {
            // depth counts every '{' of the aggregate, including the outer one
            var sb = new StringBuilder("syntax = \"proto3\";\noption (x) = ");
            sb.Append(asList ? "{ a: [{" : "{");
            for (int i = 1; i < depth - (asList ? 1 : 0); i++) sb.Append(" a {");
            for (int i = 1; i < depth - (asList ? 1 : 0); i++) sb.Append('}');
            sb.Append(asList ? "}] }" : "}");
            return sb.Append(";\nmessage After {}\n").ToString();
        }

        private static (FileDescriptorSet set, Error[] errors) Parse(string schema, bool process = false)
        {
            FileDescriptorSet set = null;
            // a default-size worker thread, like a thread-pool thread in a server
            var thread = new Thread(() =>
            {
                set = new FileDescriptorSet();
                set.Add("nesting.proto", true, new StringReader(schema));
                if (process) set.Process();
            });
            thread.Start();
            thread.Join();
            return (set, set.GetErrors());
        }

        private static bool IsDepthError(Error e) => e.IsError && e.Message.Contains("maximum nesting depth");

        private static string DottedOptionPath(int parts)
        {
            // a self-referencing message lets an option path grow without any '{'; the
            // name parts are `(x)`, then `parts - 2` times `r`, then `v`
            var sb = new StringBuilder("syntax = \"proto2\";\nimport \"google/protobuf/descriptor.proto\";\n");
            sb.Append("message R { optional R r = 1; optional int32 v = 2; }\n");
            sb.Append("extend google.protobuf.FileOptions { optional R x = 50000; }\n");
            sb.Append("option (x)");
            for (int i = 2; i < parts; i++) sb.Append(".r");
            return sb.Append(".v = 1;\n").ToString();
        }

        private static bool IsPathError(Error e) => e.IsError && e.Message.Contains("option name path");

        [Fact]
        public void DottedOptionPathAtTheLimitStillResolves()
        {
            var (_, errors) = Parse(DottedOptionPath(2 * Limit), process: true);
            Assert.Empty(errors);
        }

        [Fact]
        public void DottedOptionPathOneOverTheLimitReportsAnError()
        {
            var (_, errors) = Parse(DottedOptionPath(2 * Limit + 1), process: true);
            Assert.Single(errors, IsPathError);
        }

        [Fact]
        public void LongDottedOptionPathDoesNotOverflowTheStack()
        {
            var (_, errors) = Parse(DottedOptionPath(50_000), process: true);
            Assert.Single(errors, IsPathError);
        }

        [Fact]
        public void MessagesAtTheLimitStillParse()
        {
            var (set, errors) = Parse(NestedMessages(Limit), process: true);
            Assert.Empty(errors);
            var msg = set.Files[0].MessageTypes.Single();
            int depth = 1;
            while (msg.NestedTypes.Count == 1) { msg = msg.NestedTypes[0]; depth++; }
            Assert.Equal(Limit, depth);
        }

        [Fact]
        public void MessagesOneOverTheLimitReportAnError()
        {
            var (_, errors) = Parse(NestedMessages(Limit + 1));
            Assert.Single(errors, IsDepthError);
        }

        [Fact]
        public void DeeplyNestedMessagesDoNotOverflowTheStack()
        {
            var (set, errors) = Parse(NestedMessages(50_000, after: "message After {}"), process: true);
            Assert.Single(errors, IsDepthError);
            // parsing carries on after the refused block
            Assert.Contains(set.Files[0].MessageTypes, m => m.Name == "After");
        }

        [Fact]
        public void AggregateOptionAtTheLimitStillParses()
        {
            var (set, errors) = Parse(NestedAggregate(Limit));
            Assert.Empty(errors);
            Assert.Contains(set.Files[0].MessageTypes, m => m.Name == "After");
        }

        [Fact]
        public void DeeplyNestedAggregateOptionDoesNotOverflowTheStack()
        {
            var (set, errors) = Parse(NestedAggregate(50_000));
            Assert.Single(errors, IsDepthError);
            Assert.Contains(set.Files[0].MessageTypes, m => m.Name == "After");
        }

        [Fact]
        public void DeeplyNestedAggregateListOptionDoesNotOverflowTheStack()
        {
            var (set, errors) = Parse(NestedAggregate(50_000, asList: true));
            Assert.Single(errors, IsDepthError);
            Assert.Contains(set.Files[0].MessageTypes, m => m.Name == "After");
        }
    }
}
