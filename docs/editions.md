# Editions

For most of protobuf's life a schema had to pick a dialect: `syntax = "proto2";` or `syntax = "proto3";`.
Each dialect bundled a fixed set of decisions - whether fields track presence, whether `repeated` scalars are
packed, whether enums are open or closed - and the only way to change one of those decisions was to change
dialect, which changes all of the others too.

[Editions](https://protobuf.dev/editions/overview/) replaces that with a version and a set of dials. A file
says:

``` proto
edition = "2023";
```

and each of the behaviours that used to be implied by the dialect becomes an individually settable
[*feature*](https://protobuf.dev/editions/features/), at file, message, enum, oneof or field scope, inherited
lexically from the enclosing scope:

``` proto
edition = "2023";

message Order {
  int32 id = 1;
  Address home = 2 [features.message_encoding = DELIMITED];
  repeated int32 codes = 3 [features.repeated_field_encoding = EXPANDED];
}
```

Editions 2023, 2024 and 2026 are all generally available upstream: 2024 shipped in protobuf v32, and 2026
in v36.

## What protobuf-net supports

Editions is almost entirely a *schema-layer* feature, so nearly all of the work is in the schema tools -
[`protobuf-net.Reflection`](https://www.nuget.org/packages/protobuf-net.Reflection) and the things built on
it: the [`protogen` tool](https://www.nuget.org/packages/protobuf-net.Protogen),
[build-time generation](https://docs.protobuf-net.dev/contract_first), and
[protobuf-net.dev](https://protobuf-net.dev/).

- **Parsing**: editions 2023, 2024 and 2026 files parse, with full feature resolution (per-edition defaults,
  lexical inheritance, feature target and support-window checks). Behaviour is pinned against `protoc` 37.1:
  the same schemas produce the same descriptors, and the schemas `protoc` rejects are rejected here too.
- **Option checks**: every option - not only `features.*`, and including your own custom options - is checked
  for where it may be used (its `targets`) and for which editions it exists in (its `feature_support`), as
  `protoc` does. So `cc_enable_arenas` is an error in an edition 2026 file, and an option introduced in 2026
  is an error in an older one; a *deprecated* option is a warning.
- **Code generation**: C# and VB generation consults the *resolved* features at every decision point -
  presence, packedness, delimited encoding, legacy-required, closed-enum defaults.
- **Schema writing**: a code-first model can be written out as an edition 2023 or 2024 file, which is where
  this gets interesting - see below. Nothing a code-first model can express needs 2026, so there is no 2026
  output dial.

The runtime library needed no new wire behaviour for any of this. Every editions feature that reaches the
wire maps onto something protobuf-net has had for years:

| feature | protobuf-net |
| --- | --- |
| `field_presence` (`EXPLICIT`, `IMPLICIT`, `LEGACY_REQUIRED`) | presence tracking; `LEGACY_REQUIRED` is `IsRequired` |
| `message_encoding` (`LENGTH_PREFIXED`, `DELIMITED`) | `DataFormat.Group` (v4: also spelled `DataFormat.Delimited`) |
| `repeated_field_encoding` (`PACKED`, `EXPANDED`) | `IsPacked` |
| `enum_type` (`OPEN`, `CLOSED`) | parsed and round-tripped; **not enforced at runtime** - protobuf-net enums are open, as they are in Google's own C# runtime |
| `utf8_validation`, `json_format` | parsed; no runtime behaviour (protobuf-net does not offer a UTF-8 verify mode, and does not implement canonical JSON) |
| `enforce_naming_style`, `default_symbol_visibility` (2024) | enforced by the parser; source-retention only, so they never reach a descriptor |
| `enforce_proto_limits` (2026) | enforced by the parser; source-retention only |

## Edition 2026

Edition 2026 adds no new grammar. It changes three defaults, which the parser enforces exactly as `protoc`
does:

- **Naming** (`enforce_naming_style = STYLE2026`): on top of the 2024 style rules, a field or oneof may not
  share a name with the accessors other languages generate for a sibling - `has_x`, `get_x`, `set_x`,
  `clear_x` and `x_value` beside a field `x` - and no field may be called `descriptor`. These protect
  the code *other* generators emit; protobuf-net's own output would be fine either way, but a schema is
  shared, so the parser enforces them as `protoc` does.
- **Visibility** (`default_symbol_visibility = STRICT`): nested types are no longer exported by default, and
  marking one `export` is an error (bar one narrow exception for enums that `protoc` also allows).
- **Size limits** (`enforce_proto_limits = PROTO_LIMITS2026`): at most 1500 fields in a message, 1000 oneofs
  in a message, 1200 fields in one oneof, and 1700 values in an enum.

Each can be turned back to its earlier behaviour like any other feature, at the scopes that feature allows:

- naming, for a file or anything narrower: `option features.enforce_naming_style = STYLE2024;`
- visibility, for a whole file only: `option features.default_symbol_visibility = EXPORT_TOP_LEVEL;`
- limits, on the message or enum that needs it - they cannot be set for a file:
  `option features.enforce_proto_limits = LEGACY_NO_EXPLICIT_LIMITS;`

2026 also removes `cc_enable_arenas`, and introduces some language-specific options. All of them parse, are
checked, and reach the descriptor; one of them changes the C# protobuf-net generates:

| option | status |
| --- | --- |
| `(pb.csharp).nullable_reference_types` | **honoured** by the C# generator; see below |
| `(pb.enumvalue.json).string` | parsed and checked; protobuf-net does not implement canonical JSON |
| `(pb.file.cpp).namespace` and the other C++ options | parsed and checked; C++ only |

### `(pb.csharp).nullable_reference_types`

protobuf-net's C# generator already emits nullable reference type annotations: by default in protogen and
on the website, and in a build whenever the project has `<Nullable>` enabled. A 2026 schema can now say
otherwise, for a whole file, one message, or one field, in either direction:

```proto
edition = "2026";
import option "google/protobuf/c_sharp_features.proto";

option features.(pb.csharp).nullable_reference_types = true;

message Legacy {
  option features.(pb.csharp).nullable_reference_types = false;
  Thing thing = 1;
}
```

A message or field that differs from what surrounds it is wrapped in `#nullable enable` / `#nullable disable`.
Where you choose explicitly - `NullableReferenceType` on the `AdditionalFiles` item, or protogen's `+nrt` -
that choice applies to the whole file and the schema's setting is ignored, since whoever runs the generator
knows the project consuming it.

Unlike Google's generator, which leaves annotations off unless asked, protobuf-net keeps its existing
default where the schema says nothing. Annotations use `[MemberNotNullWhen]` (.NET 5+) and `[AllowNull]`
(netstandard2.1+), so a schema that turns them on for a project targeting something older needs those
attributes declared - the compiler matches them by name - or an explicit `NullableReferenceType="false"`.

## Delimited encoding

`message_encoding = DELIMITED` is the one editions feature that is not a new capability for protobuf-net at
all: it is the framing protobuf-net has read and written since 2008, as `DataFormat.Group`. What editions
adds is the ability to *say so in a schema* - proto2 could only express it as an inline `group`, and proto3
removed the syntax entirely.

It is also usually the faster way to write. That, the recipes for both code-first and schema-first, and the
measurements are on their own page: **[delimited encoding (groups)](https://docs.protobuf-net.dev/delimited)**.

## See also

- [Delimited encoding (groups)](https://docs.protobuf-net.dev/delimited) - the `DELIMITED` feature in depth
- [Editions overview](https://protobuf.dev/editions/overview/) and
  [feature settings](https://protobuf.dev/editions/features/) on protobuf.dev
- [Edition 2023 language specification](https://protobuf.dev/reference/protobuf/edition-2023-spec/)
- [Generating code from `.proto` files](https://docs.protobuf-net.dev/contract_first)
- [Schema analysis tools](https://docs.protobuf-net.dev/schemas)
