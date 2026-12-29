// NOTE: no .reference.cs yet - added on Linux, and AotRefGen is net472 so it could not be run.
// Nothing here is refused by ref-emit, so this fixture *should* have one.
// Differentially covered in the meantime by AotConformanceTests, which is net8.0 and compares
// these samples against RuntimeTypeModel in both directions; what is missing is the decompiled
// ref-emit output, which is a reviewing aid. Run AotRefGen on Windows and commit the result.
//
// The shape is #1372: a hand-written ISerializer<T> reached through SerializerCache.Get, on a
// contract type that also carries members unrelated to protobuf-net. The JIT differential cannot
// see the trim warnings; AotSmoke is what measures those. This fixture pins that the generated
// model still agrees with RuntimeTypeModel on the bytes.
//
// TypeConverter is deliberately *not* used here: the golden harness compiles against a thin
// reference set that does not include System.ComponentModel.TypeConverter. A nested type plus a
// RequiresUnreferencedCode helper is enough to make ContractType on SerializerCache.Get's T
// keep members the serializer never calls. AotSmoke carries the TypeConverter form.
using ProtoBuf;
using ProtoBuf.Meta;
using ProtoBuf.Serializers;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

namespace AotFixtures.SerializerCacheTrim;

public sealed class QuantitySerializer : ISerializer<Quantity>
{
    SerializerFeatures ISerializer<Quantity>.Features
        => SerializerFeatures.CategoryScalar | SerializerFeatures.WireTypeVarint;

    Quantity ISerializer<Quantity>.Read(ref ProtoReader.State state, Quantity value)
        => new Quantity(state.ReadInt32());

    void ISerializer<Quantity>.Write(ref ProtoWriter.State state, Quantity value)
        => state.WriteInt32(value.Value);
}

[ProtoContract(Serializer = typeof(QuantitySerializer))]
public readonly record struct Quantity(int Value)
{
    [RequiresUnreferencedCode("Reflection-based JSON.")]
    [RequiresDynamicCode("Reflection-based JSON.")]
    public static Quantity FromJson(string json) => new Quantity(int.Parse(json));

    public sealed class Nested
    {
        [RequiresUnreferencedCode("Nested helper.")]
        public static int Touch() => 0;
    }
}

[ProtoContract]
public class Order
{
    [ProtoMember(1)] public Quantity Single { get; set; }
    [ProtoMember(2)] public List<Quantity> Many { get; set; }
}

public static class SerializerCacheTrimSamples
{
    public static object[] Values =>
    [
        new Order(),
        new Order { Single = new Quantity(7) },
        new Order { Many = [new Quantity(1), new Quantity(0), new Quantity(-2)] },
        new Order { Single = new Quantity(-4), Many = [new Quantity(9)] },
    ];
}

[ProtoModel]
[ProtoSerializable(typeof(Order))]
public partial class SerializerCacheTrimModel : TypeModel
{
}
