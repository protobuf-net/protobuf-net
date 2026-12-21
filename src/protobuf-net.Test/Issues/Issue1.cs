using ProtoBuf.Meta;
using System;
using System.IO;
using Xunit;

namespace ProtoBuf.Test.Issues
{
    // field numbers are 29 bits on the wire; a larger one was accepted when the model was built and
    // then either failed to read back or, worse, read back as a different field without complaint
    public class Issue1
    {
        private const int Max = 536870911;

        [Theory]
        [InlineData(Max + 1)]
        [InlineData(int.MaxValue)]
        [InlineData(0)]
        [InlineData(-1)]
        public void AddSubTypeRejectsOutOfRangeFieldNumber(int fieldNumber)
        {
            var model = RuntimeTypeModel.Create();
            var meta = model.Add(typeof(Base), false);
            var ex = Assert.Throws<ArgumentOutOfRangeException>(() => meta.AddSubType(fieldNumber, typeof(Derived)));
            Assert.Equal("fieldNumber", ex.ParamName);
        }

        [Theory]
        [InlineData(Max + 1)]
        [InlineData(int.MaxValue)]
        public void AddFieldRejectsOutOfRangeFieldNumber(int fieldNumber)
        {
            var model = RuntimeTypeModel.Create();
            var meta = model.Add(typeof(Plain), false);
            Assert.Throws<ArgumentOutOfRangeException>(() => meta.AddField(fieldNumber, nameof(Plain.X)));
        }

        [Fact]
        public void ProtoIncludeOutOfRangeIsRejected()
        {
            var model = RuntimeTypeModel.Create();
            Assert.Throws<ArgumentOutOfRangeException>(() =>
            {
                model.Add(typeof(BadIncludeBase), true);
                model.CompileInPlace();
            });
        }

        [Fact]
        public void ProtoMemberOutOfRangeIsRejected()
        {
            var model = RuntimeTypeModel.Create();
            Assert.Throws<ArgumentOutOfRangeException>(() =>
            {
                model.Add(typeof(BadMember), true);
                model.CompileInPlace();
            });
        }

        [Fact]
        public void FieldNumberSetterRejectsOutOfRange()
        {
            var model = RuntimeTypeModel.Create();
            var member = model.Add(typeof(Plain), false).AddField(1, nameof(Plain.X));
            Assert.Throws<ArgumentOutOfRangeException>(() => { member.FieldNumber = Max + 1; });
        }

        [Fact]
        public void MaximumFieldNumberStillRoundTrips()
        {
            var model = RuntimeTypeModel.Create();
            model.Add(typeof(Base), false).AddField(1, nameof(Base.X));
            model.Add(typeof(Derived), false).AddField(Max, nameof(Derived.Y));
            model[typeof(Base)].AddSubType(Max, typeof(Derived));

            var ms = new MemoryStream();
            model.Serialize(ms, new Derived { X = 1, Y = 2 });
            ms.Position = 0;
            var clone = Assert.IsType<Derived>(model.Deserialize<Base>(ms));
            Assert.Equal(1, clone.X);
            Assert.Equal(2, clone.Y);
        }

        public class Base { public int X { get; set; } }
        public class Derived : Base { public int Y { get; set; } }
        public class Plain { public int X { get; set; } }

        [ProtoContract, ProtoInclude(Max + 1, typeof(BadIncludeDerived))]
        public class BadIncludeBase { [ProtoMember(1)] public int X { get; set; } }
        [ProtoContract]
        public class BadIncludeDerived : BadIncludeBase { [ProtoMember(1)] public int Y { get; set; } }

        [ProtoContract]
        public class BadMember { [ProtoMember(Max + 1)] public int X { get; set; } }
    }
}
