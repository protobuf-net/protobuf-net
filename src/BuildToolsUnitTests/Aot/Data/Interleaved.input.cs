using ProtoBuf;
using ProtoBuf.Meta;
using System.Collections.Generic;
using System.Collections.Immutable;

namespace AotFixtures.Interleaved;

// The wire format allows other fields between the elements of a repeated field. Each repeated
// member collects its elements across the whole message and is built once, after the field loop;
// building per run of consecutive elements is quadratic for the array-shaped collections (T[] and
// ImmutableArray<T> copy the whole collection on every append).
//
// The samples deliberately carry Overwrite and Stack in ONE sample each: the differential suite
// concatenates every sample's payload, and those two are the shapes where "one build per message"
// and "one build per run" give different answers once the runs are interleaved. That difference is
// pinned by InterleavedRepeatedTests instead, against hand-built payloads.
[ProtoContract]
public class Holder
{
    [ProtoMember(1)] public int[] Array { get; set; }
    [ProtoMember(2)] public ImmutableArray<int> Immutable { get; set; }
    [ProtoMember(3)] public List<int> List { get; set; }
    [ProtoMember(4, OverwriteList = true)] public List<int> Overwrite { get; set; }
    [ProtoMember(5)] public Stack<int> Stack { get; set; }
    [ProtoMember(6, IsPacked = true)] public int[] Packed { get; set; }
    [ProtoMember(7)] public string[] Strings { get; set; }
    [ProtoMember(15)] public int Separator { get; set; }
}

public static class InterleavedSamples
{
    public static object[] Values =>
    [
        new Holder(),
        new Holder { Array = [1, 2, 3], Immutable = [4, 5], List = [6], Separator = 7 },
        new Holder { Array = [8], Packed = [9, 10], Strings = ["a", "b"] },
        new Holder { Overwrite = [11, 12] },
        new Holder { Stack = new Stack<int>([13, 14]) },
        new Holder { Array = [], Strings = [] },
    ];
}

[ProtoModel]
[ProtoSerializable(typeof(Holder))]
public partial class InterleavedModel : TypeModel
{
}
