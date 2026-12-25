using ProtoBuf.Meta;
using System;
using System.Collections.Generic;
using System.IO;
using Xunit;

namespace ProtoBuf.Test.Issues
{
    /// <summary>
    /// #990 (and #1147): a nullable map key or value that was present but zero was not written, so a
    /// value came back as null and a key could not be read at all.
    /// </summary>
    /// <remarks>The unwrapped "zero" bytes are those that 3.1.25, the last unaffected release, wrote.</remarks>
    public class Issue990
    {
        public enum Mode { Runtime, AutoCompile, CompileInPlace, Compile }

        public static TheoryData<Mode> Modes => new() { Mode.Runtime, Mode.AutoCompile, Mode.CompileInPlace, Mode.Compile };

        public enum Shade { None = 0, Light = 1 }

        public interface IHasMap<TKey, TValue> { Dictionary<TKey, TValue> Map { get; set; } }

        [ProtoContract] public class Plain<TKey, TValue> : IHasMap<TKey, TValue> { [ProtoMember(1)] public Dictionary<TKey, TValue> Map { get; set; } }
        [ProtoContract] public class Wrapped<TKey, TValue> : IHasMap<TKey, TValue> { [ProtoMember(1), NullWrappedValue] public Dictionary<TKey, TValue> Map { get; set; } }
        [ProtoContract] public class WrappedGroup<TKey, TValue> : IHasMap<TKey, TValue> { [ProtoMember(1), NullWrappedValue(AsGroup = true)] public Dictionary<TKey, TValue> Map { get; set; } }

        [Theory, MemberData(nameof(Modes))]
        public void NullableZeroValueIsWritten(Mode mode)
        {
            CheckValue<int?>(mode, 0, "0A-04-08-01-10-00");
            CheckValue<uint?>(mode, 0, "0A-04-08-01-10-00");
            CheckValue<short?>(mode, 0, "0A-04-08-01-10-00");
            CheckValue<ushort?>(mode, 0, "0A-04-08-01-10-00");
            CheckValue<long?>(mode, 0, "0A-04-08-01-10-00");
            CheckValue<ulong?>(mode, 0, "0A-04-08-01-10-00");
            CheckValue<sbyte?>(mode, 0, "0A-04-08-01-10-00");
            CheckValue<byte?>(mode, 0, "0A-04-08-01-10-00");
            CheckValue<char?>(mode, '\0', "0A-04-08-01-10-00");
            CheckValue<bool?>(mode, false, "0A-04-08-01-10-00");
            CheckValue<float?>(mode, 0, "0A-07-08-01-15-00-00-00-00");
            CheckValue<double?>(mode, 0, "0A-0B-08-01-11-00-00-00-00-00-00-00-00");
        }

        [Theory, MemberData(nameof(Modes))]
        public void NullableZeroValueIsWritten_NewerTypes(Mode mode)
        {
            // 3.1.25 had no serializer for these, so there is no earlier form to match
            CheckValue<IntPtr?>(mode, IntPtr.Zero, "0A-04-08-01-10-00");
            CheckValue<UIntPtr?>(mode, UIntPtr.Zero, "0A-04-08-01-10-00");
#if NET6_0_OR_GREATER
            CheckValue<DateOnly?>(mode, DateOnly.MinValue, "0A-04-08-01-10-00");
            CheckValue<TimeOnly?>(mode, TimeOnly.MinValue, "0A-04-08-01-10-00");
#endif
        }

        [Theory, MemberData(nameof(Modes))]
        public void NullableZeroKeyIsWritten(Mode mode)
        {
            Check<Plain<int?, int>, int?, int>(mode, 0, 1, "0A-04-08-00-10-01");
            Check<Plain<bool?, int>, bool?, int>(mode, false, 1, "0A-04-08-00-10-01");
        }

        [Theory, MemberData(nameof(Modes))]
        public void NullWrappedZeroValueIsNotNull(Mode mode)
        {
            // as for wrappers.proto: the wrapper says that there is a value, and a zero inside it is implicit
            Check<Wrapped<int, int?>, int, int?>(mode, 1, 0, "0A-04-08-01-12-00");
            Check<Wrapped<int, double?>, int, double?>(mode, 1, 0, "0A-04-08-01-12-00");
            Check<WrappedGroup<int, int?>, int, int?>(mode, 1, 0, "0A-04-08-01-13-14");

            Check<Wrapped<int, int?>, int, int?>(mode, 1, 5, "0A-06-08-01-12-02-08-05");
            Check<WrappedGroup<int, int?>, int, int?>(mode, 1, 5, "0A-06-08-01-13-08-05-14");
            Check<Wrapped<int, int?>, int, int?>(mode, 1, null, "0A-02-08-01");
            Check<WrappedGroup<int, int?>, int, int?>(mode, 1, null, "0A-02-08-01");
        }

        [Theory, MemberData(nameof(Modes))]
        public void OtherValuesAreUnchanged(Mode mode)
        {
            // null is still omitted
            CheckValue<int?>(mode, null, "0A-02-08-01");
            CheckValue<bool?>(mode, null, "0A-02-08-01");
            CheckValue<double?>(mode, null, "0A-02-08-01");
            CheckValue<Shade?>(mode, null, "0A-02-08-01");

            CheckValue<int?>(mode, 5, "0A-04-08-01-10-05");
            CheckValue<bool?>(mode, true, "0A-04-08-01-10-01");

            // a non-nullable zero is still implicit, for keys as well as values
            CheckValue<int>(mode, 0, "0A-02-08-01");
            CheckValue<bool>(mode, false, "0A-02-08-01");
            CheckValue<double>(mode, 0, "0A-02-08-01");
            Check<Plain<int, int>, int, int>(mode, 0, 0, "0A-00");

            // these were always written
            CheckValue<Shade?>(mode, Shade.None, "0A-04-08-01-10-00");
            CheckValue<Shade>(mode, Shade.None, "0A-04-08-01-10-00");
            CheckValue<decimal?>(mode, 0, "0A-04-08-01-12-00");
            CheckValue<string>(mode, "", "0A-04-08-01-12-00");
        }

        private static void CheckValue<TValue>(Mode mode, TValue value, string expected)
            => Check<Plain<int, TValue>, int, TValue>(mode, 1, value, expected);

        private static void Check<T, TKey, TValue>(Mode mode, TKey key, TValue value, string expected)
            where T : class, IHasMap<TKey, TValue>, new()
        {
            var model = CreateModel<T>(mode);
            using var ms = new MemoryStream();
            model.Serialize(ms, new T { Map = new Dictionary<TKey, TValue> { { key, value } } });
            Assert.Equal(expected, BitConverter.ToString(ms.ToArray()));

            ms.Position = 0;
            var pair = Assert.Single(model.Deserialize<T>(ms).Map);
            Assert.Equal(key, pair.Key);
            Assert.Equal(value, pair.Value);
        }

        private static TypeModel CreateModel<T>(Mode mode)
        {
            var model = RuntimeTypeModel.Create();
            model.AutoCompile = mode == Mode.AutoCompile;
            model.Add(typeof(T), true);
            model.Add(typeof(Shade), true);
            if (mode == Mode.CompileInPlace) model.CompileInPlace();
            return mode == Mode.Compile ? model.Compile() : model;
        }
    }
}
