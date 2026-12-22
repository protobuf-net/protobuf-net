# protogen: options, and generating code from your own code

`protogen` is protobuf-net's code generator: it reads `.proto` schemas and writes C# (or VB) types for them. The
same generator sits behind [the build tools](https://docs.protobuf-net.dev/contract_first), the
[`protobuf-net.Protogen`](https://www.nuget.org/packages/protobuf-net.Protogen) global tool, and
[protobuf-net.dev](https://protobuf-net.dev/), and it is also available as a library, in
[`protobuf-net.Reflection`](https://www.nuget.org/packages/protobuf-net.Reflection).

This page covers two things: the options you can put *in a schema* to control what protogen generates, and how to
run the generator from your own code.

## Options in the schema

protogen defines a set of custom options that tweak the generated code - names, accessibility, namespaces, and so
on - without changing the schema's meaning on the wire. They are declared in `protobuf-net/protogen.proto`,
which is built into every protogen tool, so you only need to import it:

```proto
syntax = "proto3";
import "protobuf-net/protogen.proto";

package acme.orders;

option (.protobuf_net.fileopt).namespace = "Acme.Orders.Contracts";
option (.protobuf_net.fileopt).access = INTERNAL;

message order_line {
  option (.protobuf_net.msgopt).name = "OrderItem";
  option (.protobuf_net.msgopt).access = PUBLIC;

  string sku = 1 [(.protobuf_net.fieldopt).name = "ProductCode"];
  int32 qty = 2 [(.protobuf_net.fieldopt).access = PRIVATE];
}

enum status {
  option (.protobuf_net.enumopt).name = "OrderStatus";
  STATUS_UNKNOWN = 0 [(.protobuf_net.enumvalopt).name = "Unknown"];
  STATUS_SHIPPED = 1 [(.protobuf_net.enumvalopt).name = "Shipped"];
}
```

generates (trimmed):

```c#
namespace Acme.Orders.Contracts
{
    [global::ProtoBuf.ProtoContract(Name = @"order_line")]
    public partial class OrderItem : global::ProtoBuf.IExtensible
    {
        [global::ProtoBuf.ProtoMember(1, Name = @"sku")]
        [global::System.ComponentModel.DefaultValue("")]
        public string ProductCode { get; set; } = "";

        [global::ProtoBuf.ProtoMember(2, Name = @"qty")]
        private int Qty { get; set; }
    }

    [global::ProtoBuf.ProtoContract(Name = @"status")]
    internal enum OrderStatus
    {
        [global::ProtoBuf.ProtoEnum(Name = @"STATUS_UNKNOWN")]
        Unknown = 0,
        [global::ProtoBuf.ProtoEnum(Name = @"STATUS_SHIPPED")]
        Shipped = 1,
    }
}
```

Renaming only affects the .NET names: the original schema names are kept in `Name = ...`, so the schema (and other
platforms) are unaffected. Several options can also be set at once with the aggregate syntax:

```proto
option (.protobuf_net.fileopt) = {
  namespace: "Acme.Orders.Contracts"
  access: INTERNAL
};
```

Where an option takes an access level, the values are `PUBLIC`, `INTERNAL`, `PRIVATE`, and `INHERIT` (the default),
which takes the level from the enclosing element - so `access: INTERNAL` on the file makes every type (and their
members) internal unless something closer says otherwise.

### File: `(.protobuf_net.fileopt)`

| option | effect |
| --- | --- |
| `namespace` | the .NET namespace for the generated types; takes precedence over `csharp_namespace` and `package` |
| `access` | default accessibility for everything in the file |
| `extensions` | the name of the static class holding accessor methods for the file's top-level `extend` fields (default `Extensions`) |
| `csharp_langver` | the C# language version to generate for, for example `"7.3"`; older versions get older syntax (for example, `"3"` avoids expression-bodied members). A language version passed to the tool itself wins over this |
| `vb_langver` | the same, for VB; for example `"9"` avoids auto-implemented properties |
| `requiredDefaults` | proto2: initialize `required` fields to their `[default = ...]` (or type default) in the constructor |
| `oneofEnum` | for each `oneof`, also generate an enum of its cases and a property returning the current one (`PaymentOneofCase` / `PaymentCase`); the same as the `oneof=enum` tool option |

### Message: `(.protobuf_net.msgopt)`

| option | effect |
| --- | --- |
| `name` | the .NET type name |
| `access` | accessibility of the type (and the default for its members) |
| `namespace` | put this type in a different namespace from the rest of the file |
| `extensions` | C# only: the name of the nested static class holding accessors for `extend` fields declared *inside* this message (default `Extensions`) |
| `messageKind` | `MESSAGEKIND_NULL_WRAPPER` declares the message to be a null-wrapper; the schema is checked (proto3, exactly one field, numbered `1`) and a warning is reported if it doesn't fit, but this does not currently change the generated code |

### Field: `(.protobuf_net.fieldopt)`

| option | effect |
| --- | --- |
| `name` | the .NET member name |
| `access` | accessibility of the member |
| `asRef`, `dynamicType` | **don't use these**: they emit `AsReference = true` / `DynamicType = true`, which protobuf-net v3 does not support, and the generated code will not compile against it |

### Enum, enum value, service, method, oneof

| option | effect |
| --- | --- |
| `(.protobuf_net.enumopt).name` | the .NET enum name |
| `(.protobuf_net.enumopt).access` | accessibility of the enum |
| `(.protobuf_net.enumopt).namespace` | put this enum in a different namespace from the rest of the file |
| `(.protobuf_net.enumvalopt).name` | the .NET name of an enum value; by default `STATUS_SHIPPED` becomes `StatusShipped` |
| `(.protobuf_net.serviceopt).name` | the generated interface name, used exactly as given (by default `service Shop` becomes `IShop`) |
| `(.protobuf_net.serviceopt).access` | accessibility of the generated interface |
| `(.protobuf_net.methodopt).name` | the .NET method name; for gRPC services `Async` is still appended, so `Purchase` gives `PurchaseAsync` |
| `(.protobuf_net.oneofopt).name` | the name used for the `oneof`'s generated case enum and property (with `oneofEnum`); `PaymentMethod` gives `PaymentMethodOneofCase` / `PaymentMethodCase` |
| `(.protobuf_net.oneofopt).isSubType` | reserved; currently has no effect |

Services are only generated when asked for (`services=grpc` or `services=wcf`, or automatically by the build tools when
the project references protobuf-net.Grpc or System.ServiceModel).

## Extension accessors

For C# `extend` fields, protogen generates `Get` and `Set` accessors for singular fields, and `Get` and
`Add` accessors for repeated fields. Both `Set` and `Add` use `Extensible.AppendValue`, so each call
appends another occurrence of the field to the extension data.

When reading a singular scalar extension, the last value wins. For a singular message extension,
protobuf merges the occurrences instead. For example, setting a message whose repeated `items` field
contains `[1, 2]`, then setting a message containing `[9]`, produces `[1, 2, 9]` when read back.
The earlier serialized data is retained in both cases; avoid using `Set` as a replacement operation
in a read/modify/write workflow.

## Generating code from your own code

The generator is an ordinary library, so you can drive it yourself - for example from a build script or a custom
tool. Add the [`protobuf-net.Reflection`](https://www.nuget.org/packages/protobuf-net.Reflection) package, then:

```c#
using Google.Protobuf.Reflection;
using ProtoBuf.Reflection;

var set = new FileDescriptorSet();
set.AddImportPath(schemaRoot);          // where schemas (and their imports) are found
if (!set.Add("orders.proto"))           // relative to an import path
{
    Console.Error.WriteLine("not found: orders.proto");
    return;
}
set.Process();                          // resolves imports and types; required

var errors = set.GetErrors();
foreach (var error in errors)
{
    Console.Error.WriteLine(error);     // includes warnings
}
if (errors.Any(e => e.IsError)) return;

var options = new Dictionary<string, string>
{
    ["oneof"] = "enum",
    ["langver"] = "12",
};
foreach (var file in CSharpCodeGenerator.Default.Generate(set, options: options))
{
    File.WriteAllText(Path.Combine(outputDir, file.Name), file.Text); // orders.cs
}
```

A few things worth knowing:

- **`Process()` is required.** It resolves imports and type references; without it, generation doesn't have what it
  needs.
- **Check `GetErrors()`.** Parsing doesn't throw for schema problems; it records them. Each `Error` has `IsError` /
  `IsWarning`, `Message`, `File`, `LineNumber`, and a `ToString()` in the familiar
  `file(line,col,line,col): error: message` form - for example
  `broken.proto(3,3,3,10): error: type not found: 'Missing'`.
- **Paths are relative to the import paths.** `Add` takes a relative name (rooted paths are rejected), finds it via
  the import paths, and returns `false` if it can't. There is no default import path - not even the current
  directory - so always call `AddImportPath` first. Imports are resolved the same way, and the standard
  `google/protobuf/*.proto` and `protobuf-net/*.proto` files are built in.
- **Only files you `Add` are generated.** A file that is merely imported is parsed so its types can be referenced,
  but no code is written for it (above, `orders.proto` imports `common/money.proto`, and only `orders.cs` is
  produced). `Add` every file you want output for.
- **The schema doesn't have to be a file.** Pass a `TextReader`:

  ```c#
  var set = new FileDescriptorSet();
  set.Add("greeting.proto", source: new StringReader("""
      syntax = "proto3";
      message Greeting {
        string text = 1;
      }
      """));
  set.Process();
  var code = CSharpCodeGenerator.Default.Generate(set).Single().Text;
  ```

- For VB, use `VBCodeGenerator.Default` instead.

The `options` dictionary takes the same settings as the `protogen` command line's `+name=value` switches:

| key | values | effect |
| --- | --- | --- |
| `langver` | for example `12`, `7.3` | the language version to generate for |
| `names` | `auto`, `original`, `noplural` | naming rules: `auto` (default) turns `some_msg` into `SomeMsg`, and pluralizes repeated fields (`repeated int32 id` gives `Ids`); `original` keeps the schema names as-is; `noplural` is `auto` without the pluralizing |
| `oneof` | `default`, `enum` | `enum` adds a case enum and property for each `oneof` |
| `listset` | `yes`, `no` | give list properties a setter |
| `repeatedaslist` | `yes`, `no` | use `List<T>` for every repeated field, including primitives (which are otherwise arrays) |
| `nullablevaluetype` | `yes`, `no` | use `int?` etc for `optional` value-type fields |
| `nullwrappers` | `yes` (default), `no` | generate `google.protobuf.Int32Value` etc as `int?` etc |
| `compatlevel` | `yes` (default), `no` | mark well-known types with [`CompatibilityLevel`](https://docs.protobuf-net.dev/compatibilitylevel) rather than `DataFormat` |
| `preserveunknownfields` | `yes` (default), `no` | implement `IExtensible`, keeping unknown fields across a round-trip; with `no`, unknown fields are discarded (messages that declare `extensions` stay extensible regardless) |
| `bytes` | `Memory` | generate `bytes` fields as `Memory<byte>` rather than `byte[]` |
| `services` | `grpc`, `wcf`, `grpc;wcf` | generate service interfaces for protobuf-net.Grpc and/or WCF |

Values are case-insensitive; `yes`, `true`, `on` and `1` all switch a flag on.
