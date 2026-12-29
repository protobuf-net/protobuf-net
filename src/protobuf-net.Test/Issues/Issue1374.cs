using ProtoBuf.Meta;
using Xunit;

namespace ProtoBuf.Test.Issues
{
    public class Issue1374
    {
        [ProtoContract]
        public class Envelope
        {
            [ProtoMember(1)]
            public CustomScalarAllocator.MemoryBlobish Payload { get; set; }
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void CustomScalarInAnotherNamespaceDoesNotChangePackage(bool wholeModel)
        {
            var model = RuntimeTypeModel.Create();
            model.Add<Envelope>();
            var schema = model.GetSchema(wholeModel ? null : typeof(Envelope), ProtoSyntax.Proto3);

            Assert.Equal(@"syntax = ""proto3"";
package ProtoBuf.Test.Issues;

message Envelope {
   bytes Payload = 1;
}
", schema, ignoreLineEndingDifferences: true);
        }
    }
}
