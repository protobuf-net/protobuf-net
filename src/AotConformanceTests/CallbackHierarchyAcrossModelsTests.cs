using ProtoBuf.Meta;
using System;
using System.IO;
using System.Reflection;
using Xunit;

namespace ProtoBuf.AotConformance
{
    /// <summary>
    /// Serialization callbacks on a <c>[ProtoInclude]</c> hierarchy (#1411), across all three
    /// models - generated, reflection and compiled. <see cref="CallbackHierarchyTests"/> is the
    /// same fix arrived at independently on this branch (gap B46); the two overlap deliberately.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The generated model fired <b>none of them</b>: <c>WriteSubType</c>/<c>ReadSubType</c> never
    /// emitted a callback, so a root's <c>[ProtoAfterDeserialization]</c> validation ran under
    /// <c>RuntimeTypeModel</c> and was skipped by the generated model.
    /// </para>
    /// <para>
    /// <b>The rule is ref-emit's, and the obvious guess is wrong.</b> Members work per layer - each
    /// layer writes its own - but callbacks do not: <c>RuntimeTypeModel</c> fires the <b>root's</b>
    /// and nothing else, whatever the runtime type and whatever declared type it is serialized as.
    /// Hence <c>HookedDerived</c> carries callbacks that must never appear.
    /// </para>
    /// <para>
    /// None of this is visible to the byte differential, since <c>Trace</c> is not a serialized
    /// member; these tests compare the traces directly.
    /// </para>
    /// </remarks>
    public class CallbackHierarchyAcrossModelsTests
    {
        private static readonly Assembly Fixtures = typeof(CallbackHierarchyTests).Assembly;

        private static Type Fixture(string name)
            => Fixtures.GetType("AotFixtures.Callbacks." + name)!;

        private static TypeModel Generated() => (TypeModel)Activator.CreateInstance(
            Fixture("CallbacksModel"), nonPublic: true)!;

        private static TypeModel Reference(bool compile)
        {
            var model = RuntimeTypeModel.Create();
            model.AutoCompile = compile;
            foreach (var name in new[] { "HookedBase", "HookedHolder", "StandardBase", "Guarded" })
            {
                model.Add(Fixture(name), true);
            }
            if (compile) model.CompileInPlace();
            return model;
        }

        public static TheoryData<string> Models => new() { "generated", "reflection", "compiled" };

        private static TypeModel Model(string name) => name switch
        {
            "generated" => Generated(),
            "reflection" => Reference(compile: false),
            "compiled" => Reference(compile: true),
            _ => throw new ArgumentOutOfRangeException(nameof(name)),
        };

        private static object Create(string type, params (string Name, object Value)[] members)
        {
            var t = Fixture(type);
            var instance = Activator.CreateInstance(t)!;
            foreach (var (name, value) in members) t.GetProperty(name)!.SetValue(instance, value);
            return instance;
        }

        private static string TraceOf(object instance)
            => (string)instance.GetType().GetProperty("Trace")!.GetValue(instance)!;

        private static byte[] ToBytes(TypeModel model, object value)
        {
            using var ms = new MemoryStream();
            model.Serialize(ms, value);
            return ms.ToArray();
        }

        /// <summary>
        /// What one serialize leaves in a trace. A generated contract is measure-first, and fires its
        /// serialize callbacks in BOTH passes, on every backend - gap B17, by design and pinned
        /// elsewhere; the reference models write a stream in a single crawl. These callbacks take no
        /// context, so they cannot tell the passes apart, and the pair simply appears twice.
        /// </summary>
        private static string SerializeTrace(string model, string pair) => model == "generated" ? pair + pair : pair;

        private static object FromBytes(TypeModel model, byte[] payload, string asType)
            => model.Deserialize(new MemoryStream(payload), null, Fixture(asType))!;

        [Theory, MemberData(nameof(Models))]
        public void SerializeFiresTheRootsCallbacksAndNotTheDerivedLayers(string model)
        {
            var value = Create("HookedDerived", ("Value", 11), ("Extra", 12));
            ToBytes(Model(model), value);

            Assert.Equal(SerializeTrace(model, "base-bs;base-as;"), TraceOf(value));
        }

        [Theory, MemberData(nameof(Models))]
        public void DeserializeFiresTheRootsCallbacksAndNotTheDerivedLayers(string model)
        {
            var payload = ToBytes(Generated(), Create("HookedDerived", ("Value", 11), ("Extra", 12)));

            var read = FromBytes(Model(model), payload, "HookedBase");

            Assert.Equal("AotFixtures.Callbacks.HookedDerived", read.GetType().FullName);
            Assert.Equal("base-bd;base-ad;", TraceOf(read));
        }

