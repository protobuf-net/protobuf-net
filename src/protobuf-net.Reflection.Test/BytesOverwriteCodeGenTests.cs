using Google.Protobuf.Reflection;
using System.IO;
using System.Linq;
using Xunit;

namespace ProtoBuf.Reflection.Test
{
    // A bytes field that occurs more than once in a payload takes the last value in .proto semantics
    // ("last one wins"), where protobuf-net's own default is to append. The generated DTO states
    // OverwriteList so that it reads the way the schema means, and so that a payload repeating the
    // field cannot cost quadratic time. OverwriteList means something else on a collection (clear
    // before reading), so it must not appear on a repeated or map member.
    public class BytesOverwriteCodeGenTests
    {
        private readonly ITestOutputHelper _log;

        public BytesOverwriteCodeGenTests(ITestOutputHelper log) => _log = log;

        const string Schema = @"
syntax = ""proto3"";
import ""google/protobuf/wrappers.proto"";
message Holder {
  bytes single = 1;
  repeated bytes many = 2;
  map<int32, bytes> keyed = 3;
  google.protobuf.BytesValue wrapped = 4;
  oneof choice {
    bytes picked = 5;
    string other = 6;
  }
  string text = 7;
}";

        const string Proto2Schema = @"
syntax = ""proto2"";
message Legacy {
  required bytes must = 1;
  optional bytes may = 2;
}";

        // the VB generator must agree: it was missed when the C# one first did this
        private static CodeGenerator GeneratorFor(bool vb) => vb ? VBCodeGenerator.Default : CSharpCodeGenerator.Default;
        private static string Overwrite(bool vb) => vb ? "OverwriteList := True" : "OverwriteList = true";

        private string Generate(string schema, bool vb = false)
        {
            var set = new FileDescriptorSet();
            Assert.True(set.Add("my.proto", source: new StringReader(schema)));
            set.Process();
            foreach (var error in set.GetErrors())
            {
                _log.WriteLine(error.ToString(true));
            }
            Assert.Empty(set.GetErrors());
            var code = GeneratorFor(vb).Generate(set).Single(x => x.Name == (vb ? "my.vb" : "my.cs")).Text;
            _log.WriteLine(code);
            return code;
        }

        private static string MemberAttribute(string code, int fieldNumber)
            => code.Split('\n').Single(line => line.Contains($"ProtoBuf.ProtoMember({fieldNumber},") || line.Contains($"ProtoBuf.ProtoMember({fieldNumber})")).Trim();

        [Theory]
        [InlineData(1, false)] // singular
        [InlineData(5, false)] // oneof member
        [InlineData(1, true)]
        [InlineData(5, true)]
        public void SingularBytesOverwrite(int fieldNumber, bool vb)
            => Assert.Contains(Overwrite(vb), MemberAttribute(Generate(Schema, vb), fieldNumber));

        [Theory]
        [InlineData(2, false)] // repeated: OverwriteList would mean "clear the list"
        [InlineData(3, false)] // map
        [InlineData(4, false)] // BytesValue wrapper is a message, null-wrapped
        [InlineData(6, false)] // string: already last-wins
        [InlineData(7, false)]
        [InlineData(2, true)]
        [InlineData(3, true)]
        [InlineData(4, true)]
        [InlineData(6, true)]
        [InlineData(7, true)]
        public void OtherMembersAreUnchanged(int fieldNumber, bool vb)
            => Assert.DoesNotContain("OverwriteList", MemberAttribute(Generate(Schema, vb), fieldNumber));

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Proto2BytesOverwrite(bool vb)
        {
            var code = Generate(Proto2Schema, vb);
            Assert.Contains(vb ? "IsRequired := True, OverwriteList := True" : "IsRequired = true, OverwriteList = true", MemberAttribute(code, 1));
            Assert.Contains(Overwrite(vb), MemberAttribute(code, 2));
        }
    }
}
