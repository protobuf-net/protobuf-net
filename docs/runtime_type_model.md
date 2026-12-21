# Configuring types without attributes: `RuntimeTypeModel`

Attributes are the usual way to tell protobuf-net about a type, but they are not the only way: everything they
describe can also be configured **in code**, through `RuntimeTypeModel`. That is useful when:

- you can't change the types - they come from another library, or are generated;
- you'd rather keep serialization concerns out of your domain types;
- you want the configuration in one place, so it can be changed (or removed) without touching every type.

## `RuntimeTypeModel.Default`, or your own model

A `RuntimeTypeModel` holds the configuration for a set of types, and builds and caches their serializers.
There are two ways to get one:

- **`RuntimeTypeModel.Default`** is the model behind the static `Serializer.*` methods - `Serializer.Serialize(...)` is
  effectively `RuntimeTypeModel.Default.Serialize(...)`. Configure it, and `Serializer` picks that up;
- **`RuntimeTypeModel.Create()`** gives you a new, empty, independent model. You then call `Serialize` /
  `Deserialize` on that model instance instead of on `Serializer`. Separate models don't share configuration,
  so you can have two different layouts for the same type.

## Adding a type

Take a type with no attributes at all:

```c#
public class Person
{
    public int Id { get; set; }
    public string Name { get; set; }
    public string Email { get; set; }
}
```

`Add(typeof(T), false)` registers the type, with `false` meaning "don't look for attributes, I'll configure it";
`Add(fieldNumber, memberName)` then adds each member you want serialized:

```c#
var model = RuntimeTypeModel.Create();
model.Add(typeof(Person), false)
    .Add(1, nameof(Person.Id))
    .Add(2, nameof(Person.Name));

var person = new Person { Id = 42, Name = "Fred", Email = "not configured" };
using var ms = new MemoryStream();
model.Serialize(ms, person);

ms.Position = 0;
var copy = model.Deserialize<Person>(ms); // Id 42, Name "Fred", Email null
```

This is the same as `[ProtoContract]` on `Person`, `[ProtoMember(1)]` on `Id`, and `[ProtoMember(2)]` on `Name`.
`Email` was not added, so it is not serialized. There is also a `params` overload, `.Add(nameof(Person.Id),
nameof(Person.Name))`, which numbers the members in the order given, starting after the highest number already
used.

To use the static `Serializer` API instead, configure `RuntimeTypeModel.Default` the same way:

```c#
RuntimeTypeModel.Default.Add(typeof(Person), false)
    .Add(1, nameof(Person.Id))
    .Add(2, nameof(Person.Name));

Serializer.Serialize(stream, person);
```

If you call `Add(typeof(T))` *without* the `false` (it defaults to `true`), protobuf-net configures the type from its
attributes as usual, and you can then add or adjust from there.

A model that has not been told about a type will refuse it - `"Type is not expected, and no contract can be inferred"` -
rather than guessing.

### Configuring by convention

Because this is just code, you can drive it however you like - for example, from reflection:

```c#
var model = RuntimeTypeModel.Create();
foreach (var type in new[] { typeof(Person), typeof(Animal) })
{
    var metaType = model.Add(type, false);
    int fieldNumber = 1;
    foreach (var property in type
        .GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
        .Where(p => p.CanRead && p.CanWrite)
        .OrderBy(p => p.Name, StringComparer.Ordinal))
    {
        metaType.Add(fieldNumber++, property.Name);
    }
}
```

**Be careful with this.** The field numbers *are* the data format, and here they come from the property names:
`Email = 1`, `Id = 2`, `Name = 3`. Add a property called `Age`, and every existing number shifts by one, and
anything you stored earlier no longer reads back correctly. If you go this way, make sure the numbering is stable
as the types evolve - for example by only ever appending, or by keeping an explicit name-to-number list.

## Inheritance

The attribute form is `[ProtoInclude(n, typeof(Derived))]` on the base type; the code form is `AddSubType`:

```c#
public class Animal
{
    public string Name { get; set; }
}

public class Dog : Animal
{
    public bool IsGoodBoy { get; set; }
}
```

