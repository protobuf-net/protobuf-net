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

        private string Generate(string schema)
        {
            var set = new FileDescriptorSet();
            Assert.True(set.Add("my.proto", source: new StringReader(schema)));
            set.Process();
            foreach (var error in set.GetErrors())
            {
                _log.WriteLine(error.ToString(true));
            }
            Assert.Empty(set.GetErrors());
            var code = CSharpCodeGenerator.Default.Generate(set).Single(x => x.Name == "my.cs").Text;
            _log.WriteLine(code);
            return code;
        }

        private static string MemberAttribute(string code, int fieldNumber)
            => code.Split('\n').Single(line => line.Contains($"ProtoBuf.ProtoMember({fieldNumber},") || line.Contains($"ProtoBuf.ProtoMember({fieldNumber})")).Trim();

        [Theory]
        [InlineData(1)] // singular
        [InlineData(5)] // oneof member
        public void SingularBytesOverwrite(int fieldNumber)
            => Assert.Contains("OverwriteList = true", MemberAttribute(Generate(Schema), fieldNumber));

        [Theory]
        [InlineData(2)] // repeated: OverwriteList would mean "clear the list"
        [InlineData(3)] // map
        [InlineData(4)] // BytesValue wrapper is a message, null-wrapped
        [InlineData(6)] // string: already last-wins
        [InlineData(7)]
        public void OtherMembersAreUnchanged(int fieldNumber)
            => Assert.DoesNotContain("OverwriteList", MemberAttribute(Generate(Schema), fieldNumber));

        [Fact]
        public void Proto2BytesOverwrite()
        {
            var code = Generate(Proto2Schema);
            Assert.Contains("IsRequired = true, OverwriteList = true", MemberAttribute(code, 1));
            Assert.Contains("OverwriteList = true", MemberAttribute(code, 2));
        }
    }
}
