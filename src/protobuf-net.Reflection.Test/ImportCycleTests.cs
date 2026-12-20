using Google.Protobuf.Reflection;
using ProtoBuf.Reflection;
using System.IO;
using System.Linq;
using System.Threading;
using Xunit;

namespace ProtoBuf
{
    /// <summary>
    /// Type and extension lookups follow public imports from file to file. A cycle of public
    /// imports (or a file that imports itself) must end the lookup with the usual "not found"
    /// error rather than recursing until the stack overflows, which would end the whole process.
    /// </summary>
    public class ImportCycleTests
    {
        private const string Head = "syntax = \"proto2\";\n";

        private static Error[] Process(params (string name, string schema)[] files)
        {
            FileDescriptorSet set = null;
            // a default-size worker thread, like a thread-pool thread in a server
            var thread = new Thread(() =>
            {
                set = new FileDescriptorSet();
                foreach (var (name, schema) in files)
                {
                    set.Add(name, true, new StringReader(schema));
                }
                set.Process();
            });
            thread.Start();
            thread.Join();
            return set.GetErrors().Where(e => e.IsError).ToArray();
        }

        [Fact]
        public void PublicSelfImportWithUnknownTypeReportsAnError()
        {
            var errors = Process(
                ("a.proto", Head + "import public \"a.proto\";\nmessage M { optional Nope f = 1; }\n"));
            Assert.Contains(errors, e => e.Message.Contains("type not found: 'Nope'"));
        }

        [Fact]
        public void PublicImportCycleWithUnknownTypeReportsAnError()
        {
            var errors = Process(
                ("a.proto", Head + "import public \"b.proto\";\nmessage M { optional Nope f = 1; }\n"),
                ("b.proto", Head + "import public \"a.proto\";\nmessage B { optional int32 v = 1; }\n"));
            Assert.Contains(errors, e => e.Message.Contains("type not found: 'Nope'"));
        }

        [Fact]
        public void PublicSelfImportWithUnknownExtensionReportsAnError()
        {
            var errors = Process(
                ("a.proto", Head + "import public \"a.proto\";\noption (nope) = 1;\nmessage M { }\n"));
            Assert.Contains(errors, e => e.Message.Contains("unable to resolve custom option 'nope'"));
        }

        [Fact]
        public void TypeBehindAPublicImportCycleStillResolves()
        {
            // a -> b, and b <-> c import each other publicly; Target lives in c
            var errors = Process(
                ("a.proto", Head + "import \"b.proto\";\nmessage M { optional Target f = 1; }\n"),
                ("b.proto", Head + "import public \"c.proto\";\n"),
                ("c.proto", Head + "import public \"b.proto\";\nmessage Target { optional int32 v = 1; }\n"));
            Assert.DoesNotContain(errors, e => e.Message.Contains("type not found"));
        }

        [Fact]
        public void ExtensionBehindAPublicImportCycleStillResolves()
        {
            // a -> b -> c are all public imports (extension lookup only follows those), and c
            // imports b back; the extension lives in c
            var errors = Process(
                ("a.proto", Head + "import public \"b.proto\";\noption (flag) = 1;\nmessage M { }\n"),
                ("b.proto", Head + "import public \"c.proto\";\n"),
                ("c.proto", Head + "import \"google/protobuf/descriptor.proto\";\nimport public \"b.proto\";\n"
                    + "extend google.protobuf.FileOptions { optional int32 flag = 50001; }\n"));
            Assert.DoesNotContain(errors, e => e.Message.Contains("unable to resolve custom option"));
        }
    }
}
