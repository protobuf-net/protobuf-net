using ProtoBuf;
using ProtoBuf.Meta;
using System.Collections.Generic;

namespace AotFixtures.TupleCollection;

// An auto-tuple member that is a collection or map is refused, and the tuple's referrers cascade.
// ref-emit *does* handle this shape, so this is a gap of ours rather than a match; the point of
// the refusal is that the alternative was worse - the tuple plan carried only the element's kind,
// so an int[] member was emitted as a bare int read, which does not compile in the consumer's build.

public sealed class WithArray
{
    public WithArray(int[] values, int count)
    {
        Values = values;
        Count = count;
    }
    public int[] Values { get; }
    public int Count { get; }
}

public sealed class WithMap
{
    public WithMap(Dictionary<int, string> lookup)
    {
        Lookup = lookup;
    }
    public Dictionary<int, string> Lookup { get; }
}

[ProtoContract]
public class Holder
{
    [ProtoMember(1)] public WithArray Array { get; set; }
    [ProtoMember(2)] public WithMap Map { get; set; }
}

// a scalar-only tuple still emits
[ProtoContract]
public class Fine
{
    [ProtoMember(1)] public (int, string) Pair { get; set; }
}

[ProtoModel]
[ProtoSerializable(typeof(Holder))]
[ProtoSerializable(typeof(Fine))]
public partial class TupleCollectionModel : TypeModel
{
}
