using ProtoBuf;
using ProtoBuf.Meta;
using ProtoBuf.Serializers;
using System.Collections.Generic;

namespace AotFixtures.ScalarSerializerNullableMap;

// A hand-written CategoryScalar serializer works as a plain member and as a List<T> element. These
// are the two shapes that used to emit code that did not compile:
//   * a Nullable<T> member reached the non-nullable scalar read/write without unwrapping;
//   * a dictionary with T on either side was let through Parse and then emitted `this` as the
//     element serializer, which is not an ISerializer<T> (CS1503).
// The nullable member is emitted; the dictionaries are refused with PBN3003, because a map cannot
// defer its element wire type the way a collection can.
public sealed class QuantitySerializer : ISerializer<Quantity>
{
    public SerializerFeatures Features => SerializerFeatures.CategoryScalar | SerializerFeatures.WireTypeVarint;

    public Quantity Read(ref ProtoReader.State state, Quantity value) => new(state.ReadInt32());

    public void Write(ref ProtoWriter.State state, Quantity value) => state.WriteInt32(value.Value);
}

[ProtoContract(Serializer = typeof(QuantitySerializer))]
public readonly record struct Quantity(int Value);

[ProtoContract]
public class Order
{
    [ProtoMember(1)] public Quantity Single { get; set; }
    [ProtoMember(2)] public List<Quantity> Many { get; set; } = [];
    [ProtoMember(3)] public Quantity? Maybe { get; set; }
}

[ProtoContract]
public class MapValueHolder
{
    [ProtoMember(1)] public Dictionary<string, Quantity> ByName { get; set; } = [];
}

[ProtoContract]
public class MapKeyHolder
{
    [ProtoMember(1)] public Dictionary<Quantity, string> ByQuantity { get; set; } = [];
}

[ProtoModel]
[ProtoSerializable(typeof(Order))]
[ProtoSerializable(typeof(MapValueHolder))]
[ProtoSerializable(typeof(MapKeyHolder))]
public partial class ScalarSerializerNullableMapModel : TypeModel
{
}
