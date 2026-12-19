# Edition 2026: plan, and what we do not yet know

*Started 2026-12-18 on branch `editions-2026`, off `main`. Read `feature-analysis.md` first: it covers
2023 and 2024 and the machinery this builds on. This file covers only what 2026 adds.*

## Where upstream is

Edition 2026 has been **generally available since protoc v36.0** (2026-08-20). That release moved
both `ProtocMaximumEdition()` and `MaximumKnownEdition()` in `compiler/code_generator.h` from 2024
to 2026. Nothing after it has moved them again: v36.1, v36.2, v37.0, v37.1 (2026-12-18) and v38.0-rc1
all accept 2026 without `--experimental_editions`.

Google's announcement (protobuf.dev news, 2026-07-13) says: **"There is no new or removed grammar in
Edition 2026."** So 2026 is new defaults, one new core feature, and a handful of new options. The
grammar changes (`export`/`local`, `import option`) arrived in 2024.

## What 2026 changes, and the answer for each

| change | upstream | ours |
| --- | --- | --- |
| `edition = "2026"` | accepted from v36.0 | **was rejected** ("unknown edition") - accept |
| `enforce_naming_style` defaults to `STYLE2026` | 2024 rules, plus field and oneof names that collide in generated code: `has_x`/`get_x`/`set_x`/`clear_x`/`x_value` when `x` is a field or oneof of the same message, and any field named `descriptor` | **enforce**; also fix the 2024 gaps found on the way (below) |
| `default_symbol_visibility` defaults to `STRICT` | everything local by default, **and `export` on a nested type is an error**, except an exported enum nested in a `local` message whose only reserved range is `1 to max` (the "namespacing message") | references already treat STRICT as local; **add the nested-`export` rule** |
| `enforce_proto_limits` (new feature 9; `PROTO_LIMITS2026` from 2026) | at most 1500 fields per message, 1000 oneofs per message ("real" oneofs, not synthetic proto3-optional ones), 1200 fields per oneof, 1700 values per enum; opt out with `LEGACY_NO_EXPLICIT_LIMITS` | **enforce**; resolve, target-check and support-window-check it like the others |
| `cc_enable_arenas` removed in 2026 | `edition_removed: EDITION_2026` with a `removal_error` | **reject in 2026** - which needs feature-support windows on *ordinary options*, not only on `features.*` (below) |
| `(pb.csharp).nullable_reference_types` (new, `c_sharp_features.proto`) | opt-in; Google's C# generator emits `#nullable enable annotations` and annotates message-typed members | **map onto protogen's own NRT output** - this is the one new option that means something to our C# generator |
| `(pb.enumvalue.json).string` (new, `json_enumvalue_options.proto`) | a custom JSON string for an enum value, as `json_name` is for a field | parse and round-trip; see checklist |
| `(pb.file.cpp).namespace` (new, `cpp_file_options.proto`) | C++ only | parse and round-trip; nothing to generate |
| C++ options moved out of descriptor.proto | C++ only | nothing to do beyond the include set |

## Steps

1. **Bundled protoc 35.1 -> 37.1.** Done (`8ae0d1e4`). No churn: 643/643.
2. **Include set -> 37.1**, with `Descriptor.cs` and `CustomProtogenSerializer.Generated.cs`
   regenerated. Done (`d6e1b46f`). The four new option files are in the comparison corpus and match
   protoc: 651/651.
3. **Parser.** Done (`b927e42e`). Accept `"2026"`. Add 2026 to the feature defaults, and `enforce_proto_limits` to
   `ParsedFeatures`, `CheckFeatureUse` (targets: enum, message, field, oneof; introduced 2026) and the
   STYLE checks.
4. **Validation.** Done (`b927e42e`), each pinned by an error fixture that protoc 37.1 also rejects:** STYLE2026
   collisions, STRICT nested `export`, the four limits, and the opt-outs for each.
   `Edition2026ErrorTests` pins that each error fixture fails for its *own* reason, which the
   harness cannot (see "Message parity" below).
