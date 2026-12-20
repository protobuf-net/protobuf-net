using ProtoBuf;
using ProtoBuf.Meta;
using System.Runtime.Serialization;

namespace AotFixtures.Callbacks;

// The serialization callback families: protobuf-net's own [ProtoBeforeSerialization] etc, and the
// System.Runtime.Serialization [OnSerializing] family, which MetaType honours identically.
[ProtoContract]
public class Hooked
{
    [ProtoMember(1)] public int Value { get; set; }

    // not serialized; the callbacks are the only thing that sets it, so it is how the tests observe
    // that they ran at all
    public string Trace { get; set; } = "";

    [ProtoBeforeSerialization] public void BeforeSer() => Trace += "bs;";
    [ProtoAfterSerialization] public void AfterSer() => Trace += "as;";
    [ProtoBeforeDeserialization] public void BeforeDes() => Trace += "bd;";
    [ProtoAfterDeserialization] public void AfterDes() => Trace += "ad;";
}

// the System.Runtime.Serialization spelling, which takes a StreamingContext
[ProtoContract]
public class Standard
{
    [ProtoMember(1)] public int Value { get; set; }

    public string Trace { get; set; } = "";

    [OnSerializing] public void OnSer(StreamingContext context) => Trace += "os;";
    [OnSerialized] public void OnSerd(StreamingContext context) => Trace += "od;";
    [OnDeserializing] public void OnDes(StreamingContext context) => Trace += "ds;";
    [OnDeserialized] public void OnDesd(StreamingContext context) => Trace += "dd;";
}

// only some of them, which is the common case
[ProtoContract]
public class AfterOnly
{
    [ProtoMember(1)] public int Value { get; set; }
    public string Trace { get; set; } = "";

    [ProtoAfterDeserialization] public void AfterDes() => Trace += "ad;";
}

// On an inheritance hierarchy only the ROOT's callbacks fire, in both directions - ref-emit gates
// TypeSerializer.Callback on IsRootType. That is the opposite of how members work (each layer
// writes its own), so the derived layer carries callbacks of its own precisely so that "the root's
// run" can be told apart from "every layer's run": its must never appear in Trace.
//
// The derived layer deliberately declares no [ProtoBeforeDeserialization]: with one on two layers,
// RuntimeTypeModel itself throws ("Only one pending OnBeforeDeserialize callback is supported"),
// which is a limitation of the reference model rather than anything this fixture is about.
[ProtoContract]
[ProtoInclude(10, typeof(HookedDerived))]
public class HookedBase
{
    [ProtoMember(1)] public int Value { get; set; }

    public string Trace { get; set; } = "";

    [ProtoBeforeSerialization] public void BeforeSer() => Trace += "base-bs;";
    [ProtoAfterSerialization] public void AfterSer() => Trace += "base-as;";
    [ProtoBeforeDeserialization] public void BeforeDes() => Trace += "base-bd;";
    [ProtoAfterDeserialization] public void AfterDes() => Trace += "base-ad;";
}

[ProtoContract]
public class HookedDerived : HookedBase
{
    [ProtoMember(2)] public int Extra { get; set; }

    [ProtoBeforeSerialization] public void DerivedBeforeSer() => Trace += "derived-bs;";
    [ProtoAfterSerialization] public void DerivedAfterSer() => Trace += "derived-as;";
    [ProtoAfterDeserialization] public void DerivedAfterDes() => Trace += "derived-ad;";
}

// ...nested, so the hierarchy is reached as a member rather than only as the root of the payload
[ProtoContract]
public class HookedHolder
{
    [ProtoMember(1)] public HookedBase Inner { get; set; }
}

// the System.Runtime.Serialization spelling on a hierarchy, which is the route that has to thread
// a StreamingContext through the OnBeforeDeserialize lambda
[ProtoContract]
[ProtoInclude(10, typeof(StandardDerived))]
public class StandardBase
{
    [ProtoMember(1)] public int Value { get; set; }

    public string Trace { get; set; } = "";

    [OnSerializing] public void OnSer(StreamingContext context) => Trace += "base-os;";
    [OnSerialized] public void OnSerd(StreamingContext context) => Trace += "base-od;";
    [OnDeserializing] public void OnDes(StreamingContext context) => Trace += "base-ds;";
    [OnDeserialized] public void OnDesd(StreamingContext context) => Trace += "base-dd;";
}

[ProtoContract]
public class StandardDerived : StandardBase
{
    [ProtoMember(2)] public int Extra { get; set; }
}

// a root that validates after deserializing: the generated model must reject what the runtime
// model rejects, whichever layer the payload names
[ProtoContract]
[ProtoInclude(10, typeof(GuardedDerived))]
public class Guarded
{
    [ProtoMember(1)] public int Value { get; set; }

    [ProtoAfterDeserialization]
    public void Validate()
    {
        if (Value < 0) throw new System.IO.InvalidDataException("Value must not be negative");
    }
}

[ProtoContract]
public class GuardedDerived : Guarded
{
    [ProtoMember(2)] public string Tier { get; set; }
}

public static class CallbacksSamples
{
    public static object[] Values =>
    [
        new Hooked(),
        new Hooked { Value = 7 },
        new Standard { Value = 8 },
        new AfterOnly { Value = 9 },
        new HookedBase { Value = 10 },
        new HookedDerived { Value = 11, Extra = 12 },
        new HookedHolder { Inner = new HookedDerived { Value = 13, Extra = 14 } },
        new StandardBase { Value = 15 },
        new StandardDerived { Value = 16, Extra = 17 },
        new Guarded { Value = 18 },
        new GuardedDerived { Value = 19, Tier = "gold" },
    ];
}

[ProtoModel]
[ProtoSerializable(typeof(Hooked))]
[ProtoSerializable(typeof(Standard))]
[ProtoSerializable(typeof(AfterOnly))]
[ProtoSerializable(typeof(HookedBase))]
[ProtoSerializable(typeof(HookedHolder))]
[ProtoSerializable(typeof(StandardBase))]
[ProtoSerializable(typeof(Guarded))]
public partial class CallbacksModel : TypeModel
{
}
