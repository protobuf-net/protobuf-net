using System.Linq;
using System.Net;
using Xunit;
using ProtoBuf;
using ProtoBuf.Meta;

namespace Examples.Issues
{
    
    public class SO9144967
    {
        [ProtoContract]
        public class HasBlobs
        {
            // v4: an unstated OverwriteList replaces, as .proto does; OverwriteList = false appends
            [ProtoMember(1, OverwriteList = false)]
            public byte[] Foo { get; set; }
            [ProtoMember(2, OverwriteList = true)]
            public byte[] Bar{ get; set; }
            [ProtoMember(3)]
            public byte[] Baz { get; set; }

            public HasBlobs()
            {
                Foo = new byte[] { 1, 2, 3};
                Bar = new byte[] { 4, 5, 6 };
                Baz = new byte[] { 7, 8, 9 };
            }
        }

        
        [Fact]
        public void Execute()
        {
            var obj = new HasBlobs {Foo = new byte[] {7, 8}, Bar = new byte[] {8, 9}, Baz = new byte[] {9, 10}};

            var model = RuntimeTypeModel.Create();
            model.AutoCompile = false;


            var clone = (HasBlobs)model.DeepClone(obj);
            Assert.True(clone.Foo.SequenceEqual(new byte[] { 1, 2, 3, 7, 8}), "Runtime Foo");
            Assert.True(clone.Bar.SequenceEqual(new byte[] { 8, 9 }), "Runtime Bar");
            Assert.True(clone.Baz.SequenceEqual(new byte[] { 9, 10 }), "Runtime Baz");
            model.CompileInPlace();
            clone = (HasBlobs)model.DeepClone(obj);
            Assert.True(clone.Foo.SequenceEqual(new byte[] { 1, 2, 3, 7, 8 }), "CompileInPlace Foo");
            Assert.True(clone.Bar.SequenceEqual(new byte[] { 8, 9 }), "CompileInPlace Bar");
            Assert.True(clone.Baz.SequenceEqual(new byte[] { 9, 10 }), "CompileInPlace Baz");
            clone = (HasBlobs)model.Compile().DeepClone(obj);
            Assert.True(clone.Foo.SequenceEqual(new byte[] { 1, 2, 3, 7, 8 }), "Compile Foo");
            Assert.True(clone.Bar.SequenceEqual(new byte[] { 8, 9 }), "Compile Bar");
            Assert.True(clone.Baz.SequenceEqual(new byte[] { 9, 10 }), "Compile Baz");
        }
}
}