5. **Feature-support windows and targets on every option.** Done. protoc checks both for every
   option field set, at any depth, in every file including proto2 and proto3
   (`feature_resolver.cc` `ValidateSingleFeatureLifetimes`; `command_line_interface.cc`
   `ValidateTargetConstraintsRecursive`). We checked them only for the built-in `features.*`.
   - **Custom options and feature extensions** (`(pb.cpp)`, `(pb.java)`, `(pb.csharp)`,
     `(pb.file.cpp)`, a third party's own) are checked where they resolve, in `AppendOption`, from
     the `feature_support` and `targets` on the option's own `FieldDescriptorProto`. An enum *value*
     used as an option value is window-checked from its `EnumValueOptions.feature_support` (that is
     how `nest_in_file_class = LEGACY` is refused in 2024).
   - **Built-in options** do not resolve that way, so the two that declare a window
     (`java_multiple_files`, removed 2024; `cc_enable_arenas`, removed 2026) are a table in
     `EditionsValidation.cs`. `BuiltInOptionLifetimesMatchDescriptorProto` parses the embedded
     descriptor.proto and fails if the table drifts, so a refresh cannot silently stale it.
   - A deprecated window is a **warning**, as in protoc.
   - **Watch the stack**: `AppendOption` recurses once per segment of a dotted option path. With
     the checks inlined, `NestingDepthTests.DottedOptionPathAtTheLimitStillResolves` (100 segments)
     overflowed **net472 Debug** while net8.0 passed, so they live in `NoInlining` helpers. The
     margin there is thin; anything else added to `AppendOption`'s frame should go out of line too.
6. **Corpus.** Done. The 35 upstream test protos we carry in `Schemas/google/protobuf` were 2019
   copies (only `edition_unittest.proto` was newer); they are now the 37.1 copies, 14 of them on
   editions and 9 of those on 2026. Nothing is checked in against them - the harness compares with
   protoc live - so the refresh costs nothing but what it finds. It found seven parser bugs, all
   in proto2/editions syntax that predates 2026; see "Found by the corpus refresh" below.
7. **Codegen:** `(pb.csharp).nullable_reference_types`. **Decided (Marc, 2026-12-19): ignored on `main`**,
   honoured on `v4` after the forward merge (checklist). Found on
   2026-12-19: `main`, which this PR targets, emits no NRT annotations at all; that is B51 (the NRT
   rollout) and lives on `v4` only, where it is on by default (`EmitNullableReferenceTypes =
   IsEnabled("nrt", true)`) and file-wide. So on `main` there is nothing for the feature to switch.
8. **Schema writer:** decided, no `ProtoSyntax.Edition2026` in this PR. Nothing a code-first model can
   express needs 2026, and writing one as 2026 would mean emitting opt-outs (or renaming) to satisfy
   STYLE2026 and STRICT. Revisit if 2026 ever carries something a model needs.
9. **Docs:** done. `docs/editions.md` has an Edition 2026 section: the three new defaults, the opt-out for
   each at the scopes protoc allows (visibility is file-only, limits cannot be set on a file), and what
   happens to the new language options. `visibility2026_optout.proto` pins the one opt-out that had no
   fixture. `feature-analysis.md` now points here for 2026.
10. **After release:** protobuf-net.dev takes the new `protobuf-net.Reflection` package, and
    protoc.protobuf-net.dev bumps `PROTOC_VERSION` (currently 36.0, which already accepts 2026) to
    37.1, so the site's two engines agree. Both deploy.

## Found on the way: 2024 gaps that 2026 makes default

- `CheckName` returns early unless the resolved style is exactly `STYLE2024`, so **a `STYLE2026` file
  would get no naming checks at all**. It has to be "2024 or later".
- Our 2024 checks are looser than protoc's (`naming_style.cc`):
  - lower_snake_case and UPPER_SNAKE_CASE **reject bad underscores**: leading or trailing, or an
    underscore followed by anything that is not a letter (so `a__b` and `a_1` are both errors);
  - lower_snake_case **allows `.`**, which matters for the package check (protoc checks the whole
    package, and we check each segment);
  - TitleCase allows only ASCII letters and digits, where we allow anything without an `_`.

  The harness only says "protoc rejects, so we reject". It does not compare messages, which is how
  these went unnoticed. Each gets a fixture.

## Found by the corpus refresh

Each was protoc accepting something we rejected or encoded differently. None is 2026-specific; the
old copies simply never exercised them. Each is pinned by the upstream file named.

- **`extensions 2, 4;`** never parsed: after the comma, `ParseExtensionRange` consumed one token
  too many, swallowing the next range's start (`unittest.proto`).
- **`option features = { enum_type: CLOSED };`** - the aggregate form - unrolls to the name
  `[features, enum_type]`, which `TryParseFeature` never saw; the value landed as unknown bytes
  and the resolved features ignored it, so every check downstream ran on the wrong defaults
  (`unittest.proto`'s closed enums were "open enum must start at zero").
- **A field in a oneof did not inherit the oneof's features**, only the message's - so a oneof's
  `enforce_naming_style = STYLE_LEGACY` opt-out did not reach its fields
  (`unittest_preserve_unknown_enum*.proto`).
- **`import option` files were ordered after ordinary imports** in `--include_imports` output;
  protoc walks a top-level file's option imports first (`GetDescriptorSetFiles`)
  (`edition_unittest.proto`).
- **Text format's expanded `Any`**, `[type.googleapis.com/pkg.Type] { ... }`, did not parse. It is
  now written as the `Any` it stands for: the URL as field 1, the named message as field 2
  (`unittest_custom_options.proto`).
- **`-nan`** parsed on .NET Core and not on .NET Framework, so the same parser disagreed with
  itself across targets. And protoc writes the *positive* quiet NaN for both `nan` and `-nan`
  (`0x7FF8...`), where .NET's own NaN constants carry the sign bit - so `nan` had always written
  different bits from protoc, unnoticed because nothing compared it. `[default = -nan]` is
  normalised to `"nan"`, as protoc does. Pinned by `option_float_specials.proto`.
- **The option hive merged by spelling, not by field or by statement.** `(.pkg.opt).a`,
  `(pkg.opt).b` and `(opt).c` became three occurrences of one message where protoc writes one;
  and two statements setting a *repeated* message field merged into one element where protoc
  writes two. The hive is now keyed per statement, and siblings that resolve to the same
  non-repeated field are merged before anything recurses into them.

**The last two were hidden by an exemption, which is now gone.** `SchemaTests` skipped comparing
`unittest_custom_options.proto` at all, on the grounds that the encoders "choose slightly different
layouts for the same data". They did, and the difference was those two bugs. It now compares
byte-for-byte like every other file. Worth remembering when the next exemption looks reasonable.

## Checklist: what we do not yet know what to do with

Each item gets a decision recorded here before the PR leaves draft.

- [x] **`(pb.csharp).nullable_reference_types` against protogen's existing NRT output.** Decided (Marc,
      2026-12-19): on `main`, parsed, checked and ignored. On `v4`, **done 2026-12-19** (after the forward merge, #1421): a
      value the schema sets explicitly overrides the default in either direction, with `#nullable
      disable`/`restore` around a message or member that resolves differently from its file; where
      both the schema and the `nrt` generator option are explicit, the generator option wins, since
      whoever runs the generator knows the consuming project. Background: only `v4`'s protogen
      annotates (B51); `main`'s does not, so on `main` the honest answer is "parsed, checked, ignored".
      The real question is for `v4`, where annotation is on by default and file-wide, while Google's
      feature defaults to *false* and may be set per file, message or field. Options: (a) an explicitly
      set feature overrides the default either way, with `#nullable disable`/`restore` around a message
      or member that resolves differently from its file; (b) only an explicit `true` matters, since we
      annotate anyway; (c) follow Google, so a 2026 file is unannotated unless it asks. Also open:
      whether the `nrt` generator option or the schema wins when both are explicit.
      **As built on `v4`:** the precedence is explicit option > schema (file, then message, then field,
      either direction) > default. A build used to pass its compilation-inferred answer as `nrt`, which
      would have made every build "explicit"; it now passes it as `nrtdefault`, so only a person's
      `NullableReferenceType` (or protogen's `+nrt`) counts as explicit (Marc, 2026-12-19, choosing
      "schema overrides both ways" over "the schema can only turn annotations off"). The C# generator
      brackets a message or field that differs from its enclosing scope with `#nullable enable`/`disable`,
      and switches back by naming the enclosing state - `#nullable restore` would go to the project's
      setting. The feature is read by decoding `FeatureSet` extension 1004 as bytes
      (`Internal/CSharpFeatures.cs`), not through a contract: the AOT model behind protogen's own options
      only takes public types. Pinned by `BuildToolsUnitTests.NullableReferenceTypesOptionTests`, which
      compiles every variant with nullable warnings visible.

      **Found doing it:** BuildTools (and Legacy) embedded a hand-kept list of `.proto` files that had
      fallen 20 behind Reflection's glob - every `*_features.proto`, the 37.1 JSON/C++ option files, and
      `google/api` + `google/rpc` - so those imports worked in protogen and on the website but failed in a
      build. Both now embed by the same globs.
- [x] **`(pb.enumvalue.json).string`.** Decided (Marc, 2026-12-19): parse and round-trip only. Carrying it
      into generated code needs its own attribute, which is separate work. protobuf-net does no canonical JSON. Is it worth carrying into
      generated code at all (as an attribute? only as a comment?), or is parse-and-round-trip the
      whole answer, the same as `json_name`? Found 2026-12-19: the one JSON path we have, the
      generator's JSON half (`ProtoModelGenerator.ParseJson.cs`), names an enum value from
      `[ProtoEnum(Name = ...)]`. That is also the *schema* name protogen already emits, so it cannot
      carry a different JSON name without breaking schema export; it would need its own channel.
- [x] **Schema writer and 2026.** Not in this PR (step 8): a code-first model written as 2026 would have
      to obey STYLE2026 and STRICT, and .NET names are TitleCase, so the writer would have to emit the
      opt-outs or rename, for no gain.
- [x] **Message parity.** Decided: the harness keeps comparing the decision, not the text. New errors
      use protoc's wording where it is cheap to (the target, lifetime and duplicate-option checks do).
      Rewording the older checks to match is not this PR's work.
- [x] **The `descriptor` field-name ban** is about collisions in *Google's* generated code. Ours
      escapes names, so it is protoc parity rather than protection. Enforced for parity, and
      `docs/editions.md` says so: a schema is shared, so it has to pass everyone's generator.
- [x] **Limits and protogen's own output.** 1500 fields is far below anything protobuf-net breaks at.
      Decided: exactly protoc's limits, no warning below them. Anything stricter would reject schemas
      protoc accepts.
- [x] **Value-level support windows on core features.** protoc 37.1 *accepts*
      `option features.enforce_naming_style = STYLE2026;` in a 2024 file and enforces it (a
      collision there is an error): the core feature enums' values carry no window. Pinned by
      `style2026_in_2024.proto` and `errors/e2024_style2026_collision.proto`. Values that *do* carry
      a window (`(pb.java).nest_in_file_class = LEGACY`) are checked; see step 5.
- [x] **Generic `feature_support` on options.** Read off the option's own descriptor, wherever it was
      declared; third-party options are checked too, as protoc does. See step 5.
- [x] **A non-repeated option field set twice.** Probed 2026-12-19, and we were lenient where protoc
      is not; now fixed (`OptionSpecifiedMultipleTimes`, `OptionAlreadySet`). protoc's two rules:
      inside one `{ }` block a non-repeated field may appear once, scalar or message; and a statement
      may not *end* on a non-repeated field something earlier already set, while passing *through*
      one merges. So `(h) = { sub { x: 1 } }` then `(h).sub.y = 2` is fine, the reverse order is
      not, and two whole `(h) = { ... }` statements are not. A repeated field takes one element per
      occurrence either way. Seven rejections in `editions/errors/e2_option_dup_*` (each pinned to
      its error code) and five acceptances in `option_dup_*`. This was not 2026-specific: proto2 and
      proto3 files were equally affected, so a schema protoc already rejected may now fail here too.
- [x] **Message parity, again:** folded into the decision above.
