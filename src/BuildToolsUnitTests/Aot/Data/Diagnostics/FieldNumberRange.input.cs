using ProtoBuf;
using ProtoBuf.Meta;

// Field numbers are 29 bits on the wire, so the valid range is 1-536870911. protobuf-net refuses
// anything larger while building the model (protobuf-net#1); before that it accepted one, and the
// number did not survive the shift into the field header - the payload either failed to read back or
// read back as a different field without complaint. The generator refuses the same shapes, for a
// member and for a [ProtoInclude], and keeps the maximum itself.
//
// Under Diagnostics/ because the out-of-range contracts are refused by ref-emit too, so there is no
// reference output for them.

namespace AotFixtures.FieldNumberRange;

[ProtoContract]
public class MemberTooHigh
{
    [ProtoMember(536870912)] public int A { get; set; }
}

[ProtoContract]
[ProtoInclude(536870912, typeof(IncludeTooHighLeaf))]
public class IncludeTooHigh
{
    [ProtoMember(1)] public int A { get; set; }
}

[ProtoContract]
public class IncludeTooHighLeaf : IncludeTooHigh
{
    [ProtoMember(1)] public int B { get; set; }
}

// ...and the largest legal numbers, on a sub-type and a member (they cannot share one), which must still emit
[ProtoContract]
[ProtoInclude(536870911, typeof(AtMaximumLeaf))]
public class AtMaximum
{
    [ProtoMember(536870910)] public int A { get; set; }
}

[ProtoContract]
public class AtMaximumLeaf : AtMaximum
{
    [ProtoMember(1)] public int B { get; set; }
}

[ProtoModel]
[ProtoSerializable(typeof(MemberTooHigh))]
[ProtoSerializable(typeof(IncludeTooHigh))]
[ProtoSerializable(typeof(AtMaximum))]
public partial class FieldNumberRangeModel : TypeModel
{
}