```c#
var model = RuntimeTypeModel.Create();
model.Add(typeof(Animal), false)
    .Add(1, nameof(Animal.Name))
    .AddSubType(10, typeof(Dog));
model.Add(typeof(Dog), false)
    .Add(1, nameof(Dog.IsGoodBoy));

Animal pet = new Dog { Name = "Rex", IsGoodBoy = true };
using var ms = new MemoryStream();
model.Serialize(ms, pet);

ms.Position = 0;
var copy = model.Deserialize<Animal>(ms); // a Dog: "Rex", true
```

The rules are the same as for `[ProtoInclude]` (and the bytes are identical): the sub-type number (`10`) shares
the base type's numbering, so must not collide with the base type's members, while the derived type has its own
numbering, which is why `Dog` can use `1` again. Each derived type is configured separately, with its own `Add`.

## Surrogates

Sometimes a type is simply awkward to serialize directly - say it is immutable, with no parameterless constructor:

```c#
public sealed class Money
{
    public Money(string currency, decimal amount)
    {
        Currency = currency;
        Amount = amount;
    }

    public string Currency { get; }
    public decimal Amount { get; }
}
```

A **surrogate** is a simpler type that stands in for it on the wire. It needs conversion operators in both
directions (on either type):

```c#
public class MoneySurrogate
{
    public string Currency { get; set; }
    public decimal Amount { get; set; }

    public static implicit operator MoneySurrogate(Money value)
        => value is null ? null : new MoneySurrogate { Currency = value.Currency, Amount = value.Amount };

    public static implicit operator Money(MoneySurrogate value)
        => value is null ? null : new Money(value.Currency, value.Amount);
}
```

Then configure the surrogate like any other type, and tell the model to use it for `Money`:

```c#
var model = RuntimeTypeModel.Create();
model.Add(typeof(MoneySurrogate), false)
    .Add(1, nameof(MoneySurrogate.Currency))
    .Add(2, nameof(MoneySurrogate.Amount));
model.Add(typeof(Money), false)
    .SetSurrogate(typeof(MoneySurrogate));
```

Now any member of type `Money`, anywhere in the model, is written as a `MoneySurrogate` and converted back on
the way in.

## Compiling

By default, a model builds each type's serializer the first time that type is used. You can do that work up-front:

- **`model.CompileInPlace()`** prepares the serializers for every type currently in the model, so the first
  serialize doesn't pay for it. The model is otherwise unchanged, and more types can still be added afterwards.
- **`model.Compile()`** returns a *new* `TypeModel` with all the serializers compiled into it. It is a separate,
  fixed object: use it in place of the `RuntimeTypeModel` for serialize/deserialize, but it cannot be configured
  further. A full compile can only access public types and members.

(`Compile(name, path)`, which saves the compiled model as a dll, is only available on .NET Framework.)

If you are aiming for native AOT or trimming, none of this applies - `RuntimeTypeModel` works by reflection and
emitting code at runtime. See [compile-time serializers](https://docs.protobuf-net.dev/aot) instead.

## Build it once, and keep it

A `RuntimeTypeModel` is a **cache**: it holds the configuration and every serializer built from it. Building one
is comparatively expensive, and the serializers it builds are only reused if the model is. So create it **once**,
and reuse it for the life of the application - typically a `static readonly` field:

```c#
public static class Models
{
    public static readonly RuntimeTypeModel Shared = CreateModel();

    private static RuntimeTypeModel CreateModel()
    {
        var model = RuntimeTypeModel.Create();
        model.Add(typeof(Person), false)
            .Add(1, nameof(Person.Id))
            .Add(2, nameof(Person.Name));
        return model;
    }
}
```

Creating a new model per call works, but rebuilds everything every time.

Configure a type completely **before** using it. Once a serializer has been built for a type, that type's
configuration is fixed, and trying to change it throws:

> The type cannot be changed once a serializer has been generated for Person

New types can still be added to the model later. If you want to rule that out too, call `model.Freeze()` once
the model is set up; any further change then throws `"The model cannot be changed once frozen"`.
(`RuntimeTypeModel.Default` can't be frozen, since it is shared by everything in the process.)
