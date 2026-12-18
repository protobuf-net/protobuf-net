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
3. **Parser.** Accept `"2026"`. Add 2026 to the feature defaults, and `enforce_proto_limits` to
   `ParsedFeatures`, `CheckFeatureUse` (targets: enum, message, field, oneof; introduced 2026) and the
   STYLE checks.
4. **Validation, each pinned by an error fixture that protoc 37.1 also rejects:** STYLE2026
   collisions, STRICT nested `export`, the four limits, and the opt-outs for each.
5. **Feature-support windows on ordinary options and extensions.** protoc errors on
   `cc_enable_arenas` in 2026 (removed) and on `(pb.file.cpp)`, `(pb.enumvalue.json)` and
   `(pb.csharp).nullable_reference_types` before 2026 (introduced). Today we check windows only for
   the built-in `features.*`. Doing this generally means reading `feature_support` off the option's
   `FieldDescriptorProto`, which also covers third-party options.
6. **Corpus.** Upstream migrated its top-level unittest protos to 2026 in v36.0. Bring in the 37.1
   copies of those already in `Schemas/google/protobuf`, plus any new 2026 test protos, so "parses
   like protoc" is proven on Google's own 2026 files rather than on ours.
7. **Codegen:** `(pb.csharp).nullable_reference_types`.
8. **Schema writer:** decide whether `ProtoSyntax` gains `Edition2026` (checklist).
9. **Docs:** `docs/editions.md` (2026 supported, and what is and is not enforced) and
   `feature-analysis.md`.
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

## Checklist: what we do not yet know what to do with

Each item gets a decision recorded here before the PR leaves draft.

- [ ] **`(pb.csharp).nullable_reference_types` against protogen's existing NRT output.** protogen already
      annotates. Does the feature turn on something we otherwise leave off, or do we already do it
      unconditionally, so that the feature only matters as "accepted, and agrees"? Also: Google's
      generator puts `#nullable enable annotations` at the top, so what does ours do for a file that
      says `false`?
- [ ] **`(pb.enumvalue.json).string`.** protobuf-net does no canonical JSON. Is it worth carrying into
      generated code at all (as an attribute? only as a comment?), or is parse-and-round-trip the
      whole answer, the same as `json_name`?
- [ ] **Schema writer and 2026.** Should `GetSchema(..., ProtoSyntax.Edition2026)` exist? A code-first
      model written as 2026 would have to obey STYLE2026 and STRICT, and .NET names are TitleCase, so
      the writer would have to emit the opt-outs or rename. Leaning: not in this PR.
- [ ] **Message parity.** protoc's message texts are not matched, only the decision. Keep that, or
      mirror protoc's wording for the new 2026 errors?
- [ ] **The `descriptor` field-name ban** is about collisions in *Google's* generated code. Ours
      escapes names, so it is protoc parity rather than protection. Enforce anyway (yes, for parity),
      but say so in the docs.
- [ ] **Limits and protogen's own output.** 1500 fields is far below anything protobuf-net breaks at.
      Parity says enforce it; is there any reason to go further, or to warn below the limit?
- [ ] **Value-level support windows.** Can `STYLE2026` or `STRICT` be *set explicitly* in a 2024 file?
      `STRICT` predates 2026 as a value. Check what protoc 37.1 does with
      `option features.enforce_naming_style = STYLE2026;` in a 2024 file before deciding.
- [ ] **Generic `feature_support` on options:** where the option's descriptor comes from (the embedded
      descriptor.proto, an imported file, a `.pb.cpp`-style feature extension), and whether third-party
      options declaring windows are checked too (protoc does check them).
