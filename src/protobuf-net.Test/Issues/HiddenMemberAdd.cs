using System;
using System.IO;
using ProtoBuf.Meta;
using Xunit;

namespace ProtoBuf.Test.Issues
{
    /// <summary>
    /// <c>MetaType.Add(fieldNumber, memberName)</c> on a type whose member hides an inherited one of the same name
    /// (<c>new</c>) used to throw "Unable to determine member", because reflection reports both. The member declared
    /// closest to the type is the one meant, as it is for the compiler. See https://github.com/protobuf-net/protobuf-net/pull/753
    /// </summary>
    public class HiddenMemberAdd
    {
        public class BaseWithProperty { public int Prop { get; set; } }
        public class HidesWithSetter : BaseWithProperty { public new string Prop { get; set; } }

        public class HidesGetOnly : BaseWithProperty
        {
            public HidesGetOnly() { }
            public HidesGetOnly(string prop) => Prop = prop;
            public new string Prop { get; }
        }

        public class BaseWithField { public int Field; }
        public class HidesField : BaseWithField { public new string Field; }

        public class BaseWithInternal { internal int Prop => 0; }
        public class HidesInternal : BaseWithInternal { public new string Prop { get; set; } }

        private static readonly byte[] Expected = { 0x0A, 0x03, (byte)'a', (byte)'b', (byte)'c' };

        private static T RoundTrip<T>(string memberName, T value)
        {
            var model = RuntimeTypeModel.Create();
            var member = model[typeof(T)].Add(1, memberName)[1];
            Assert.Equal(typeof(string), member.MemberType);

            using var ms = new MemoryStream();
            model.Serialize(ms, value);
            Assert.Equal(Expected, ms.ToArray());
            ms.Position = 0;
            return model.Deserialize<T>(ms);
        }

        [Fact]
        public void HiddenPropertyWithSetter()
        {
            var obj = new HidesWithSetter { Prop = "abc" };
            ((BaseWithProperty)obj).Prop = 42;
            var clone = RoundTrip(nameof(HidesWithSetter.Prop), obj);
            Assert.Equal("abc", clone.Prop);
            Assert.Equal(0, ((BaseWithProperty)clone).Prop);
        }

        [Fact]
        public void HiddenGetOnlyProperty()
        {
            var obj = new HidesGetOnly("abc");
            ((BaseWithProperty)obj).Prop = 42;
            var clone = RoundTrip(nameof(HidesGetOnly.Prop), obj);
            Assert.Equal("abc", clone.Prop);
            Assert.Equal(0, ((BaseWithProperty)clone).Prop);
        }

        [Fact]
        public void HiddenField()
        {
            var obj = new HidesField { Field = "abc" };
            ((BaseWithField)obj).Field = 42;
            var clone = RoundTrip(nameof(HidesField.Field), obj);
            Assert.Equal("abc", clone.Field);
            Assert.Equal(0, ((BaseWithField)clone).Field);
        }

        [Fact]
        public void HiddenNonPublicBaseMember()
        {
            var clone = RoundTrip(nameof(HidesInternal.Prop), new HidesInternal { Prop = "abc" });
            Assert.Equal("abc", clone.Prop);
        }
    }
}