        [Theory, MemberData(nameof(Models))]
        public void DeserializingTheRootItselfFiresItsCallbacks(string model)
        {
            var payload = ToBytes(Generated(), Create("HookedBase", ("Value", 10)));

            var read = FromBytes(Model(model), payload, "HookedBase");

            Assert.Equal("AotFixtures.Callbacks.HookedBase", read.GetType().FullName);
            Assert.Equal("base-bd;base-ad;", TraceOf(read));
        }

        [Theory, MemberData(nameof(Models))]
        public void ANestedHierarchyFiresTheRootsCallbacks(string model)
        {
            var inner = Create("HookedDerived", ("Value", 13), ("Extra", 14));
            var holder = Create("HookedHolder", ("Inner", inner));
            var payload = ToBytes(Model(model), holder);
            Assert.Contains("base-bs;", TraceOf(inner));
            Assert.Contains("base-as;", TraceOf(inner));
            Assert.DoesNotContain("derived-", TraceOf(inner));

            var read = FromBytes(Model(model), payload, "HookedHolder");
            var readInner = read.GetType().GetProperty("Inner")!.GetValue(read)!;
            Assert.Equal("base-bd;base-ad;", TraceOf(readInner));
        }

        [Theory, MemberData(nameof(Models))]
        public void TheStreamingContextFamilyFiresOnAHierarchy(string model)
        {
            // the route that threads a StreamingContext through the OnBeforeDeserialize lambda
            var value = Create("StandardDerived", ("Value", 16), ("Extra", 17));
            var payload = ToBytes(Model(model), value);
            Assert.Equal(SerializeTrace(model, "base-os;base-od;"), TraceOf(value));

            var read = FromBytes(Model(model), payload, "StandardBase");
            Assert.Equal("AotFixtures.Callbacks.StandardDerived", read.GetType().FullName);
            Assert.Equal("base-ds;base-dd;", TraceOf(read));
        }

        [Theory, MemberData(nameof(Models))]
        public void MergingIntoAnExistingInstanceFiresTheBeforeHookImmediately(string model)
        {
            // SubTypeState runs a pending before-hook at once when the instance already exists
            var payload = ToBytes(Generated(), Create("HookedDerived", ("Value", 11), ("Extra", 12)));
            var existing = Create("HookedDerived", ("Value", 1), ("Extra", 2));

            var read = Model(model).Deserialize(new MemoryStream(payload), existing, Fixture("HookedBase"))!;

            Assert.Same(existing, read);
            Assert.Equal("base-bd;base-ad;", TraceOf(read));
        }

        // 08 FF..01 is field 1 = -1; 52 00 is an empty sub-type marker at field 10 naming GuardedDerived
        private static readonly byte[] NegativeRoot = Convert.FromHexString("08FFFFFFFFFFFFFFFFFF01");
        private static readonly byte[] NegativeDerived = Convert.FromHexString("08FFFFFFFFFFFFFFFFFF015200");

        [Theory, MemberData(nameof(Models))]
        public void ARootValidationCallbackRejectsAnInvalidRootPayload(string model)
            => AssertRejected(() => FromBytes(Model(model), NegativeRoot, "Guarded"));

        [Theory, MemberData(nameof(Models))]
        public void ARootValidationCallbackRejectsAnInvalidDerivedPayload(string model)
            => AssertRejected(() => FromBytes(Model(model), NegativeDerived, "Guarded"));

        [Theory, MemberData(nameof(Models))]
        public void ARootValidationCallbackRejectsWhenReadAsTheDerivedType(string model)
            => AssertRejected(() => FromBytes(Model(model), NegativeDerived, "GuardedDerived"));

        private static void AssertRejected(Action read)
        {
            var ex = Record.Exception(read);
            Assert.NotNull(ex);
            while (ex!.InnerException is not null) ex = ex.InnerException;
            Assert.IsType<InvalidDataException>(ex);
        }

        [Theory, MemberData(nameof(Models))]
        public void TheDerivedPayloadShapeReallyNamesTheDerivedType(string model)
        {
            // the rejection tests above are only meaningful if that payload shape materialises the
            // sub-type: the same bytes with a valid value (08 01) must come back as GuardedDerived
            var read = FromBytes(Model(model), Convert.FromHexString("08015200"), "Guarded");
            Assert.Equal("AotFixtures.Callbacks.GuardedDerived", read.GetType().FullName);
        }
    }
}
