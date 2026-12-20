# Getting started

protobuf-net serializes your own .NET types to and from the [Protocol Buffers](https://protobuf.dev/) binary
format. You describe the shape with attributes (or [without them](https://docs.protobuf-net.dev/runtime_type_model)),
and then hand objects to `Serializer`. This page covers the basics: a contract type, reading and writing it, and
working with collections - including streaming a large number of items without holding them all in memory.

## Install

```
dotnet add package protobuf-net
```

The package supports .NET 6.0+, .NET Standard 2.0/2.1 and .NET Framework 4.6.2+.

## Declare a contract

Mark the type with `[ProtoContract]`, and each member you want serialized with `[ProtoMember(n)]`:

```c#
using ProtoBuf;

[ProtoContract]
public class Person
{
    [ProtoMember(1)]
    public int Id { get; set; }

    [ProtoMember(2)]
    public string Name { get; set; }

    [ProtoMember(3)]
    public Address Address { get; set; }
}

[ProtoContract]
public class Address
{
    [ProtoMember(1)]
    public string Line1 { get; set; }

    [ProtoMember(2)]
    public string Line2 { get; set; }
}
```

Member names are not written to the data - the **number** is what identifies each member. So:

- the numbers must be unique within a type, and must be positive (for portability, `<= 536870911` and not in
  the range `19000`-`19999`, which protobuf reserves);
- you can rename a member, or switch it between a field and a property, without breaking existing data; changing
  its number *does* break existing data;
- lower numbers take less space (`1`-`15` take a single byte), so there is no reason to start at 100.

Members can be properties or fields, and can be non-public.

## What types can I use?

- your own classes marked `[ProtoContract]` (or `[DataContract]`, see below), which need a parameterless
  constructor - it can be non-public - unless you use `[ProtoContract(SkipConstructor = true)]`; the build tools
  that ship in the package flag a missing one as an error at compile time (`PBN0015`);
- structs marked `[ProtoContract]`, in the same way;
- the common primitives - `int`, `long`, `double`, `bool`, `string`, `byte[]`, enums, and so on - plus some
  common BCL types such as `DateTime`, `TimeSpan`, `Guid` and `decimal`; how those are written is controlled by
  [`CompatibilityLevel`](https://docs.protobuf-net.dev/compatibilitylevel);
- single-dimension arrays, `List<T>`, `IList<T>`, `HashSet<T>` and other collections that implement
  `ICollection<T>`, and dictionaries - see [Collections](#collections).

A type that is not marked as a contract is not serialized at all: protobuf-net does not guess at the shape of
arbitrary types, and throws `"Type is not expected, and no contract can be inferred"`. If you can't (or don't want to)
add attributes, the same configuration can be done in code - see
[`RuntimeTypeModel`](https://docs.protobuf-net.dev/runtime_type_model).

## Serialize and deserialize

`Serializer.Serialize` writes to a `Stream`, and `Serializer.Deserialize<T>` reads one back:

```c#
var person = new Person
{
    Id = 12345,
    Name = "Fred",
    Address = new Address { Line1 = "Flat 1", Line2 = "The Meadows" }
};

using (var file = File.Create("person.bin"))
{
    Serializer.Serialize(file, person);
}

Person copy;
using (var file = File.OpenRead("person.bin"))
{
    copy = Serializer.Deserialize<Person>(file);
}
Console.WriteLine($"{copy.Id}: {copy.Name}, {copy.Address.Line1}"); // 12345: Fred, Flat 1
```

That file is 32 bytes.

### Without a `Stream`

If you want the payload in memory, you don't need to go via a `Stream` in either direction. `Deserialize<T>` accepts
`ReadOnlySpan<byte>`, `ReadOnlyMemory<byte>` and `ReadOnlySequence<byte>`, and `Serialize` can write to any
`IBufferWriter<byte>` (for example an `ArrayBufferWriter<byte>`, or a `PipeWriter`):

```c#
using System.Buffers;

var buffer = new ArrayBufferWriter<byte>();
Serializer.Serialize(buffer, person);
var fromBuffer = Serializer.Deserialize<Person>(buffer.WrittenSpan);

// a byte[] converts to both span and memory, so say which you mean
byte[] bytes = buffer.WrittenSpan.ToArray();
var fromBytes = Serializer.Deserialize<Person>(bytes.AsSpan());
```

(passing a `byte[]` directly to `Deserialize<T>` is a compiler error, because it is ambiguous between the
`ReadOnlySpan<byte>` and `ReadOnlyMemory<byte>` overloads; `.AsSpan()` resolves it.)

## Collections

Lists, arrays and dictionaries just work as members:

```c#
[ProtoContract]
public class Order
{
    [ProtoMember(1)]
    public int Id { get; set; }

    [ProtoMember(2)]
    public List<OrderLine> Lines { get; } = new();

    [ProtoMember(3)]
    public string[] Tags { get; set; }

    [ProtoMember(4)]
    public Dictionary<string, string> Notes { get; } = new();
}

[ProtoContract]
public class OrderLine
{
    [ProtoMember(1)]
    public string Sku { get; set; }

    [ProtoMember(2)]
    public int Quantity { get; set; }
}
```

A get-only collection is fine as long as the type creates it, as `Lines` and `Notes` do here; protobuf-net adds
to the existing instance. Lists (`List<T>`, `IList<T>`, most other collection types), arrays, and dictionaries
(written as protobuf `map` fields) are all supported.

One thing to know: protobuf has no way to say "empty" as distinct from "absent", so an empty collection
writes nothing at all. Above, an empty `Tags` array comes back as `null`, while `Lines` comes back empty only
because the constructor created it. If that distinction matters to you, see
[Handling `null` values/collections](https://docs.protobuf-net.dev/nullwrappers).

### A list at the top level

You can also serialize a list (or array) directly, without a wrapper type:

```c#
var people = new List<Person>
{
    new Person { Id = 1, Name = "Fred" },
    new Person { Id = 2, Name = "Wilma" },
};

using var stream = new MemoryStream();
Serializer.Serialize(stream, people);

stream.Position = 0;
var back = Serializer.Deserialize<List<Person>>(stream); // 2 items
```

On the wire, that is exactly the same as a message with a single `repeated` field `1`, i.e. as if you had written:

```c#
[ProtoContract]
public class People
{
    [ProtoMember(1)]
    public List<Person> Items { get; } = new();
}
```

so other platforms can read it with `message People { repeated Person items = 1; }`.

### Streaming many items

Serializing a `List<T>` means having the whole list in memory at once, on both sides. If you are writing a very
large number of items - say from a database reader into a file - you can write them **one at a time**, each
with a length prefix, and read them back lazily:

```c#
using (var file = File.Create("people.bin"))
{
    foreach (var person in GetPeople()) // an IEnumerable<Person> of any size
    {
        Serializer.SerializeWithLengthPrefix(file, person, PrefixStyle.Base128, 1);
    }
}

using (var file = File.OpenRead("people.bin"))
{
    foreach (var person in Serializer.DeserializeItems<Person>(file, PrefixStyle.Base128, 1))
    {
        Console.WriteLine($"{person.Id}: {person.Name}");
    }
}
```

`DeserializeItems<T>` is lazy: each item is read from the stream as the `foreach` asks for it, so only one
item needs to be in memory at a time. Because each item is self-contained, you can also open the file in
`FileMode.Append` later and add more items to the end.

If you'd rather pull items one at a time yourself, `DeserializeWithLengthPrefix<T>` reads a single item, and
returns `null` once the stream is exhausted:

```c#
using (var file = File.OpenRead("people.bin"))
{
    Person person;
    while ((person = Serializer.DeserializeWithLengthPrefix<Person>(file, PrefixStyle.Base128, 1)) is not null)
    {
        Console.WriteLine($"{person.Id}: {person.Name}");
    }
}
```

The `PrefixStyle.Base128, 1` combination is worth using deliberately: it frames each item as field `1` of an
outer message, so the file is **byte-for-byte identical** to serializing the whole list in one go. That means a
file written item-by-item can be read with `Deserialize<List<Person>>`, a file written as a `List<Person>` can be
read item-by-item with `DeserializeItems<Person>`, and other platforms can read it as `repeated Person items = 1;`.

The other `PrefixStyle` values (`Fixed32`, `Fixed32BigEndian`) write a raw 4-byte length instead, which some
non-protobuf framing schemes expect; read them back with the same style.

## Inheritance

protobuf has no inheritance, so protobuf-net needs to be told about sub-types up front, with
`[ProtoInclude(n, typeof(...))]` on the base type:

```c#
[ProtoContract]
[ProtoInclude(10, typeof(Dog))]
[ProtoInclude(11, typeof(Cat))]
public class Animal
{
    [ProtoMember(1)]
    public string Name { get; set; }
}

[ProtoContract]
public class Dog : Animal
{
    [ProtoMember(1)]
    public bool IsGoodBoy { get; set; }
}

[ProtoContract]
public class Cat : Animal
{
    [ProtoMember(1)]
    public int Lives { get; set; }
}
```

Now `Serializer.Deserialize<Animal>(...)` gives you back a `Dog` if a `Dog` was written. The `[ProtoInclude]`
numbers share the base type's numbering, so must not collide with its `[ProtoMember]`s; each sub-type has its
own numbering, which is why `Dog` and `Cat` can both use `1`.

## `[DataContract]` works too

If your types are already annotated for `DataContractSerializer`, protobuf-net understands
`[DataContract]` / `[DataMember(Order = n)]`, using `Order` as the field number:

```c#
using System.Runtime.Serialization;

[DataContract]
public class Customer
{
    [DataMember(Order = 1)]
    public int Id { get; set; }

    [DataMember(Order = 2)]
    public string Name { get; set; }
}
```

That writes exactly the same bytes as the equivalent `[ProtoContract]` / `[ProtoMember(1)]` / `[ProtoMember(2)]`.
`Order` is not optional here: a `[DataMember]` without one has no field number, and is **silently skipped**.

## Where next

- [Configuring types without attributes, using `RuntimeTypeModel`](https://docs.protobuf-net.dev/runtime_type_model)
- [Handling `null` values/collections](https://docs.protobuf-net.dev/nullwrappers)
- [`CompatibilityLevel`](https://docs.protobuf-net.dev/compatibilitylevel) - how `DateTime`, `decimal`, `Guid` etc are written
- [Compile-time serializers, for native AOT and trimming](https://docs.protobuf-net.dev/aot)
- [Generating code from .proto files at build-time](https://docs.protobuf-net.dev/contract_first), if you are
  starting from a schema rather than from code
- [protobuf-net.Grpc](https://grpc.protobuf-net.dev/), for code-first gRPC services using these same types
