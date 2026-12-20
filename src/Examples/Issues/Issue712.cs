using System.Collections.Generic;
using System.IO;
using System.Linq;
using Google.Protobuf.Reflection;
using ProtoBuf.Reflection;
using Xunit;

namespace ProtoBuf.Issues
{
    public class Issue712
    {
        [Fact]
        public void NestedServiceMessagesKeepTheirQualifiedNames()
        {
            const string mainProtoText = @"syntax = ""proto3"";
package MainPackage;

import ""other.proto"";

message SomePayload { int32 value = 1; }

message GetOne {
    message Request { int32 id = 1; }
    message Response { SomePayload data = 1; }
}

service Service {
    rpc GetOne(GetOne.Request) returns (GetOne.Response) {}
    rpc GetOther(OtherPackage.Outer.Request) returns (OtherPackage.Outer.Response) {}
}
";
            const string otherProtoText = @"syntax = ""proto3"";
package OtherPackage;

message Outer {
    message Request { }
    message Response { }
}
";

            var set = new FileDescriptorSet();
            set.Add("main.proto", source: new StringReader(mainProtoText));
            set.Add("other.proto", source: new StringReader(otherProtoText));
            set.Process();
            Assert.Empty(set.GetErrors());

            var code = CSharpCodeGenerator.Default
                .Generate(set, options: new Dictionary<string, string> { ["services"] = "true" })
                .Single(x => x.Name == "main.cs").Text;

            Assert.Contains("global::System.Threading.Tasks.ValueTask<GetOne.Response> GetOneAsync(GetOne.Request value,", code);
            Assert.Contains("global::System.Threading.Tasks.ValueTask<global::OtherPackage.Outer.Response> GetOtherAsync(global::OtherPackage.Outer.Request value,", code);
        }
    }
}
