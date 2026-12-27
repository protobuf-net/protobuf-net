# Attributes reference

protobuf-net is usually configured with attributes on your types. This page lists them, and what each option does.
Everything here can also be configured in code instead - see
[`RuntimeTypeModel`](https://docs.protobuf-net.dev/runtime_type_model) - and if you are new to protobuf-net,
[Getting started](https://docs.protobuf-net.dev/getting_started) is the better place to begin.

## Contract types

A type must be marked as a contract to be serialized. Three markers are recognised:

- `[ProtoContract]` - protobuf-net's own, with the most options (below);
- `[DataContract]` - as used by `DataContractSerializer`;
- `[XmlType]` - as used by `XmlSerializer`.

`[Serializable]` is not required, and is not used.

### `[ProtoContract]` options

| option | effect |
| --- | --- |
| `Name` | the name used for this type in a generated schema (`Serializer.GetProto<T>()`); no effect on the data |
| `SkipConstructor` | don't run a constructor (or field initializers) when deserializing; also allows types with no parameterless constructor |
| `UseProtoMembersOnly` | on a type that also has `[DataContract]` / `[XmlType]` markers, only `[ProtoMember]` members are used, and `[DataMember]` / `[XmlElement]` are ignored |
| `IgnoreListHandling` | a type that *looks* like a collection (it implements `IEnumerable<T>`) is normally treated as one, ignoring its members; this treats it as an ordinary type instead |
| `ImplicitFields` | number members automatically instead of with `[ProtoMember]`; see below |
| `ImplicitFirstTag` | with `ImplicitFields`, the number to start from (default `1`) |
| `DataMemberOffset` | a number added to every `[DataMember(Order = n)]`: `Order = 1` with `DataMemberOffset = 1` is field `2`. An `Order` below `1` still counts as "not set", and is skipped |
| `IsGroup` | always write this type using [delimited (group) encoding](https://docs.protobuf-net.dev/delimited) |
| `IgnoreUnknownSubTypes` | serialize a sub-type that isn't declared with `[ProtoInclude]` as though it were this type, rather than throwing `"Unexpected sub-type"` |
| `Surrogate` | serialize this type via another type; see [surrogates](https://docs.protobuf-net.dev/runtime_type_model#surrogates) |

For example, `SkipConstructor`:

```c#
[ProtoContract(SkipConstructor = true)]
public class Skipped
{
    public Skipped() => Console.WriteLine("ctor ran");

    [ProtoMember(1)]
    public int Id { get; set; }

    public string Initialised = "set by initializer";
}
```

Deserializing this does not print `ctor ran`, and `Initialised` is `null`.

Without `SkipConstructor`, a contract type needs a parameterless constructor (which can be non-public); the build
tools that ship in the package report a missing one at compile time (`PBN0015`), and at runtime it is
`"No parameterless constructor found"`.

### Implicit fields

`ImplicitFields` numbers members for you, so they don't each need a `[ProtoMember]`:

```c#
[ProtoContract(ImplicitFields = ImplicitFields.AllPublic)]
public class Implicit
{
    public string Zebra { get; set; }
    public int Apple { get; set; }
    [ProtoIgnore] public int Ignored { get; set; }
    public string Mango;
}
```

`AllPublic` takes public fields and properties; `AllFields` takes all fields, public or not, and no properties - but note that includes the compiler-generated backing fields of auto-properties.
Members are numbered **alphabetically by name**, not in declaration order - above, `Apple = 1`, `Mango = 2`,
`Zebra = 3` - so adding or renaming a member changes the numbers of others, and breaks existing data. Use this with
care, and only where that is acceptable. `[ProtoIgnore]` excludes a member.

## Members

Each member needs a number. Any of these provide one:

- `[ProtoMember(n)]`;
- `[DataMember(Order = n)]`;
- `[XmlElement(Order = n)]` (or `[XmlArray(Order = n)]`).

With the last two, `Order` is **required**: a member without one has no number, and is silently skipped. These
three types write identical bytes:

```c#
[ProtoContract]
public class ProtoStyle
{
    [ProtoMember(1)] public int Id { get; set; }
    [ProtoMember(2)] public string Name { get; set; }
}

[DataContract]
public class DcStyle
{
    [DataMember(Order = 1)] public int Id { get; set; }
    [DataMember(Order = 2)] public string Name { get; set; }
}

[XmlType]
public class XmlStyle
{
    [XmlElement(Order = 1)] public int Id { get; set; }
    [XmlElement(Order = 2)] public string Name { get; set; }
}
```

`[ProtoIgnore]`, `[IgnoreDataMember]` and `[XmlIgnore]` exclude a member.

### `[ProtoMember]` options

| option | effect |
| --- | --- |
| `Name` | the name used in a generated schema; no effect on the data |
| `DataFormat` | how the value is encoded; see below |
| `IsRequired` | always write the value, even when it is the default (`0`, `false`, etc). It is *not* enforced when deserializing: missing data does not throw |
| `IsPacked` | write a list/array of primitives using [packed encoding](https://protobuf.dev/programming-guides/encoding/#packed) - one length-prefixed block instead of a tag per element; usually smaller. Packed and unpacked data can both be *read* either way |
| `OverwriteList` | when deserializing into a collection that already has items, replace them rather than adding to them; see below |

`AsReference` and `DynamicType` existed in v2 and are not supported in v3; using them is a compiler error.

#### `DataFormat`

| value | effect |
| --- | --- |
| `Default` | varint for integers; length-prefixed for sub-messages |
| `ZigZag` | zig-zag varint, for signed integers that are often negative (`sint32`/`sint64` in .proto). An `int` of `-1` is **10** bytes as `Default`, **1** byte as `ZigZag` |
| `FixedSize` | always 4 (or 8) bytes (`fixed32`/`sfixed32` etc in .proto); efficient for large or hash-like values |
| `Group` | write a sub-message with [delimited (group) encoding](https://docs.protobuf-net.dev/delimited) |
| `WellKnown` | obsolete; use [`CompatibilityLevel`](https://docs.protobuf-net.dev/compatibilitylevel) for `DateTime`, `TimeSpan` etc |

#### `OverwriteList`

protobuf is an *appending* format: deserializing a collection adds to whatever is already there. That matters
when the constructor pre-populates it:

```c#
[ProtoContract]
public class Overwrite
{
    [ProtoMember(1)]
    public List<string> Appends { get; set; } = new() { "default" };

    [ProtoMember(2, OverwriteList = true)]
    public List<string> Replaces { get; set; } = new() { "default" };
}
```

Round-tripping `{ Appends = ["x"], Replaces = ["x"] }` gives back `Appends = ["default", "x"]` but
`Replaces = ["x"]`. `SkipConstructor`, or clearing the list in a before-deserialization callback, are alternatives.

### Conditional serialization

A member holding its default value (`0`, `false`, `null`, etc) is not written. Beyond that:

- `[DefaultValue(x)]` (`System.ComponentModel`) makes `x` the value not to write. It only affects writing - nothing
  applies it when reading - so also initialize the member to `x`, or a missing value reads back as `0`:

  ```c#
  [ProtoMember(1), DefaultValue(10)]
  public int Size { get; set; } = 10;
  ```

- a method `bool ShouldSerialize{Name}()` decides whether `{Name}` is written;
- a property `bool {Name}Specified` decides whether `{Name}` is written - even when it is the default value. Mark it
  `[XmlIgnore]` (or similar) so that it isn't itself picked up as a member by other serializers.

`Nullable<T>` members are written when they have a value - including a value of zero. For more on null and empty,
see [Handling `null` values/collections](https://docs.protobuf-net.dev/nullwrappers).

### Members you can't annotate

If you can't add attributes to the members themselves - typically, a `partial` class from generated code - they can
be declared at the type level instead:

```c#
[ProtoContract]
[ProtoPartialMember(2, nameof(B))]
[ProtoPartialIgnore(nameof(C))]
public partial class Generated
{
}
```

`[ProtoPartialMember(n, name)]` behaves like `[ProtoMember(n)]` on the named member, and `[ProtoPartialIgnore(name)]`
like `[ProtoIgnore]` (useful with `ImplicitFields`).

### Dictionaries: `[ProtoMap]`

Dictionaries are written as protobuf `map` fields, and a duplicate key in the data replaces the earlier value, as
the protobuf specification requires. `[ProtoMap]` adjusts this:

| option | effect |
| --- | --- |
| `KeyFormat`, `ValueFormat` | the `DataFormat` for the keys and values |
| `DisableMap` | use `Add(key, value)` rather than `[key] = value`, so a duplicate key throws; a generated schema shows `repeated` entries rather than `map` |

protobuf does not allow an enum as a `map` key, so a generated schema shows an enum key as its underlying integer
type, for example `map<int32,string>`, with a comment that names the enum. The serialized data is the same.

## Inheritance: `[ProtoInclude]`

protobuf has no inheritance, so sub-types must be declared on the base type, each with a number:

```c#
[ProtoContract]
[ProtoInclude(10, typeof(Dog))]
public class Animal
{
    [ProtoMember(1)] public string Name { get; set; }
}

[ProtoContract]
public class Dog : Animal
{
    [ProtoMember(1)] public bool IsGoodBoy { get; set; }
}
```

The `[ProtoInclude]` number shares the base type's numbering, so must not collide with its `[ProtoMember]`s; it
does not need to be unique anywhere else. `[KnownType]` and `[XmlInclude]` are *not* used, since they have no number.
`DataFormat = DataFormat.Group` on `[ProtoInclude]` writes the sub-type's data with group encoding.

Serializing a sub-type that the base type doesn't declare throws `"Unexpected sub-type"` (unless the base type has
`IgnoreUnknownSubTypes`), and the build tools warn about it at compile time (`PBN0013`).

## Reserving numbers: `[ProtoReserved]`

`[ProtoReserved(n)]`, `[ProtoReserved(from, to)]` and `[ProtoReserved("name")]` on a type record numbers or names
that must not be reused - typically, those of members you have removed, so that old data can't be misread. A
member on a reserved number is reported at compile time (`PBN0005`), and throws when the type is first used:

> Field 3 is reserved and cannot be used for data member 'Oops'.

Reservations also appear in a generated schema.

## Enums: `[ProtoEnum]`

Enums need no attributes, and are written as their underlying integer value. `[ProtoEnum(Name = "...")]` on an
enum value, and `[ProtoContract(Name = "...")]` on the enum, only change the names used in a generated schema.

Values that aren't defined by the enum are written and read back unchanged. Mapping enum values to *different*
numbers on the wire (`[ProtoEnum(Value = ...)]`) was possible in v2, and is not supported in v3; use a shadow
property if you need it.

## Callbacks

Methods can be marked to run around serialization and deserialization:

| protobuf-net | `System.Runtime.Serialization` equivalent |
| --- | --- |
| `[ProtoBeforeSerialization]` | `[OnSerializing]` |
| `[ProtoAfterSerialization]` | `[OnSerialized]` |
| `[ProtoBeforeDeserialization]` | `[OnDeserializing]` |
| `[ProtoAfterDeserialization]` | `[OnDeserialized]` |

Both families work. The methods can be non-public, and can take no parameters, a `StreamingContext`, or a
`SerializationContext`.

```c#
[ProtoContract]
public class Callbacks
{
    [ProtoMember(1)] public int X { get; set; }

    [ProtoAfterDeserialization]
    private void AfterDeserialization() => Console.WriteLine("deserialized");
}
```

## Other attributes

- [`[NullWrappedValue]` / `[NullWrappedCollection]`](https://docs.protobuf-net.dev/nullwrappers) - representing
  `null` explicitly;
- [`[CompatibilityLevel]`](https://docs.protobuf-net.dev/compatibilitylevel) - how `DateTime`, `decimal`, `Guid`
  etc are written;
- [`[ProtoModel]`, `[ProtoSerializable]`, `[ProtoSurrogate]`](https://docs.protobuf-net.dev/aot) - compile-time
  serializers.
