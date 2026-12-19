# Gaps and their decisions

**One reviewable place.** Every known gap, with a *decision* against it rather than just an
absence — an unrecorded gap reads as an oversight, and gets re-discovered and re-argued.

Detail lives in the linked documents; this file is the index and the verdict. Status meanings:

| status | means |
| --- | --- |
| **won't do** | decided against, with a reason. Reopen only on new evidence (a consumer asking) |
| **deferred** | wanted, not now; the reason is about ordering or risk, not merit |
| **open** | needs a human decision, and is blocking nothing until it gets one |
| **next** | agreed, unstarted |

This file lives on **`v4`** — the writer/schema stack collapsed onto it on 2026-08-14 — and on
whatever sub-branch is currently in flight off it. **As of 2026-12-16 there is no such sub-branch**:
`nrt-core` merged (#1360, 2026-12-15), so `v4` is the only answer.

*(It has now asserted the wrong branch **twice** — first `writer-buffer-core`, then
`aot-schema-model` after the stack collapsed — and `AGENTS.md`'s index repeated the error
independently. Recorded rather than quietly corrected, because a document stating where it lives,
wrongly, is precisely the staleness this file exists to prevent. **If you move this file or cut a
branch, this paragraph is the one to re-read.**)*

---

## A. What the AOT generator cannot serialize

Two, both niche, both **decided: keep omitting** (Marc, 2026-08-14). Each is refused with a
diagnostic naming the reason, so a consumer meeting one is told rather than left guessing.

| gap | status | reasoning |
| --- | --- | --- |
| a **collection as a map key** — `Dictionary<List<int>, string>` | **won't do** | Arguably invalid rather than merely unsupported: the BCL immutable collections have no *intrinsic structural equality* (`ImmutableArray<T>` compares its underlying array **by reference**, `ImmutableList<T>`/`ImmutableHashSet<T>` do not override at all), so such a dictionary misses an equal-but-distinct key **before serialization enters into it**. protobuf-net's own *compiled* path throws on it too, so the reference behaviour to copy — if it is ever built — is the **reflection** path. Note the scenario is not automatically a mistake: a composite identity key is ordinary in generator-shaped code, and this very codebase keys its incremental cache on an `EquatableArray<T>` for exactly that reason. Supplying an `IEqualityComparer` does not rescue a round-trip either, because protobuf-net **constructs the collection itself** (`ActivatorCreate`), so the comparer is not carried across; the only shape that really works is a key type whose own equality is structural |
| a **hand-written serializer as a map key or value**, where its category is scalar or unknown | **won't do** | **Zero occurrences in a 1,392-contract corpus.** The unary and collection forms both defer the category to the serializer at run time and a map plausibly could too — `MapSerializer` calls `InheritFrom` on each side exactly as the repeated one does — so it is unbuilt rather than impossible, and is a morning's work if anyone asks. **The *collection* form was refused on a wrong premise, which is worth remembering:** the claim was that an element cannot defer because its wire type is baked into the collection's features at the call site — it is baked in only because we chose to bake it in. `WriteRepeated`/`ReadRepeated` both call `features.InheritFrom(serializer.Features)`, which fills in category and wire type *precisely when they were not specified*, so stating no wire type and passing the element serializer defers exactly as `WriteAny` does. Emitting the message form regardless is what produced `Invalid wire-type String` on `Issue1083`'s `List<WrappingStruct>` |

Everything else the generator refuses is a **match** with protobuf-net rather than a shortfall —
it throws for those shapes too. That table is in `AGENTS.md` → "Telling our gaps from
protobuf-net's", and the distinction matters: those refusals lower the coverage sweep's "%
emitted" while *raising* correctness.

## B. Writer arc — parked work

The reasoning is here rather than in `notes/nano-writer.md`, which keeps the *findings* (what was
tried, measured and reverted) but no longer carries a to-do list.

### B1. Packed writes — **LANDED on the raw path (3.4×–32×); both `DataFormat` arms landed too. What remains: a zigzag write blit, B21 tier 2, and the narrow kinds**

**2026-08-15, second update.** The work moved to where it belongs and the numbers changed
completely. `RepeatedSerializer`'s fast paths were **backed out** (classic is the control - see
AGENTS.md, "Don't improve the legacy library or ref-emit"), and the packed primitives are now a raw
`ProtoWriter.State` surface the generator calls directly. Against a pristine classic baseline:
bool **32×**, floating point **13.6×**, enum **7.8×**, unsigned varint **4.0×**, signed **3.4×**.

The larger prize was never the throughput, though: `IsPacked` used to make a member
**measure-blocked**, which by the fixed-point rule removed its whole contract - and every contract
referencing it - from measure-first. That cascade is closed for these shapes.

**Both `DataFormat` arms have since landed too**, so all seven categories are on the raw path -
`FixedSize` at **13.0x** and `ZigZag` at **1.5x**. (The earlier note here recorded those two as
~6-10% *slower* under the raw model; that was an artefact of their being the only non-raw contracts
inside a raw model, and it disappeared when they joined. Nothing was ever wrong with the raw
writer.)

**What is left**, in order: a zigzag write blit (its measure is already vectorised, but the write is
still per element, which is the whole of the gap between 1.5x and the others); B21 tier 2, writing
without per-element room checks now that the length is known exactly; and the **narrow kinds**
(`sbyte`/`byte`/`short`/`ushort`/`char`) - which this previously called "the narrow *varint* kinds",
implying the non-varint ones were done. They are not, and the two cases differ:

| | wire form | why it is out | tractable? |
| --- | --- | --- | --- |
| narrow, default/zigzag | varint | a span pun reinterprets bytes, so a 1-2 byte element cannot become a 4-byte one; and a varint needs per-element encoding regardless, so there is no blit to reach for | least |
| narrow, `FixedSize` | **`Fixed32`** | this is a **widen**, not a pun: 2 CLR bytes become 4 wire bytes | **most** - `Vector.Widen` is the exact inverse of the `Vector.Narrow` the blit already uses, and is in the same portable `Vector<T>` family |

`FixedSize` on these is legal and not obscure: `byte`, `sbyte`, `short` and `ushort` all pass
**width 32** to `ValueMember.GetIntWireType`, so they land on `Fixed32`. **`char` is the exception** -
it hard-codes `WireType.Varint` and ignores `DataFormat` altogether, so there is no non-varint
`char` to support.

So the narrow `FixedSize` column is a widen-then-blit, which is a smaller piece of work than the
narrow varint column and worth doing first if either is done. Sign matters and `Vector.Widen`
handles it by overload: `short` sign-extends to `int`, `ushort` zero-extends to `uint`.


**Status, 2026-08-15.** Tier 1 of B21 has landed for all four varint element types (see B21), and
the two remaining premises recorded here were both checked rather than carried forward:

- **"enums are never packed, because `EnumSerializer` is not an `IMeasuringSerializer`" — FALSE.**
  They are packed, and always were; `PackedBlockCopyTests.PackedEnumsAreActuallyPacked` pins the
  bytes. `TypeHelper.CanBePacked` returns true for `IsEnum` outright, and the *concrete*
  `EnumSerializer<TEnum, TRaw>` implements `IMeasuringSerializer<TEnum>` — only the public abstract
  base does not, and the gate tests the instance. The real gap is smaller: a packed enum does not
  reach the fast varint arms (they match `typeof(T) == typeof(uint)` and an enum is none of them),
  so it pays an enumerator step and a virtual write per element — 2.54 ns/element against 1.74 for
  `uint32`. Routing it through the underlying-type pun is the fix, and it is worth doing.
- **"~1 µs per member blocks further packed work" — RETRACTED.** It is ~10 ns; the figure was a
  total divided by a member count. See `notes/packed-writes.md`, which carries the measurement and
  the methodology lesson.


This was "the sharpest item, the only one suspected of being a live bug". Three checks say the
premise does not hold up, and none of them needed new code:

**1. `IsPacked` IS supported, contrary to `AGENTS.md`.** `ListOptions.input.cs` carries five
`IsPacked = true` members, and we emit `WireTypeVarint` **without** `OptionPackedDisabled` for
them — byte-identical to `ListOptions.reference.cs`, and the differential has been comparing them
all along. The claim that "we always emit the disabled form" was simply out of date.

**2. Packing is the WRITER'S FREE CHOICE** (Marc), and the spec says so in as many words —
[the encoding guide](https://protobuf.dev/programming-guides/encoding/#packed), read 2026-08-14:
*"Protocol buffer parsers must be able to parse repeated fields that were compiled as `packed` as
if they were not packed, and vice versa."* **Declining to pack is therefore never a wire bug** —
which removes the whole category this item was filed under.

Three further points from that page, all load-bearing somewhere:

- **only repeated primitive numeric types may be packed** — those using `VARINT`, `I32` or `I64`,
  which includes enums and excludes `string`/`bytes`;
- **parsers must accept *multiple* packed records for one field and concatenate the payloads** —
  which is what `RepeatedFieldOccurrencesMergeIdentically` already exercises by concatenating
  sample payloads;
- **the page is silent on empty/zero-length packed fields.** So `WriteZeroLengthPackedHeader` is a
  permitted choice rather than a requirement, and either form is readable — meaning the original
  "disagreement" would be a byte difference from ref-emit, not an interop problem. That is a much
  weaker thing than the item claimed.

**3. protobuf-net packs only when it can cheaply size the elements.**
`RepeatedSerializer.Write` takes the packed branch only when
`serializer is IMeasuringSerializer<TItem>`. `EnumSerializer<TEnum>` implements
`ISerializer<TEnum>` and `ISerializer<TEnum?>` but **not** the measuring interface — so a repeated
enum is *never* packed by protobuf-net, on either path, even though `TypeHelper.CanBePacked`
returns true for enums. Both paths fall through to the unpacked loop identically, so there is
nothing to disagree about.

So the original observation — "an empty packed collection emits a zero-length field where ref-emit
writes nothing" — needs reproducing before it is believed. It may have come from one specific
configuration rather than being general, and the attribution to `IsPacked` being unsupported is
definitely wrong.

**What genuinely remains** is the *opportunity*, not a bug: making enums (and other kinds) packable
by giving them measuring serializers, which is a size win on the wire and the thing B19's
vectorised sizing would serve. That is worth doing on its own merits — but it is optional
behaviour, not a correctness fix, and it should be measured rather than assumed.

Note also that `descriptor.proto` **does** use `[packed = true]` — on `SourceCodeInfo.Location`'s
`path` and `span` — but source info is normally stripped, so the benchmark payload carries none.
Any packed work needs a **bespoke payload** for both correctness and performance (Marc); the
census already predicts the descriptor set would show nothing.

Packed repeated writes generally belong with it: the write needs the zero-length-header model
option and a per-element measure, the `MemoryMarshal` block trick for fixed widths is recorded in
`notes/nano-writer.md`'s checklist, and `IMeasuringSerializer` is already implemented by
measurable contracts, which is what the packed engine keys on.

**It is also the one thing that would reopen the varint/tag micro-optimisation line**, since
packed measures per *element* rather than per message — five flat results there assumed the
current op mix. The strategy matrix in `src/NanoBench/VarintMeasureResults.md` is already built,
so that re-test is cheap.

### B1 addendum: what the packed code actually says (2026-08-14)

Gathered while starting B1, and it may **invert** what B1 states above — flagged rather than
corrected, because it has not been verified end to end yet.

`RepeatedSerializer.WritePacked` accepts `Fixed32` (count×4), `Fixed64` (count×8) and
`Varint`/`SignedVarint` (measured per element), and throws for anything else. So the packable set
is the protobuf one — **enums pack**, being varint, which is why protogen marks a repeated enum
`IsPacked = true` (Marc asked; the answer is yes).

The decision site reads:

```csharp
if (TypeHelper<TItem>.CanBePacked && !features.IsPackedDisabled()
    && (count == 0 || count > 1) && serializer is IMeasuringSerializer<TItem> measurer)
{
    if (count == 0) WriteZeroLengthPackedHeader(ref state, fieldNumber);
    else WritePacked(...);
}
```

So the runtime **does** write a zero-length header for an empty *packed* collection. B1 above says
we emit a zero-length field "where ref-emit writes nothing" — that looks backwards: the difference
is more likely that **we never enable packing at all** (`AGENTS.md`: the `IsPacked` argument "is not
supported yet, so we always emit the disabled form"), so our empty collection writes nothing while a
genuinely packed one writes the header. Same disagreement, opposite attribution — and the fix is
"support `IsPacked`", not "stop writing a header".

**Verify before building.** Both directions are cheap to test and the wrong attribution would send
the work the wrong way.

### B2. Skip the depth check on leaf contracts — deferred

A contract with no message-typed members cannot recurse, so its `if (--depth < 0)` can never
usefully fire. Correct in principle — the check bounds unbounded recursion rather than enforcing
an exact depth, and every level that *can* nest still checks.

Deferred on ratio, not merit: it removes one predictable never-taken compare, five consecutive
micro-optimisations in this area have measured flat, and **a wrong "can this contract reach
itself" predicate is a process-killing stack overflow rather than a wrong byte** — which was a
real bug on this branch, fixed earlier in the arc. Measure the ceiling by hand first, on a
leaf-heavy measure-only row; run `MeasureRecursionTests` explicitly if it is ever built.

### B3. Pooled-state retention: audit the rest of Core — deferred

The length caches established a pattern that recurs: pooled state that is `Clear()`ed but whose
**capacity** is either discarded (churn — was 22 KB/op and 7–12%) or kept (hogging ~10× the
payload forever). Leads already found:

- `NetObjectCache`'s `FEAT_DYNAMIC_REF` collections are `Clear()`ed with **no** `TrimExcess`, i.e.
  already on the hogging side;
- `StreamProtoWriter.ioBuffer` grows to hold an entire payload because `flushLock` forbids
  flushing mid-sub-item, then goes back to `ArrayPool` — check it is not above the bucket limit,
  where it would be *dropped* rather than pooled;
- `ReadBufferT` does the same dance on the READ side, which this arc has never measured.

Whatever policy the length caches got should be applied once, to all of them — one mechanism, not
five.

### B4. `Pool<T>` and `BufferPool` want dedicated investigation — deferred

Marc's read is that both are early code that never evolved, and a first look supports it.
`Pool<T>` is the multiplier under every other retention question: a **`[ThreadStatic]`** slot
holds one instance *per thread, forever* — so a thread that serialized once keeps a writer, its
`NetObjectCache` and both length caches for that thread's life — plus a `Queue<T>` capped at a
magic `POOL_SIZE = 20` under a plain lock, **never trimmed**. Any per-writer retention is
therefore *(threads + 20)* copies that nothing reclaims.

`BufferPool` is now a thin `ArrayPool<byte>.Shared` wrapper, where three things stand out:
`ArrayPool` does not pool arrays above 1 MB at all (allocates on rent, drops on return), so the
`ioBuffer`-grows-to-hold-the-payload case is pure churn above that; `Return` is called without
`clearArray`, so buffers come back with stale bytes; and `GetCachedBuffer(...) ?? new byte[...]`
is a dead fallback, since `Rent` never returns null.

### B5. Counting mode for mixed contracts — deferred

Legacy-mode members measured via the classic body against the null writer, landing in the same
length cache — which now lives on `NetObjectCache`, shared with the sidecar and the `MeasureState`
hand-off, so the landing spot is already right.

### B6. ~~Maps measure-first~~ — **CLOSED 2026-08-23: scalar/string, ENUM and MESSAGE sides all measure**

**Built.** A map's size is arithmetic even though its write stays on `MapSerializer.WriteMap` —
measure and write eligibility are independent, as they already are for a repeated BCL member. So a
map member stops blocking, and its contract keeps measure-first rather than dragging itself and
every referrer onto write-to-count.

The shape, read off `KeyValuePairSerializer.Write` rather than assumed:

```
per pair: memberTag + varint(entry) + entry
where     entry = (key non-trivial   ? 1 + keyBody   : 0)
                + (value non-trivial ? 1 + valueBody : 0)
```

The guards are the non-obvious half. **The entry is always emitted, even when empty** (`tag + 0x00`)
— it is the pair's *contents* that are conditional, not the pair. Each side is tested
**independently** via `HasNonTrivialValue`, so a default key or value gives a half-entry. And
**`string` is non-trivial when merely non-null** — an empty string *is* written ("we write `""` for
compat") — so it measures as a present zero-length field. Both inner tags fold to one byte, the
field numbers being 1 and 2.

**Scoped**: scalar and string sides, default formats. Enum sides (the underlying scalar needs a
cast) and message values (a nested `Measure_` with a **null** slot buffer, since the write consumes
no slots) are follow-ups, not obstacles.

**The corpus caught the one real mistake instantly**: `ValueKind` is the *element's* kind for a
repeated value, so `Dictionary<int, List<int>>` reported `Int32` and the measure emitted
`pair.Value != 0` against a `List<int>`. `ValueSerializerFactory` is the marker for a model-resolved
value and now excludes it.

`MapMeasure.input.cs` exists because `Map.input.cs` structurally cannot cover this — it carries a
message-valued map, which is unmeasurable, and one blocked member takes the whole contract, so no
map measure was ever emitted there. The corpus exercises the new path 62 times; the fixture makes it
reviewable and gives it a fast guard.


Entry = one KV sub-message; both sides already have measure forms for the native kinds.


#### Enum map sides — DONE 2026-08-22; message VALUES investigated and blocked

An enum side is the underlying scalar on the wire plus a cast, which is what the old comment here
predicted. One thing it did not predict, and it is the same trap the lone null-wrapped enum sprang:

**an enum map side is written even when ZERO.** Probed — `{1:None}` is `0A-04-08-01-10-00`, and
`{None:1}` is `0A-04-08-00-10-01`, where a plain `int` of 0 is omitted from the entry entirely.
`KeyValuePairSerializer.Write` asks `HasNonTrivialValue`, and `EnumSerializer` supplies no
`IValueChecker`, so the "non-null is non-trivial" default applies. So the enum arm carries **no
guard at all**, and reusing the scalar guard would have measured short for exactly the zero case.

**Message VALUES were built and backed out**, and the evidence is worth keeping because the shape
looks trivially adjacent to the enum one:

- with message values admitted, the corpus went from **0 mismatches to 12–13**, every one of them a
  wrong **length prefix** rather than wrong content: same total payload, one differing byte, the
  generated prefix consistently *shorter*. Removing message values alone took it back to 0, so the
  enum half is independently clean;
- **the cause is NOT established.** A first note here blamed null map values and cited B43. That was
  wrong, and checking beat reasoning again: a fixture with `Dictionary<int, Leaf>` containing a null
  value **serializes byte-identically** in both models, with message-value measurement enabled *or*
  disabled. B43 is a *read* collapse for string values and has nothing to do with a short prefix on
  write;
- what is known is only the correlation: enabling the arm produces short prefixes on ~12 corpus
  contracts, and no hand-written fixture reproduces it yet. The next step is to build a fixture that
  does — `PBN_DUMP` gets the emitted measure for a named contract, and the failing ones are listed
  in `notes/aot/differential.md` after a run with the arm re-enabled.

#### DIAGNOSED AND FIXED 2026-08-23 — and it was neither the arithmetic nor maps

The map measure was correct all along; reading the emitted source confirmed it term by term. **The
bug was `RawLengthBuffer.SeekTo` discarding the previous read cursor, and it belonged to
re-entrancy rather than to maps.**

A message map value is written by the stateful `MapSerializer`, which calls back into
`ISerializer<T>.Write` — and by then the **caller** is part-way through consuming its own run on
that same shared buffer. The callee ran its own measure prologue (`Mark`, measure, `SeekTo`) and
left the cursor inside its nested run, so the caller's next `Next()` returned one of the *callee's*
lengths. Hence a wrong length prefix on a sibling written **after** the re-entrant member, with the
total payload unchanged — precisely the reported shape, including the two cases that were *longer*
rather than shorter, which no "we forgot to add something" theory ever explained.

`SeekTo` returns the prior cursor now, and both re-entrant entry points — `ISerializer.Write` and
`WriteSubType` — restore it. **This was never specific to maps**: any measure-first target reached
through the stateful engine had it, and message-valued maps were merely the shape that made it
reachable.

**What actually cracked it was tooling, not insight**, which is worth recording because two previous
sittings reasoned about it instead:

- `PBN_SOURCE=1` dumps the whole generated corpus source **even when it compiles**. `PBN_DUMP`'s
  14-line window is fine for a signature and useless for a method longer than that, and the
  on-failure dump is unreachable when the problem is wrong *bytes*;
- the 12 failures are **all in the schema-generated half** — `PBN_NO_SCHEMAS=1` gives 1357 compared
  and 0 differ. That is why no hand-written fixture ever reproduced it, and it pointed at what those
  DTOs have that the hand-written corpus does not;
- reproducing it needs **both** a map whose value type reserves slots of its own **and** a
  slot-reading member after the map in field order. `MapMeasure` now carries both; with either half
  alone the fixture stays green, which is exactly why the first two attempts at a fixture said
  nothing at all.

#### Measured 2026-08-23, because B41 stage 1 earned the suspicion

The worry was explicit and worth stating before the numbers: a map's **write stays on the stateful
`MapSerializer` whatever we do**, so a contract holding a message-valued map now walks each value
arithmetically for its own length prefix and the engine asks `IMeasuringSerializer` again per value
when writing it. That is the exact shape that made B41 stage 1 a regression while passing every gate.

`MapValueMeasureBenchmarks` (new), like-for-like against the same generator with only the
message-value clause removed:

| shape (generated, 1 entry) | arm off | arm on | |
| --- | ---: | ---: | --- |
| carrier at the ROOT, 2 other members | 1.133 µs | 1.145 µs | flat |
| carrier at the ROOT, 26 other members | 1.631 µs | 1.690 µs | −3.6% (0.9% on a second run: noise) |
| **carrier NESTED one level** | 1.632 µs, **129 B** | **1.368 µs, 89 B** | **−16%, −40 B** |

**Keep it.** The nested case is the one that occurs — every corpus contract this arm touches is a
`.proto` DTO nested inside another — and the allocation drop is the clean signal, since 129 B → 89 B
is a path change rather than run-to-run variance.

**Why the root is flat, which is worth understanding rather than shrugging at:** at the root nothing
needs a length, and a contract can be raw-**writing** without being **measurable** (its scalars were
already going raw before this). So making the carrier measurable buys its own members nothing there;
the cascade is for **referrers**, which is what the nested row measures. Two earlier attempts at this
benchmark measured only root shapes and reported "flat" - the same mistake B41 stage 1 made, caught
here by asking why rather than accepting the number.

#### A second, independent bug fell out of the same fixture

A nullable map side measured as `pair.Value != 0` — a **lifted** comparison, where `null != 0` is
**true**. So the guard admitted a null entry and the cast beneath it threw *"Nullable object must
have a value"*. Both guard and body now go through `GetValueOrDefault()`, collapsing null and zero
exactly as the runtime's `HasNonTrivialValue` does.

It was **latent rather than absent**, and the mechanism is worth knowing: `Lookup` had no message
member, so it was not a slot consumer, so its `ISerializer.Write` carried no measure prologue and
`Measure_` was never reached on the root path at all. Adding one message member to the fixture
executed a method that had been emitted-but-unrun. The fixture comment asserting that `!= 0` "is
false for null" was simply wrong, and is corrected.

Still out beyond that: a message **key** (the write path refuses one too), and any non-default
key/value format.

### B7. The presized lease (buffer core step 3) — parked

Built, measured neutral in both directions on every destination, and parked. The only route that
knows the total up front is the one path where that knowledge is already paid for many times over.

### B8. `ProtoFileGenerator` is not incremental — deferred

An `ISourceGenerator` with an empty `Initialize`, so it re-parses every schema on **every**
compilation — continuously, while typing. Fixing it would remove that *and* make one shared parse
feeding both the DTO and model emissions possible, which is the only way to remove the schema
path's double parse (see C9).

### B9. ~~Callback context shapes in the AOT generator~~ — **CLOSED 2026-08-22**

Closed as a by-product of B42's callback work rather than on its own: `ISerializationContext` is now
an accepted callback signature, which it had to be, because it is the only flavour carrying the
context *object* and so the only one `ProtoWriter.IsMeasuring` can be asked about — and a
measure-first contract fires before-serialization in **both** passes. Denying it would have meant
firing twice with no way to tell the passes apart, which is worse than the refusal this entry
described.

The coverage this entry asked for is in `Callbacks.input.cs`:

- **a mixed model** — `Hooked` (no parameter), `Standard` (`StreamingContext`), `Watched`
  (`ISerializationContext`), `AfterOnly` (only one of the four points);
- **one contract whose callbacks differ from each other** — `Mixed`, whose four take three shapes;
- **the cross-check between the four implementations.** The differential compares each against
  `RuntimeTypeModel`, so `CallbackSet.CheckCallbackParameters`, the reflection invoker, ref-emit and
  the generator must agree on the accepted set for it to pass. They demonstrably disagreed once, and
  that is what this pins.

Original entry follows, for the reasoning.
**Original:**

Closes a gap this arc created: `ISerializationContext` works on the runtime paths, but the
generator accepts only "no parameter" or `StreamingContext`, so a contract whose callback takes
`ISerializationContext` is **dropped** — denying `ProtoWriter.IsMeasuring` to exactly the AOT
consumer who wants it. Should cover mixed models (different contracts in one model using
different shapes; one contract whose four callbacks differ) and cross-check that the validator,
the reflection invoker, the ref-emit path and the generator agree on the accepted set. They
demonstrably disagreed once already.

### B10. The reflection callback path allocates three times per invocation — deferred

For any callback with a parameter: `GetParameters()` returns a fresh array every call, plus the
`object[]` args, plus a box for `StreamingContext`. The shapes are fixed at registration, so it
resolves to a cached plan or delegate. No-emit path only; ref-emit and generated are already clean.

### B11. Direct emit — deferred

The remaining native-AOT warnings need the reflective paths not to exist on the AOT route at all.
**The warning count is now a poor motivation**: those warnings are correct, about code that does
reflect. The real arguments are one less layer of indirection on the generated path, and possibly
size — get a size estimate first.

### B12. An intermittent net472 test failure — **harness made self-diagnosing 2026-08-22; two fresh sightings 2026-08-23 point somewhere else entirely**

#### 2026-08-23: it is not only `Examples`, and the conditions are now much sharper

Two sightings in one session, and **both were in `protobuf-net.Test`, not `Examples`** — which the
entry below does not consider at all, since it was written around `PEVerify` and
`Compile(name, path)`. What was observed, and it is consistent across both:

- **only in the full two-TFM run.** `dotnet test` (net8.0 + net472 together) reported
  `Failed: 1` on the net472 leg twice; the net8.0 leg passed both times, and **net472 run alone
  passed** (1579/1584), as did a repeat of the two-TFM run;
- **never named.** The default console verbosity prints no test name for it, and by the time
  `--logger "console;verbosity=detailed"` was attached it had stopped reproducing. That is the one
  thing to fix on the next sighting: **run with `--logger trx` and read the result file**, which
  names failures whether or not the console does.

**The suspicion, recorded as a suspicion:** this suite contains timing-sensitive concurrency tests —
`ProtoBuf.unittest.Meta.LockContention.MultipleDeserializeCallsShouldNotContend` took **13 seconds**
in the run above, and `ThreadRace.TestDeserializeModelFromRoot` 800ms — and it carries known
global-state hazards, `Issue588.CanSwapDefaultModel` being skipped with the reason *"concurrency
means that this is really harmful to the other tests"*. A "should not contend" assertion is exactly
what a loaded machine breaks, and both sightings happened on a machine that was also running native
publishes and benchmarks. That would also explain why the net472 leg is the one that suffers: it is
the slower host, and it runs concurrently with net8.0.

**Not proven, and deliberately not fixed on a guess** - relaxing a contention assertion to quiet a
flake is how a real regression gets hidden. The next sighting needs the trx.

#### The original entry: an intermittent `Examples` failure on net472

Seen twice in full-traversal runs, never reproducible standalone, never captured by name.
Everything points at `PEVerify.AssertValid`: it shells out to `PEVerify.exe` with a **20-second
timeout** (`src/Examples/PEVerify.cs`), it is inside `#if !COREFX` so it is net472-only, and a
subprocess timeout is exactly what contention in a full run would trip. Tied to
`Compile(name, path)`, so no AOT path can reach it.

**What was actually done, since the failure cannot be chased directly:** the harness was throwing
its own evidence away, which is most of why two sightings produced nothing. It now

- **captures the child's stdout and stderr** and reports them on a non-zero exit, where before a
  genuine verification failure said only *"expected 0, actual 1"* and named nothing;
- **reads those asynchronously**, so a chatty child cannot fill its pipe and deadlock the wait —
  which would itself have looked like the timeout being blamed;
- allows **120s** rather than 20, overridable with `PBN_PEVERIFY_TIMEOUT`, because the cost of being
  wrong here is an unreproducible red build rather than a slow one (a passing run exits in well
  under a second);
- says on timeout that it is a **contention symptom rather than invalid IL**, so a future sighting
  is classified at the point it happens rather than argued about afterwards.

This is deliberately *not* recorded as a fix. The cause is still unproven, and if the theory is
wrong the next sighting will now say so.
### B13. ~~`ThrowUnexpectedSubtype` on every write~~ — **settled: it costs ~0.6%**

Raised by Marc, 2026-08-14: the generated writer emits
`global::ProtoBuf.Meta.TypeModel.ThrowUnexpectedSubtype(value)` for **every non-sealed reference
contract, on every write**, and that looks like convenience rather than good code. It is the
widest single call in the emitted output.

It is also unavoidable for schema-sourced models as things stand: **protogen emits `partial class`
and never `sealed`** — the `partial` is the consumer's extension point — and structs, `sealed` and
`IgnoreUnknownSubTypes` are the only three elisions. So the entire descriptor tree pays it.

`src/NanoBench/SubtypeCheckBenchmarks.cs` measures both shapes. 4,096 checks, net10.0.

**The exact case** (no hierarchy — and per Marc, this is the *only* case `.proto` traffic takes,
since proto has no inheritance):

| arm | mean | per op |
| --- | ---: | ---: |
| shipped `ThrowUnexpectedSubtype(value)` | 1.570 µs | 0.383 ns |
| inline `GetType() != typeof(T)`, null-tolerant | 1.542 µs | 0.376 ns |
| inline, no null guard | 1.182 µs | 0.289 ns |

**The hypothesis was refuted, and it is worth recording why it was plausible.** The helper is
generic and `where T : class`, so every reference instantiation shares one body over `__Canon`;
in shared code `typeof(T)` is a generic-dictionary lookup, which is exactly what defeats RyuJIT's
folding of `obj.GetType() == typeof(Constant)` into a method-table compare. If that were
happening, shipped would be far worse than **1.8%** off the inline form. It is not: the JIT
inlines the helper and recovers the exact type. The shipped call is already ~1.3 cycles.

The *only* real difference is the **null guard** — and that is a semantic question, not a codegen
one. `ThrowUnexpectedSubtype` deliberately returns quietly for a null.

**The hierarchy case**, and every alternative loses at realistic data:

| arm | 0% sub-types | 25% | 100% |
| --- | ---: | ---: | ---: |
| shipped (`IsSubType` + `is` chain) | **1.747 µs** | **3.986 µs** | 8.415 µs |
| exact-type `if`/`else if` chain | 3.953 (2.27×) | 5.208 (1.31×) | **6.719 (0.80×)** |
| branchless `\|` membership | 7.029 (**4.03×**) | 7.150 (1.79×) | 7.474 (0.89×) |
| `switch` + `when` (exact) | 4.688 (2.69×) | 5.962 (1.50×) | 7.876 (0.94×) |
| static table scan | 4.743 (2.72×) | 6.518 (1.64×) | 7.139 (0.85×) |

The shipped shape wins because **`IsSubType` short-circuits**: one exact-type test and the chain
is skipped entirely. Every alternative pays the whole matrix up front, and the non-short-circuit
`\|` form pays it hardest — 4× the baseline on the data real models actually have. They only win
at 100% sub-types, which nothing looks like. **Decision: leave the hierarchy shape alone.**

(The `is` chain's correctness does depend on ordering — `is` is subtype-inclusive, so a
most-derived-first order is load-bearing and invisible locally. That is a *readability* argument
for the exact forms, not a performance one, and it is not worth 2.3×.)

#### So the lever is `sealed`, which deletes the check rather than shaving it

Two routes, both Marc's, and they compose:

1. **A protogen option to emit `sealed`** — there are already custom options and a pre-registered
   official options key to hang it on. Opt-in, so it breaks nobody.
2. **Seal our own generated descriptor DTOs**, on the grounds that this is a major.
   **Checked: nothing in the repo derives from any of them.** The hand-written `partial` halves in
   `Parsers.cs` add *interfaces* (`ISchemaObject`, `IType`, `IMessage`, `IReserved<,>`), which is
   fully compatible with `sealed`. The exposure is external consumers who subclass — real, but a
   major is where that is paid.

**Expected size, stated as the upper bound it is:** ~600 messages in the descriptor payload
(the census counts 608 length prefixes) × 0.383 ns ≈ **230 ns against a ~10.3 µs serialize, so
~2%**. Worth having, not transformative — and this arc has now had **six** micro-wins that did not
transfer, so it is not real until it is measured in situ.

#### `IgnoreUnknownSubTypes` is already fully encoded (Marc, 2026-08-14)

Asked whether the concept exists rather than assuming: **it does, end to end, and nothing needs
building.** `ProtoContractAttribute.IgnoreUnknownSubTypes` (`TypeOptions` flag 512) ->
`ProtoModelGenerator.Parse.cs:529` -> `ProtoContractPlan.IgnoreUnknownSubTypes`
(`AotPlans.cs:681`) -> the emit guards (`Emit.cs:1209/1265/1945/1954`). When set the emitter emits
**nothing at all** - not even a null check.

`SchemaPlanBuilder` simply never sets it, so schema-sourced contracts emit the throw. Turning it
on there is **one argument**, justified by construction rather than by preference: proto has no
inheritance, so a schema-sourced contract can never have sub-types.

The three routes are NOT equivalent, and the difference is on the error path:

| route | cost | what breaks |
| --- | --- | --- |
| `sealed` | zero | subclassing stops compiling. Semantically identical elision - a subclass *cannot exist*, so nothing observable changes |
| `IgnoreUnknownSubTypes` | zero | nothing at compile time, but a subclass instance is **silently serialized as the base** instead of throwing |
| plan-only flag in `SchemaPlanBuilder` | zero | as above, **plus** the generated model then diverges from `RuntimeTypeModel`, which still throws - protogen does not emit the attribute |

#### The in-situ measurement, and a finding about the benchmark itself

**`src/NanoBench/DescriptorNano.cs`'s 25 DTOs are already `sealed`** - so the descriptor serialize
benchmark, the headline number for this entire writer arc, **has never paid this check at all**.
It measures a best case that protogen consumers (non-sealed `partial class`) never get. That is
the "whatever it does not cover is not fine, it is unmeasured" rule biting the *benchmark*.

Un-sealing all 25, to price what those consumers actually pay:

| | sealed (no check) | un-sealed (check emitted) |
| --- | ---: | ---: |
| `NanoGenerated` | 10.274 us | 10.352 us |
| `Utf8Floor` (gauge) | 2.797 us | 2.667 us |

**Inconclusive, and recorded as such**: the gauge drifted 4.6% between runs, which is larger than
the effect. Raw that is +0.76%; gauge-normalised it is +5.7%. Those disagree, so neither is a
result - it needs a re-run on a quiet machine. Note the normalised figure is *above* the
micro-benchmark's ~2% prediction, which would be consistent with the method-table load being cold
in situ where a tight loop keeps it hot. Suggestive, not shown.

#### Marc's shared-helper shape, and it wins

A non-generic `AssertExpectedType(object value, Type expected)` doing the `GetType()` and the
throw internally - proposed on the grounds that it is more *honest* than a generic call whose name
describes only its failure mode. Priced against the rest:

| arm | mean | vs shipped |
| --- | ---: | ---: |
| shipped `ThrowUnexpectedSubtype(value)` | 1.565 us | - |
| inline `GetType() != typeof(T)` | 1.540 us | 0.98 |
| **shared helper** | **1.243 us** | **0.79** |
| shared helper, no inlining hint | 1.245 us | 0.80 |
| inline, no null guard | 1.181 us | 0.75 |

**21% faster than shipped while KEEPING the null check** - almost exactly where dropping the null
check gets you. The inlining hint makes no difference (0.79 vs 0.80), so it is not an inlining
effect.

**The mechanism is not established, and that blocks acting on it.** It is the same code shape as
the inline form, which is slow, and passing `expected` as an argument should if anything *prevent*
the method-table fold. One confident mechanism in this very investigation (shared generics
defeating that fold) was already refuted by measurement, so this gets a disassembly check before
it is believed. If it holds, the shape preferred on readability grounds is also the fast one.

#### The quiet-machine re-run settles it: ~0.6%, below the noise floor

Four alternating runs, 12 iterations each, decision rule fixed BEFORE the numbers were seen.

| run | config | `NanoGenerated` | gauge |
| --- | --- | ---: | ---: |
| A1 | sealed | 10.643 us | 2.677 |
| B1 | un-sealed | 10.201 us | 2.673 |
| A2 | sealed | 10.193 us | 2.675 |
| B2 | un-sealed | 10.316 us | 2.674 |

**The gauge is steady to 0.15%**, so the machine is quiet - which makes the noise floor the A1/A2
spread of **4.4%**: between-run variance on the *same* configuration, where within-run StdDev is
only ~0.5%. The sealed/un-sealed effect is **~0.6%**, far below it. B1 - un-sealed, i.e. MORE code
- measured faster than A1, which is the same statement made bluntly.

**This refutes the +5.7% reading and the cold-method-table hypothesis with it.** That figure was
gauge drift, and the gauge was the thing that moved. Worth keeping as method rather than as fact:
the drift was only visible by ALTERNATING the configurations, and a single before/after pair
produced a confident wrong answer twice running on this one question.

#### Decision

- **Seal our own descriptor DTOs** - not for the 0.6%, but because it is free, tidy, a
  *semantically identical* elision (a subclass cannot exist, so nothing observable changes), and
  it lets the JIT devirtualise everywhere rather than only here. Verified: nothing in the repo
  derives from them, and the hand-written `partial` halves add interfaces only.
- **Offer `IgnoreUnknownSubTypes` to consumers via a schema option read by BOTH protogen (which
  emits the attribute) and `SchemaPlanBuilder` (which sets the plan flag)**, so ref-emit and the
  generated model cannot disagree. Not plan-only.
- **Change nothing about the check itself, in either shape.** Non-hierarchy it is ~1.3 cycles and
  worth 0.6%; hierarchy the shipped short-circuit BEATS every alternative at realistic data by
  2.27x, the non-short-circuit `|` form worst at 4.03x.
- **The shared-helper 21% is moot as a performance question** - 21% of 0.6% is 0.13%. The honesty
  argument for `AssertExpectedType(value, typeof(Foo))` over a method named only for its failure
  mode stands on readability alone, and should be decided on that.
- The disassembly drops from blocker to curiosity: worth knowing why an argument-passed `Type`
  beat a foldable `typeof`, but it decides nothing.

**Still owed, now low priority:** deep-graph impact as a deliberate axis (the descriptor payload
covers depth incidentally, at ~600 nested messages).

### B14. ~~Groups defeat measure-first~~ — **done 2026-08-14; write-side depth guard added with it. BUT SEE B35** (2026-08-19): a benchmark says delimited writes are 5.7× slower than prefixed, which this entry says should be impossible**

Marc, 2026-08-14: *"group basically avoids the whole 'measure before you write' — it boosts write
perf hugely at the cost of reads needing to watch for a sentinel."* Exactly so, and that is what
makes the current behaviour backwards.

A grouped sub-message is framed by a start-group tag and an end-group tag, with **no length
prefix** — so its size is never needed. It is the one shape that should cost *nothing* to write.

Instead: `RawMemberMeasureBlocked` blanket-blocks on `member.DataFormat != ProtoDataFormat.Default`,
and a blocked member **removes its whole contract from the `measurable` set** — computed to a
fixed point, so the exclusion cascades to every referrer. A single grouped member therefore drops
its containing tree onto the classic write-to-count path, which is the slow one measure-first
exists to replace.

So a consumer who reaches for groups *because* they are faster gets the opposite. Two things to
do, and the first is much smaller than the second:

- **Stop blocking on it.** `Group` on a message member is perfectly measurable when its target is:
  the size is `startTag + Measure_(body) + endTag`, all known. The blanket `DataFormat != Default`
  test is right for the formats that genuinely need the engine (`FixedSize`, BCL kinds, wrapping)
  and wrong for this one.
  The tag lengths fold, since the field number is a compile-time constant — so a grouped member's
  measure is literally `Measure_(body) + <two constants>`.

- **Then skip the measure entirely**, which is the actual prize and is bigger than making the
  measure cheap. A length is only ever needed by a *length-prefixed* parent, so a grouped tree can
  be written without a measure pass. That is not a faster measure, it is no measure: the measure
  leg is 3.76 µs of the gRPC shape's 15.45 µs (`docs/aot.md`), and a grouped tree deletes it
  rather than shrinking it.

  **With one condition I first stated too strongly** (Marc): it holds only while **nothing above it
  needs a length**. A grouped subtree hanging under an ordinary length-prefixed parent is still
  walked, because the parent's own length includes it. So the property belongs to the **path from
  the root**, not to the member — "a grouped tree needs no measure" is true of a tree grouped *all
  the way up*, and false of a grouped subtree. `CallbackPassesFollowTheNearestLengthPrefixedAncestor`
  pins the distinction:

  ```
  group at root,        stream / buffer-writer : [false]  / [false]
  group under a length, stream / buffer-writer : [false]  / [true, false]
  ```

  The trade is on the read side, and it is real: a length prefix lets a reader skip a sub-message
  without parsing it, while a sentinel has to be scanned for. That is the choice protobuf made in
  the other direction for proto3, and the reason this is a *format* decision rather than a
  free win.

Worth measuring rather than assuming, as ever — but unlike the seven flat micro-experiments this
one is a *structural* removal of work, not a cheaper way of doing it.

### B15. ~~Depth is not synced on the raw → stateful transition~~ — **FIXED 2026-08-22, and two other things fell out**

`RawWrite_` carries a **remaining depth budget**, seeded from `state.RawDepthBudget` where the
stateful world hands off to the raw one, and never touches `writer.Depth` — the "raw API does not
maintain all the members" convention.

The gap was the **reverse** transition: where a raw body falls back to the stateful engine mid-way,
the engine measured depth from `writer.Depth`, last set at the *outer* boundary, so the two caps did
not add. Fixed with `ProtoWriter.State.SyncRawDepth(budget)` — set on entry, restore on exit —
emitted **only** into a `RawWrite_` whose body actually contains a hand-back
(`FallsBackToStateful` reads that off the emitted text), so a fully-raw body pays nothing. No
`try`/`finally`: an exception mid-write abandons the writer, so only the normal path needs restoring.

**Most contracts were never exposed to this, and working out why is the useful part.** A *measure*
recursion crosses a stateful boundary **without re-seeding** — `Measure_Foo` calls `Measure_Bar`
directly whatever the write will do — so any contract with a measured site is already guarded
additively by the measure pass. Only a **fully unmeasured** chain leaves the raw budget as the sole
guard, and after gap B35 that means a chain whose every nesting site is a **group**: no length
prefix, no slot consumer, no measure pass at all.

`RawDepthBoundaryTests` therefore ladders through grouped members exclusively (`Step.Deep`,
`Hop.Target`), and **was rewritten twice because the first two versions passed with the fix
removed** — once because the stateful hops alone exceeded `MaxDepth`, once because a length-prefixed
sibling brought a measure pass back. It is proven to fail without the sync, which is the only reason
to believe it.

#### Two bugs it surfaced on the way

- **a null slot buffer did not suppress reservation "all the way down"**, which is what
  `RawLengthBuffer`'s own remarks claimed. A sub-tree the raw write will not walk was measured with
  `null`, but the callee's own `Reserve()` sites are unconditional, so the first nested
  length-prefixed member dereferenced it. Reachable since nullable-struct message members became
  measurable on 2026-08-21, and never fixtured. Fixed with `RawLengthBuffer.Discard` — a shared
  instance whose `Reserve`/`Set` are no-ops — rather than a null test at every call site.
- **gap B44**, below: a stateful hand-back inside a **grouped** raw body wrote a stream the reader
  rejected. Its own entry, since it was a reader bug rather than a depth one — and fixed the same
  day.
### B16. Locals in the emitted bodies — **DONE for the write and measure bodies, 2026-08-25 (up to 80x fewer locals); the READ body remains**

> **Resolution, 2026-08-25.** The deferral below was lifted after its two blockers were re-examined,
> and both turned out to be smaller than recorded — one dissolved outright, the other was a
> measurement problem with a deterministic instrument available.
>
> **The pathological body was reproduced, which nothing had done before.** A contract of 400 members
> over 5 distinct types, and a second of 400 message/collection members:
>
> | body | before | after | |
> | --- | ---: | ---: | ---: |
> | `RawWrite_` (400 scalars, 5 types) | 400 | **5** | 80.0x |
> | `Measure_` (400 scalars, 5 types) | 241 | **4** | 60.3x |
> | `Measure_` (400 message/collection) | 1004 | **310** | 3.2x |
> | `RawWrite_` (400 message/collection) | 603 | **207** | 2.9x |
> | `RawRead_` (both) | 706 / 81 | unchanged | — |
>
> There is the 1000-local body this entry predicted from arithmetic, and 5 is exactly the number of
> distinct member types — the floor.
>
> **The "cannot be measured on this machine" blocker does not apply**, and that was the key
> realisation: the argument for doing this is **frame size**, which is arithmetic, and the instrument
> is `MethodBody.LocalVariables.Count` — deterministic, and needing no benchmark at all. The
> throughput claims (RyuJIT tracked locals, `.locals init` in the consumer's assembly) ride along
> unmeasured and are not what justifies it.
>
> **Scoping is dead for good, and now for the right reason.** The earlier null result was correct but
> its explanation was not. Probed directly: twenty same-typed locals in twenty *sibling* `{ }` scopes
> compile to **twenty** IL slots, in Release as in Debug — Roslyn's slot allocator does not reuse by
> scope at all. So the shape that was measured could never have helped, whatever body it ran on. (The
> body it did run on, `RawWrite_Lists_Repeated`, additionally has no two members of one type, so
> nothing could have folded there even in principle.)
>
> A related trap worth recording, because it made "Roslyn already folds" look plausible: the whole
> fixture corpus reports **7249** IL locals in Debug and **3404** in Release. That is not slot reuse —
> it is single-use values staying on the evaluation stack instead of becoming locals.
>
> **The fifty-site rename was real but tractable**, and was done as a mechanical no-op first (thread
> the name instead of composing it from the field number, at 144 sites and through eight helpers),
> with the pooling as a separate step on top. Splitting it that way meant the wide diff could be
> verified as producing byte-identical output before any behaviour changed.
>
> Three things fell out that the deferral had not predicted:
>
> - **`DeclaredTypeName` was populated only where a specific emit needed it**, so the generator could
>   not name an ordinary member's type at all and could only say `var` — and a shared local cannot be
>   declared without naming its type. Widening it is inert on its own (verified as byte-identical
>   goldens), and it is the change that made the rest possible.
> - **`SchemaPlanBuilder` still does not supply one**, so a `.proto`-built plan keeps its per-member
>   `var tmpN` rather than have the pool guess a type. That is the wrong way round — a generated DTO
>   tree is *exactly* the wide-contract case — so supplying it there is the highest-value follow-up.
> - **`AppendFoldingLengthTemp` appends the BODY as well as declaring**, so anything that must precede
>   the body has to be emitted before it. Getting that wrong put the declaration after its uses and
>   broke 52 goldens — caught because the goldens *compile*, which is the only reason that assertion
>   earns its cost.
>
> **Two further families were folded**: the `slot` index (`slots.Reserve()` → `Measure_` → `slots.Set`,
> three consecutive lines with the call into another method, so never two live at once — the same
> argument that already lets `sub` be shared over the identical span), and the map measure's per-pair
> accumulator. The second needed a **different name**, `mapEntry`: these bodies already carry a shared
> `entry` for a `slots.Mark()`, and reusing that spelling would have aliased two unrelated locals of
> different types.
>
> **What remains, and why it is a floor rather than an omission:**
>
> - the **`RawRead_` body** is untouched (706 for 400 message members). It is emitted one member at a
>   time from `EmitReadLoop`, so there is no body-wide pool to draw on, and its temporaries take
>   several types per member kind rather than one. Its `switch` cases also share a declaration space,
>   so a shared local is the *natural* fix there rather than an awkward one. This is the next step;
> - the **`foreach` variables** (`item{n}`, `pair{n}`) cannot be shared: C# requires a declaration per
>   `foreach`, and a body with 400 loops has 400 loop variables however they are named. That is what
>   the remaining 310 in the message case mostly is, and it is why a collection-heavy contract stays
>   roughly linear in members. Fixing it means emitting fewer loops, which is not on the table.
>
> The original entry follows, unchanged.

### B16 (original entry). Locals in the emitted bodies — `lengths` and `len` done; `tmpN` folding deferred 2026-08-22

> **Superseded in part by B38 (2026-08-21).** Everything below about `state.RawLengths` is a
> record of what was true then: the dictionary it describes is gone from the generated path,
> replaced by a positional `long[]`, so the access-shape measurements here no longer apply to
> current output. The *reasoning* is why it stays — the three-shapes comparison (per-site local
> vs hoisted vs inline) and the rule that `tmpN` must remain a local because `value.Something`
> is consumer code both still hold. The `tmpN` half of this entry is still open.


Marc, 2026-08-14, on two shapes in the generated code:

```csharp
var lengths2 = state.RawLengths;   // repeated per message member
var tmp7 = value.Something;        // one per member, whatever the type
```

**Scale first, because it changed the answer.** Sampling the test fixtures gave 8–11 locals per
body and the conclusion "the JIT already handles this". Marc pointed at a real model, and the
fixtures are not representative:

| body | locals | source |
| --- | ---: | --- |
| `RawWrite_TestEnormousDescriptor` | **1000** | corpus |
| `RawWrite_FileOptions` | 21 | an ordinary protogen DTO |

`state.RawLengths` appears 1613 times in the differential model, 33 in protogen's own serializer.

**Why the scale matters rather than just being a bigger number.** RyuJIT tracks a bounded number
of locals for liveness; beyond that limit locals become *untracked*, and untracked locals are
neither enregistered nor lifetime-merged. So "the register allocator already reuses slots by
liveness, which beats folding by type" is true for a ten-local body and stops being true long
before a thousand. Marc's suggestion — fold the temporaries **by type**, via a map in the emitter
— would cut a 1000-local body to roughly one local per distinct type, back inside the tracked set.

**A second cost, not previously connected.** `[module: SkipLocalsInit]` is applied to
protobuf-net's own assemblies, but **the generated model lands in the consumer's assembly**, which
has no such attribute — so every one of those locals is zero-initialised on each call, in their
build rather than ours. Per-method `[SkipLocalsInit]` is the targeted fix and is **not usable**:
it requires `AllowUnsafeBlocks` in the consumer's project, which a serializer has no business
demanding.

**The `lengths` half is separate and simpler.** `state.RawLengths` is three dependent field loads
(`state._writer` → `writer.netCache` → `netCache._rawLengths`); Roslyn does not CSE across
statements, and the JIT cannot hoist the two heap loads across the intervening `TryGetValue` /
`Measure_` / `RawWrite_` calls. One method-level local removes N−1 of them.

That hoist is **safe today but needs a comment saying why**: `_rawLengths` is genuinely reassigned
— `NetObjectCache.InitializeFrom` swaps it for the measure→write hand-off, and `ClearAndMaybeTrim`
may replace it — but both happen at the boundaries, never mid-body. If the hand-off ever moved,
a hoisted local would go stale silently.

#### Measured: three arms, and the per-site local is the worst of them

`src/NanoBench/LengthCacheAccessBenchmarks.cs`, 8 sites, mirroring the real three-load chain with
real `TryGetValue` calls between the sites — without those the JIT hoists everything and all three
arms measure identically, which would have been a meaningless pass.

| arm | mean | ratio |
| --- | ---: | ---: |
| per-site local (as it was) | 43.14 ns | 1.00 |
| one hoisted local | 38.21 ns | **0.89** |
| no local, read inline | 38.53 ns | **0.89** |

Hoisting and reading inline are a **dead heat**, so the JIT inlines the property chain perfectly
well: what costs is materialising a distinct local per site. **Applied: no local at all** — same
speed as hoisting, simpler to emit, and it removes the staleness hazard a hoisted local would have
carried across an `InitializeFrom` swap.

**The `tmpN` locals are a different case and must stay** (Marc): `value.Something` is *consumer*
code, so reading it twice is a **correctness** risk, not merely a cost. `state.RawLengths` is ours
and known to be a field chain, which is exactly why it needs no local. The distinction is "do we
know this is cheap and stable", not "is it a property".

#### Correction, 2026-08-16: "no local at all" was applied to ONE of the two sites

The sentence above said *Applied: no local at all*, flatly, and that was **not true of the whole
emitter** — it described the straight-line unary-message site only. A second site survived in
`EmitRawRepeatedWrite`, hoisting `var lengths{number} = state.RawLengths;` once per repeated
*message* member, and it was **missed rather than reasoned**: `83b9886f` talks exclusively about
"per-site" locals and never mentions the loop case, though both sites arrived together in the
writer arc (`89b535f7`). Marc found it by reading the emitted protogen serializer, where it
accounted for **26** locals.

It is gone now, per Marc: *"we don't even need to declare `lengths`; literally use
`state.RawLengths` at every site."* One rule, no exceptions, nothing to go stale — the argument
that decided the first site decides this one too, and fewer locals is the actual objective.

**The `lenN` family went with it**, which is the part that needed thought rather than deletion: a
sub-message length is an `out` target, so unlike the cache reference it cannot be eliminated — but
it need not be *duplicated*. All such temporaries are `long`, and each is assigned then consumed
immediately, so they fold onto one local with no type map and no lifetime overlap.

**Hoist only what is used more than once** (Marc): a body with a single length site keeps its
declaration **at** the site (`out var len`), because hoisting one use to the top widens its scope
and buys nothing. Two or more get `long len;` once. `AppendFoldingLengthTemp` decides this by
inspecting what was actually emitted rather than by restating the eligibility predicate — a second
copy of that predicate would be free to drift from the first — which also keeps an unused local out
of the consumer's build, where it would be CS0168.

In `Measure_` bodies the shared temp is `sub`, since `len` is already the accumulator there.

**Three emit paths needed it, not one**, and the two extra ones are why the first attempt emitted
`CS0103` across nine fixtures: besides `RawWrite_`, both the classic `ISerializer.Write` body and
the sub-type write body call `EmitWriteMembers` with `raw:` possibly true. The golden tests caught
it because they *compile* their output (`Assert.Equal(0, result.ErrorCount)`) rather than only
diffing it.

Measured on the committed protogen serializer:

| | before | after |
| --- | ---: | ---: |
| `lengths{n}` locals | 26 | **0** |
| `len{n}` locals | 72 | **0** (4 folded declarations, the rest scoped single-site) |
| worst `RawWrite_` body | 25 locals | **13** |

#### B16a. DEBUG-only length-drift detection (Marc, 2026-08-16)

Emitted alongside the folding, because the two touch the same statements. A measured length that
disagrees with the bytes actually written is a **corrupt stream**, and it is the one failure this
arc can produce that nothing else catches: the classic buffer-writer path already validates
(*"Length mismatch; calculated 'x', actual 'y'"*) and the raw path validated nothing.

```csharp
state.WriteRawVarint64((ulong)len);
DebugCapturePosition(ref state, ref before);
RawWrite_Foo(ref state, item2, depth);
DebugAssertPosition(ref state, before + len, "Fields");
```

**`Position64` is safe to lean on, and it is the exception rather than the rule.** The raw path
deliberately does not maintain most writer state - `RawWrite_` threads its own depth budget and
never touches `writer.Depth`. Position needs no maintaining because it is **derived**:
`_position64 + GetUncommitted(in state)`, and both real backends override `GetUncommitted` with the
live buffer offset (`state.OffsetInCurrent`, `Pending(in state)`) that a raw write is already
advancing. A stream flush mid-body is fine too - `_position64` gains exactly what `Pending` loses.

**`ref` rather than `out` is forced, not preferred:** `out` on a conditional member is **CS0685**,
precisely because the call may vanish and leave the target unassigned.

**It costs a Release consumer nothing at all**, measured rather than assumed - the concern being
that a capture local per site would re-add what the folding above just removed:

| build | IL locals | IL bytes | warnings |
| --- | ---: | ---: | --- |
| Release | **0** | 2 | 0 |
| Debug | 2 | 27 | 0 |

Roslyn elides the local entirely once both conditional calls are gone, and emits no CS0219 for the
assigned-never-read `long before = 0;`. The bodies are `#if DEBUG`'d as well (Marc), so even an
explicit call costs nothing there.

**`Debug.Fail` TERMINATES THE PROCESS on .NET Core** - it is not a logged warning; it is an
uncatchable `FailFast` printing *"Process terminated. Assertion failed."* That makes it a real gate
and also means a **false positive would kill every consumer's Debug build**, so the no-false-alarm
side needed proving broadly rather than spot-checking: `AotConformanceTests` in Debug (1592, with
**44 live call sites across 19 models** - verified by `-p:EmitCompilerGeneratedFiles=true`, since a
plain build writes nothing to disk and an empty `generated` folder looks identical to a generator
that emitted nothing) and `AotSmoke -c Debug`, whose `.proto` descriptor tree is the deepest nesting
available.

**Proven to fire**, per the precedent set by the services-constructor `IsScalar` assert - by
perturbing `Measure_` to `return len + 1`, i.e. the real bug class rather than a tautology, then
reverting:

```
Process terminated. Assertion failed.
Length drift writing 'Customer': measured length and bytes written differ by -1.
```

Note what it does **not** cover: the root length, which is checked by the classic engine's own
validation via `TryMeasureRaw`. Between the two, every length-prefixed node is covered. Grouped
members carry no length and so get no check.

`tmpN` folding remains open and is now the whole of the remaining work here — it is much the
largest family (337 in that same file, 21 in one body) and the only one needing a type-keyed map.

#### `tmpN` folding by type — agreed, and the reason is the STACK, not throughput

Marc: *"I am still inclined to do the reuse-thing, if only for the stack problem."* Agreed, and the
arithmetic supports it over any throughput argument:

- `TypeModel.DefaultMaxDepth` is **512**;
- a 1000-local body is roughly an **8 KB frame**;
- 512 × 8 KB ≈ **4 MB**, against a 1 MB default thread stack.

So for large contracts the depth guard **does not bound anything** — the stack dies around 128
frames, long before 512. `MaxDepth` silently assumes small frames, and the generated bodies for
big contracts break that assumption. That makes this correctness-adjacent rather than a
micro-optimisation, and it is the argument for doing it.

Folding by type also brings a 1000-local body back inside RyuJIT's tracked-local limit, past which
locals are neither enregistered nor lifetime-merged — so the throughput effect, whatever its size,
points the same way.

**Not a union, though.** Marc floated overlapping the non-reference temporaries (refs cannot be
unioned — the GC must track them). Legal, but likely counterproductive: a union member is
address-taken and therefore memory-resident, which **defeats enregistration entirely**, making
every small body worse to fix the large ones. Folding by type gets most of the reduction while
leaving ordinary locals the JIT can still keep in registers.

#### Attempted and REVERTED: scoping is not folding

I substituted a cheaper mechanism for Marc's idea — wrap each member's temporaries in a `{ }`
block and let Roslyn's slot allocator reuse the slot, on the reasoning that the compiler knows the
exact types and cannot mis-key them. Measured before/after on IL local counts
(`MethodBody.LocalVariables`), Release:

| body | before | after |
| --- | ---: | ---: |
| `RawWrite_Lists_Repeated` | 50 | **50** |
| `Measure_Lists_Repeated` | 40 | **40** |
| `RawWrite_Generic_Holder` | 18 | **18** |

**Byte-identical. Reverted**, rather than keeping churn in every generated body for a hypothesis
that did not show.

**But the null result does not test Marc's idea — it tests my substitute for it.** Scoping asks
the compiler to fold; *folding* means emitting genuinely fewer distinct locals, from a
generator-side name map. Those are different changes and only the first has been measured. The
original idea remains open and untested, and the same applies to the `lenN` temporaries Marc
raised alongside — same family, same mechanism, same open question.

Two methodological notes worth keeping, both mine to own:
- **Roslyn reuses slots in Release only** — Debug keeps locals alive for the debugger. A first
  measurement taken under `dotnet test` (Debug by default) reported 70 and meant nothing.
- The probe test that produced these numbers was **deleted**: its threshold was invented, it
  failed in the default Debug configuration for an implementation-detail reason, and the
  hypothesis it was written to defend turned out false.

#### The case for folding stands anyway, and does not rest on a benchmark

Marc: *"if nothing else, it'll make the compiler's job easier."* Right, and that argument is
untouched by the null result above, because neither thing I measured tests it — I measured
**scoping** (not folding) on a **~50-local** body (not the 1000-local one that motivated this).

Emitting genuinely fewer distinct locals reduces, by arithmetic rather than by hypothesis:

- **IL size** and Roslyn's own analysis work on very large bodies;
- **RyuJIT tracked-local pressure** — past its limit locals are neither enregistered nor
  lifetime-merged, and 1000 is comfortably past it;
- **`.locals init` zeroing**, which the *consumer's* assembly pays because
  `[module: SkipLocalsInit]` is on protobuf-net's assemblies and not on theirs, and the per-method
  form is unusable (it requires `AllowUnsafeBlocks` in their project);
- **frame size**, which is the one that matters: `MaxDepth` of 512 only bounds recursion if frames
  are small.

So the right instrument is **the local count on a large contract**, not a nanosecond benchmark —
and the honest status is that the idea is agreed and unimplemented, not that it was tried and
failed. The same applies to the `lenN` temporaries.

#### Decision, 2026-08-22: the `tmpN` half is DEFERRED, with the blocker established

Not "still open" vaguely — the specific obstacle was found and is worth recording, because it is
what a future attempt has to solve rather than rediscover.

**Folding by type means renaming, and the name is threaded through roughly fifty emission sites.**
`tmp{number}` is composed at each site from the member's number; folding replaces it with a
per-*type* name, so every one of those sites has to ask a shared allocator instead. That is a large
mechanical change to the emitter with a real chance of a subtle scoping mistake, and the read path
is a `switch` whose sections share one declaration space — so a fold that is safe in the
straight-line write and measure bodies is *not* automatically safe there.

**And the benefit cannot be measured on this machine.** The claim is about RyuJIT's tracked-local
limit and about zero-init in the consumer's assembly; both are throughput effects, and the
benchmarking controls here were running 1.6–1.8× slow when last checked. Landing a fifty-site
emitter change on an unmeasured hypothesis is the wrong trade, and the same "measure it" discipline
that retracted the ~1 µs figure in B1 applies to the premise here too.

So: deferred until there is a quiet machine, at which point the first step is to *measure a
1000-local body* rather than to start renaming.

### B17. ~~Callbacks and measure-first~~ — **CLOSED 2026-08-25: for the GENERATED path, twice is already the consistent normal on every backend**

> **Closing decision (Marc, 2026-08-25):** *"I'm not concerned with what 'emit classic' does; I mean
> that going forward, with the emitted code: twice is the consistent normal; if this only impacts
> 'emit classic', we can mark it as complete."*
>
> It does only impact the classic engine, and that was **verified rather than assumed** before
> closing — nothing had pinned it. `MeasurableContractTests.AGeneratedContractMeasuresToAStreamToo`
> serializes a nested measure-first contract to a `MemoryStream` and gets `bs*;as;bs;as;`, character
> for character what the `ArrayBufferWriter` case already gave: measure pass first (with
> `IsMeasuring` answering **true**), real write second. A generated `Write` measures and then writes
> whatever the destination is, so it has no per-backend split to fix.
>
> **What remains is a property of the CLASSIC engine only, and is deliberately left alone**: there, a
> nested contract's callback fires **once** to a stream (the stream writer reserves, writes, and
> back-fills the length, shuffling bytes when the varint width changes — so it crawls once) and
> **twice** to an `IBufferWriter` (which computes the length first, then validates). That asymmetry
> predates this arc, is pinned by `CallbackMeasurePassTests.NestedCallbackFiringIsPerBackend`, and
> is now documented as a statement about the classic engine rather than about the model.
>
> **B14 is unblocked by this**, since the coupling recorded below was to the classic-stream half.
>
> The rest of this entry is the original analysis, kept as the record. Note several of its
> statements were already history before this close — see the resolution note that follows.

### B17 (original entry). Callbacks and measure-first — the GENERATED half is BUILT (2026-08-21/22)

> **Resolution, read this first — the analysis below is the design argument and several of its
> statements are now history.** A `[ProtoBeforeSerialization]` contract is measurable, and the
> callback fires in **both** passes with `ProtoWriter.IsMeasuring` telling them apart. Three
> sentences below are therefore no longer true and are left in place only as the record:
> "`RawMeasurableShape` requires `!HasCallback(...)`", "the measure pass invokes no callbacks at all,
> and cannot", and "this also makes the current refusal load-bearing rather than conservative".
>
> Two things about how it was actually done differ from the proposal below, and both are
> improvements:
>
> - **`Measure_` takes an `ISerializationContext`, not `ref state`.** That answers point 2's
>   coupling objection outright rather than accepting it: the measure stays a pure arithmetic walk,
>   independently callable, and gains one reference argument. `ref state` was never needed.
> - **the context it hands the callback is a MEASURING one** — a wrapper for which `IsMeasuring`
>   answers `true` (`RawLengthBuffer.AsMeasuring`). The classic backend answers that question by
>   *being* a counting writer; the raw measure has no writer to be. Firing twice while answering
>   `false` both times would have been worse than the old refusal.
>
> Also note "**the length cache already buys it**" below describes the **classic** path only. The
> generated raw path measures arithmetically and visits each node once by construction; what it
> needs is *transport*, which is `RawLengthBuffer` — see B38, and the same correction in `AGENTS.md`.
>
> **What is still open is the other half of Marc's 2026-08-14 decision**: on the *classic* engine, a
> nested contract's callback still fires **once** to a stream and **twice** to an `IBufferWriter`.
> Making the stream path twice is the remaining work, and B14 is still coupled to it. See
> `notes/gaps.md` B42 for the generated side.

Marc asked how we stand. Checked rather than assumed, and the answer is a real limitation that was
not written down anywhere:

- **`RawMeasurableShape` requires `!HasCallback(contract, BeforeSerialize)`.** So a contract with a
  before-serialize callback is **excluded from measure-first entirely** and drops to the classic
  write-to-count path — the very path measure-first exists to replace. That is correctness-driven
  rather than an oversight: a before-serialize callback may *mutate the object*, so anything
  measured before it ran would be measuring the wrong state, and `Measure_` has nowhere to run it.
- **`AfterSerialize` is fine** and is emitted at the end of `RawWrite_`.
- **The measure pass invokes no callbacks at all**, and cannot: `Measure_(value, depth, lengths)`
  holds no `ISerializationContext`.
- `ProtoWriter.IsMeasuring(context)` exists, but it serves the **classic** path, where measuring
  *is* writing to a null writer and callbacks therefore fire on the counting pass as well as the
  real one. On the measure-first route there is nothing to disambiguate, because nothing fires.

**So the cost of a callback today is not "the callback runs" — it is that the whole contract, and
by cascade everything referencing it, falls off the fast path.** That is worth knowing before
recommending callbacks to anyone.

#### What `ref state` would buy, and what it would cost

Marc's proposal: give `Measure_` `ref state` instead of `(depth, lengths)`. His own observation
settles the cost side — **`ref state` is one pointer, exactly what the `lengths` reference already
costs** — and `depth`/`lengths` would then come *off* the state, so the signature gets **shorter**,
not longer. There is no performance argument against it.

It would let callback-bearing contracts join measure-first, which is the actual prize. Two things
to settle first, and only the second is hard:

1. **Double-fire is REQUIRED, not merely acceptable** — settled by prior art, not open. Marc
   recalled it; `CallbackMeasurePassTests` now pins it against the runtime model:

   | route | `BeforeSerialization` fires | `IsMeasuring` |
   | --- | ---: | --- |
   | plain `Serialize` | **once** | `false` |
   | `Measure` + `Serialize` | **twice** | `true`, then `false` |

   The reasoning is in `df529277`: *"the measure pass is a real write to a counting writer, so a
   serialization callback runs once per pass — correct for the common shape (populate a member
   that is then serialized: both passes MUST see the same object). Suppressing wholesale is worse
   than the doubling, because the two passes would then see different objects and the length check
   would throw."*

   So "fire once before the measure, not in the write" — which I first called the cleaner
   alternative — is the **broken** one. If `Measure_` ever fires callbacks it must fire them per
   pass, exactly as the classic path does, with `IsMeasuring` distinguishing them.

   This also makes the current refusal **load-bearing rather than conservative**: firing
   `BeforeSerialize` only in `RawWrite_` would let the object change between measuring and writing
   and commit a wrong length. `RawMeasurableShape`'s exclusion is the only thing keeping that
   correct today — so relaxing it is not "let callbacks through", it is "fire them per pass in
   `Measure_` too", which is now a settled design rather than an open question.

   **And the doubling is not confined to the explicit `Measure` API — it is already per-backend**,
   which Marc identified and `CallbackMeasurePassTests` now pins. For a *nested* contract, with
   nobody asking to measure:

   | route | fires | `IsMeasuring` |
   | --- | ---: | --- |
   | `Serialize` to a **stream** | **once** | `false` |
   | `Serialize` to an **`IBufferWriter`** | **twice** | `true`, then `false` |

   The stream writer reserves, writes and back-fills the length (shuffling bytes when the varint
   width changes), so it crawls once; the buffer-writer computes the length, writes the prefix,
   writes for real and then **validates** (`Length mismatch; calculated 'x', actual 'y'`), so it
   crawls twice. A consumer's callback side-effect therefore already depends on which output they
   chose — undocumented until now.

   **Decision (Marc, 2026-08-14): make twice the consistent normal for both**, rather than leaving
   the stream as the exception. It is also where measure-first leads anyway, since that *is*
   measure-then-write.

   **But "always twice for nested" is not the rule, and cannot be** (Marc). The count is set by the
   nearest **length-prefixed ancestor**, not by the member's own framing: a *grouped* member needs
   no length, so it is visited once — **unless** something above it does need one, at which point
   the parent's measure walks straight through it. Pinned:

   | shape | stream | buffer-writer |
   | --- | --- | --- |
   | group at the root | `[false]` | `[false]` |
   | same group under a length-prefixed parent | `[false]` | `[true, false]` |

   So the target is "**once per pass over this node**", where the number of passes is a property of
   the path from the root — not "twice, always". This is also why B14 and B17 cannot be settled
   independently: making grouped trees measure-free changes how often callbacks inside them fire.

   **The fair demand is "at most twice"** (Marc), for a node not duplicated in the tree — and
   **the length cache already buys it**. Every length-prefixed ancestor needs a length for
   everything beneath it, so a naive measure-by-writing would re-walk the innermost node once per
   ancestor, i.e. exponentially in depth. Memoising a sub-message's measured length by reference
   collapses that to one measure pass plus one write pass. **Verified at depth 3: two calls, not
   eight** — `AtMostTwiceHoweverDeepTheNesting`.

   That is the invariant worth defending, and it is now guarded: if that test ever reports more
   than two, the cache has stopped working and the cost has gone exponential in depth rather than
   linear — which would be a far bigger problem than the callback count that exposed it.

   The cost to weigh when doing it: on the **classic** stream path, replacing one back-fill shuffle
   (a memmove only when the varint width changes) with a full second crawl is a real slowdown. On
   the **measure-first** path it is not, because the measure is arithmetic rather than a write —
   which is an argument for converging the two as measure-first widens (see B1, B5) rather than
   changing the classic stream writer on its own.
2. **Coupling.** `Measure_` is today a pure arithmetic walk with no writer in sight, which is what
   makes it trivially testable and independently callable. Taking `ref state` ties it to a live
   writer. That is the real trade, and it is a design call rather than a measurement.

Note this also interacts with **B1** (packed writes) and **B5** (counting mode for mixed
contracts), both of which want the measure path to reach further into shapes it currently declines.

#### Decision, 2026-08-22: the classic STREAM half stays as it is, for now

The generated half is built. Making the classic stream path fire twice as well would complete Marc's
2026-08-14 alignment, and it is deliberately **not** being done yet, on this entry's own reasoning:

- the stream writer *reserves, writes and back-fills*, so making it consistent means replacing one
  back-fill shuffle — a memmove, and only when the varint width changes — with **a full second
  crawl**. That is a real slowdown on the path that has no arithmetic measure to fall back on;
- this entry already concluded that is "an argument for converging the two as measure-first widens
  rather than changing the classic stream writer on its own", and measure-first has widened a great
  deal this week rather than stopped;
- the classic engine is the **control** for every raw-vs-classic number (AGENTS.md, "Don't improve
  the legacy library"), and doubling its work on one backend and not the other would make those
  comparisons harder to read, not easier;
- **B14 is still coupled to it**: how often a callback fires inside a grouped tree depends on
  whether grouped trees are measured, so the two cannot be settled independently.

The consumer-visible consequence is unchanged and is documented in `AGENTS.md`: on the *classic*
engine a nested contract's callback fires once to a stream and twice to an `IBufferWriter`. A
*generated* contract now fires twice on both, which is the alignment arriving for one path first.

### B18. ~~`ClassicEmit` is never exercised by any gate~~ — **closed 2026-08-14**

Marc, 2026-08-14: *"remember to cross-check classic-emit in all cases... classic-emit should be
functionally equivalent, if slower."* Checked, and **no test project sets
`[ProtoModel(ClassicEmit = true)]`** — not one fixture, not the conformance model, nothing. So the
generator's classic path is emitted by nobody and compared against nothing.

That matters more than a normal coverage gap, because `ClassicEmit` is the **escape hatch** we
point people at (it is named in `ProtoWriter.State.Raw.cs`'s own error text for the
non-seekable-stream case). It is the fallback that is least tested.

Everything on this branch — proto2 `required`/defaults, groups taking the raw path, the write-side
depth guard, dropping the per-site length local — was verified **only on the raw path**. The
differential proves generated-vs-`RuntimeTypeModel`; it does not prove
generated-classic-vs-generated-raw.

**Closing it is nearly free, with one obstacle.** `DifferentialTests.DiscoverModels()` enumerates
every `[ProtoModel]` type in the assembly, so a twin model declaring `ClassicEmit = true` over the
same seeds is picked up and compared automatically — no new harness. The obstacle is that
`GetSamples` resolves samples **by name convention**: `<Stem>Model` → `<Stem>Samples.Values`. A
twin therefore needs either a name that still resolves, or a small change to that resolver (strip a
known prefix/suffix before looking up the samples class). That is the whole job.

**Closed.** Five `ClassicEmit` twins now live in `src/AotConformanceTests/ClassicEmitTwins.cs`,
chosen for where the paths could plausibly diverge rather than for breadth: groups (raw path, no
measure), callbacks (which disqualify a contract from measure-first), repeated members (where B1
lands), nesting (length prefixes and the cache), and scalars as the control. They are declared in
the test project rather than beside the fixtures, which are shared with the golden tests and
`AotRefGen`.

`DifferentialTests` picks them up automatically and compares each against `RuntimeTypeModel`:
**1445 → 1544 cases**. And per Marc — *nothing precludes two type models over the same domain, one
classic and one not* — `ClassicVsRawTests` compares the twins against their raw siblings
**directly**, in one build. That is sharper than two separate comparisons against ref-emit, which
two models diverging the same way would both pass.

**Verified to be a real second path, not a silently-ignored flag**: `GroupedElementsModel` emits 3
`RawWrite_` and 3 `Measure_` bodies; its classic twin emits none of either.

### B18b. ~~Packed writes are per-element even where a block copy would do~~ — **RETRACTED 2026-08-25: the generated path has done this since the raw packed surface landed**

> **Marc, 2026-08-25, on being offered this as the next packed item:** *"I'm genuinely surprised this
> impacts `RepeatedSerializer`, though - I thought the paths had already diverged by that point."*
> They had. Checked before writing anything, and the entry below was simply stale.
>
> **The generated path block-copies a fixed-width packed column already**, and the whole chain was
> read rather than assumed:
>
> | step | |
> | --- | --- |
> | the generator emits | `state.WriteRawPackedFixed32(11, MemoryMarshal.Cast<float, uint>(tmp))` |
> | the API blits | `WriteRawBytesBody(MemoryMarshal.AsBytes(values))`, guarded by `BitConverter.IsLittleEndian` |
> | which copies | `WriteRawBytesBody` → `LocalWriteBytes` → `span.CopyTo(Remaining)` |
> | big-endian | falls back to `foreach (var value in values) WriteRawFixed32(value)` |
> | sizing | already O(1) — `MeasureRawPackedFixed32 => count * 4L` |
>
> `PackedAll.output.cs` is the golden that shows every packed emission, and its `Singles`,
> `Doubles`, `F32Array` and `F64Array` members all land on the blit. `PackedApi` maps `Single` →
> `Fixed32` and `Double` → `Fixed64`, so floats and doubles get there by the same route as the
> `FixedSize` integer columns.
>
> **Why the entry read as it did.** It describes `RepeatedSerializer.WritePacked` — which *is* still
> per-element, with zero occurrences of `MemoryMarshal` in that file — and that is the **classic**
> engine: the control, the fallback and the perf baseline, which `AGENTS.md` says at length not to
> improve. This entry was written mid-arc, days after ~130 lines of exactly this work had been
> reverted out of that file (`a73d6fc0`) and while the replacement raw surface was still being
> built. The replacement landed; nobody came back and retired the entry, so it went on claiming to be
> "the biggest packed win" for ten days.
>
> That is the failure mode `notes/nano-writer.md` already records under "Three corrections to this
> handover": **a retraction applied where the reasoning lived and not where the claim was repeated.**
> Worth re-reading whenever a ranked list survives the work that reorders it.
>
> **What genuinely remains is NOT this, and belongs to [B23]**: a packed fixed-width column reaches
> the blit only when the collection yields a span — `T[]`, `List<T>` (via `CollectionsMarshal`, so
> net5+ only) and `ImmutableArray<T>`. A `HashSet<float>`, `Queue<double>`, `IList<int>` or a
> **derived** `List<T>` still falls to the classic per-element path, as does any `List<T>` on net472
> or netstandard2.0. Widening that is span coverage, which is B23's deliberate hold — and the fix
> would be a new raw arm (copy into a pooled buffer, then blit), never a fast path inside
> `RepeatedSerializer`.
>
> The original entry follows, unchanged.

### B18b (original entry). Packed writes are per-element even where a block copy would do

`RepeatedSerializer.WritePacked` writes **every** packed element through an enumerator and a
virtual serializer call, whatever the type — there is no `MemoryMarshal`, no `AsBytes`, no bulk
path anywhere in the file. So a packed `float[]` → `repeated float`, which on a little-endian
machine is a **pure `memcpy`**, is emitted one float at a time through an interface dispatch.

Sizing is already O(1) for those types (`count * 4` / `count * 8`); it is only the write.

This outranks every vectorised idea below it: block copy is portable, needs no intrinsics, is
trivially correct behind the `IsLittleEndian` guard the codebase already uses, and covers the whole
matching-fixed-width family. **`notes/packed-writes.md` has the full scenario matrix** and the
ranking; B19–B21 are all downstream of this one.

### B19. Vectorised sizing for a packed varint span — **measured: 1.8×-6.6×, the first non-flat result in this arc**

Marc, 2026-08-14: for a large span of integers — `CollectionsMarshal.AsSpan` on a `List<T>`, or an
array directly — is there anything SIMD can do to *size* them, given more than a vector's width?

**First, the scoping, which cuts most of it away.** `RepeatedSerializer.WritePacked` already handles
the fixed widths in O(1): `Fixed32` is `count * 4`, `Fixed64` is `count * 8`. So floats, doubles
and the fixed integer forms need **no sizing at all** — the opportunity is exactly the
`Varint`/`SignedVarint` arm, which is the one that measures per element.

**Second, it needs no leading-zero intrinsic**, which is what makes it plausible. A varint length is
a threshold ladder, and thresholds vectorise trivially:

```
len(v) = 1 + (v >= 2^7) + (v >= 2^14) + (v >= 2^21) + (v >= 2^28)      // uint32
```

A vector comparison yields all-ones (`-1`) per lane, so the total for a block is
`count - Σ(mask₇ + mask₁₄ + mask₂₁ + mask₂₈)` — four compares and four adds per vector, no
horizontal work until the very end. At `Vector<uint>`'s 8 lanes that is roughly **one instruction
per element**, against a branchy scalar loop today. `uint64` is the same shape with nine thresholds.

The wrinkles, none fatal:

- **`int32`/`int64` sign-extend**: a negative value is always the 10-byte form, so compute the
  unsigned ladder and blend `10` in where the lane is negative;
- **`sint32`/`sint64`** zigzag first — `(v << 1) ^ (v >> 31)` is itself vectorisable — then take the
  unsigned ladder;
- **the span has to exist.** Arrays and `List<T>` via `CollectionsMarshal` are fine; anything only
  enumerable is not, so this is a fast path beside the loop rather than a replacement for it.

**And there is a free correctness net**: `WritePacked` already validates the measure against what
was actually written (*"packed encoding length miscalculation for … expected X, got Y"*), so a
vectorised sizer that disagreed with the scalar writer would be caught immediately rather than
producing a corrupt payload.

#### Measured (`src/NanoBench/PackedSizeBenchmarks.cs`) — and it is the first non-flat result in this arc

| count | distribution | scalar | vectorised | ratio |
| ---: | --- | ---: | ---: | ---: |
| 4096 | mixed | 3,481 ns | **530 ns** | **0.15×** |
| 4096 | small | 948 ns | **534 ns** | 0.56× |
| 256 | mixed | 144 ns | **32.7 ns** | 0.23× |
| 256 | small | 63.4 ns | **32.7 ns** | 0.52× |
| 16 | mixed | 8.39 ns | **3.19 ns** | 0.38× |
| 16 | small | 3.73 ns | **3.18 ns** | 0.85× |

**It wins at every size and distribution, including 16 elements.** Seven consecutive
micro-optimisations in this arc measured flat; this one does not, and the reason is structural
rather than clever — the work per element genuinely drops.

**The branch-free scalar `Ladder` arm LOSES everywhere** (1.13× to 4.27× *worse* than scalar), and
that is why it was included: it isolates the cause. The win is SIMD, not branch-avoidance —
removing the branches without vectorising is a **pessimisation**, because the early-exit ladder is
already cheap on the small values that dominate real data, and the branch-free form always pays
all four comparisons.

**Vectorised is nearly flat across distributions** (530–534 ns at 4096) because it does the same
work regardless of the values, while scalar swings 948 → 3,481 ns on the same count. So the edge is
*smallest* on the small-value data most columns actually contain (1.8×) and largest on mixed or
wide data (6.6×). Quote the 1.8× when deciding, not the 6.6×.

#### The API shape: three methods, and the rest puns (Marc)

Marc's read, and it holds: the surface is
`MeasureVarint(ReadOnlySpan<uint>)`, `MeasureVarint(ReadOnlySpan<ulong>)` and
`MeasureVarint(ReadOnlySpan<int>)`. Everything else reaches one of those by `MemoryMarshal.Cast`,
which is free — same element width, no copy.

| CLR type | puns to | why |
| --- | --- | --- |
| `uint` | *itself* | 1–5 bytes |
| `ulong` | *itself* | 1–10 bytes |
| `int` | **needs its own** | **negatives sign-extend to 10 bytes**, so it is emphatically not `uint` |
| `long` | **`ulong`** | a negative `long` reinterprets as a large `ulong`, and both encode as the same 64-bit two's-complement varint — identical length, so this one is free |
| enum | `int`/`uint`/`long`/`ulong` | by underlying type; same width, same sign rule |
| `bool` | — | always one byte: the answer is `count` |
| `sint32`/`sint64` | **two more methods**, not three - see below | there is no unsigned zigzag, and the transform needs no shift instructions |
| `float`/`double` | — | fixed width; `WritePacked` is already O(1) for these |
| `short`/`sbyte` | **cannot pun** | narrower elements, so a `short[]` is not castable to `int[]`. Code-first only — no `.proto` produces them |

**The int/uint asymmetry is the load-bearing part**, and it is confirmed in our own emitted code
rather than assumed: an `int32`-family member measures as
`MeasureRawVarint64(unchecked((ulong)(long)value))` — sign-extended to 64 bits — while `uint32`
uses the 32-bit form. This is protobuf's long-standing quirk (*"if you use int32 or int64 as the
type for a negative number, the resulting varint is always ten bytes long"*), and it is exactly why
`int` cannot share the `uint` ladder: the branchless form has to **blend 10 in where the lane is
negative** rather than running four thresholds.

#### Zigzag: two more methods, no shifts, and a BIGGER relative win (Marc asked)

Marc asked whether zigzag needs a separate SIMD implementation for the extra shifts. Two answers,
both measured rather than reasoned:

**It needs no shift instructions at all.** `zigzag(v) = (v << 1) ^ (v >> 31)`, and neither shift is
required: `v << 1` is `v + v`, while the arithmetic `v >> 31` is *exactly* what
`Vector.LessThan(v, Zero)` produces — all-ones for a negative lane, zero otherwise. So the
transform is **add, compare, xor**, using only the down-level-safe `Vector<T>` surface. That
matters: `Vector.ShiftLeft` is .NET 7+, so a shift-based version would have no vector path on
netstandard2.0 or net4x. The identity is cross-checked in the benchmark's setup, which throws if
the two forms disagree.

**And it is two methods, not three** — `sint32` and `sint64`; there is no unsigned zigzag. Zigzag
also *simplifies* the ladder rather than complicating it: the result is unsigned, so there is no
10-byte blend, and `sint32` is always 1–5 bytes where `int32` can be 10.

**Measured, and the shape is the interesting part:**

| | plain | zigzag | overhead |
| --- | ---: | ---: | ---: |
| vectorised, 256 mixed | 32.65 ns | 34.36 ns | **+5%** |
| vectorised, 256 small | 32.40 ns | 34.36 ns | **+6%** |
| scalar, 256 mixed | 129.7 ns | 175.7 ns | +35% |
| scalar, 256 small | 63.2 ns | 112.8 ns | **+78%** |

The transform amortises across lanes, so **zigzag is a bigger relative win for SIMD than plain
varint is** — the scalar path pays the shifts per element, the vector path pays them per block.
`sint32` columns are therefore the best case for this work, not the awkward one.

**Where it plugs in, and it is better placed than expected**: protogen emits `T[]` for every
packable scalar (`string`/`bytes`/message become getter-only `List<T>` and are not packed at all),
so the array-backed `RepeatedSerializer` override *is* the packed sizing path for schema-first
consumers — and an array yields a span natively on every TFM, with no `CollectionsMarshal` and no
new API. `List<T>` would need `CollectionsMarshal.AsSpan` (net5+) and keeps the scalar loop
down-level, which costs little given the shape protogen actually emits.

**What this does NOT say.** It measures *sizing in isolation*. Sizing is one part of packed writing
— the encode still has to happen — and packed columns are in turn a fraction of most payloads;
`DescriptorPayloadCensus.md` has this repo's reference payload at 71.5% string/bytes, which is why
the descriptor set would show none of this. An in-situ number needs a packed-numeric payload that
does not exist yet, and that payload is the real prerequisite, not the algorithm.

### B20. Cross-width packed columns — **DOWNGRADED: not reachable from `[ProtoMember]`**

Marc, 2026-08-14: protobuf-net supports cross-targeting widths — a C# `double`/`double[]` member
can target a `float`/`repeated float` field. Confirmed rather than assumed:
`ProtoWriter.State.WriteMethods.cs` documents `WriteDouble` as *"supported wire-types: **Fixed32**,
Fixed64"* and narrows with `float f = (float)value;`. That is the schema-first shape — the `.proto`
says `float`, the C# member is `double`.

**First, the thing that decides its priority** (Marc asked whether the floating-point parity
result covered widen/narrow — it did not, and checking why was instructive): **a C# `double` member
cannot be narrowed onto a `float` field by any `[ProtoMember]` option.** `ValueMember` consults
`DataFormat` for a width only through `GetIntWireType`, which is called from the **integer** cases
alone; `Single` and `Double` assign `Fixed32`/`Fixed64` unconditionally. Pinned by
`ADoubleMemberIsAlwaysFixed64_EvenWithFixedSize`.

So `WriteDouble`'s documented `Fixed32` support exists for **reading** a payload whose schema says
`float` into a `double` member, and for models configured by other means — not for anything a
consumer can express with an attribute. That makes this an interop affordance rather than a shape
real code produces, and it drops below everything else on the list.

**It is a WRITE-side opportunity, not a sizing one**, which distinguishes it from B19: a packed
*fixed-width* column needs no measuring at all (`WritePacked` is `count * 4` / `count * 8`). So the
only work is conversion plus store, which is pure throughput.

**And it splits in two, with only half of it interesting:**

- **matching width** (`float[]` → `repeated float`) is already a straight block copy —
  `MemoryMarshal.AsBytes` over the span, which `notes/nano-writer.md` records as the fixed-width
  trick. Nothing to gain;
- **cross width** (`double[]` → `repeated float`, `long[]` → `repeated sfixed32`) converts per
  element today. That is where `Vector.Narrow` fits: it takes **two** source vectors and yields one
  narrowed vector, which is precisely the shape needed. `Vector.Widen` is the read-side mirror.

`Vector.Narrow`/`Widen` live in `System.Numerics.Vector`, so they should be available on every TFM
via `System.Numerics.Vectors` — **worth confirming on net4x before relying on it**, as that is the
same class of assumption that made `Vector.ShiftLeft` unusable in B19.

**Endianness: do NOT assume little-endian, because this codebase does not and it is free not to.**
`fixed32`/`fixed64` are little-endian *on the wire*, so a block or vector store of native memory is
only correct where the CPU agrees. The established pattern here is a `BitConverter.IsLittleEndian`
guard with a `BinaryPrimitives` fallback — `LocalWriteFixed32` already writes through
`BinaryPrimitives.WriteUInt32LittleEndian`, and the raw reader states the reasoning outright: *"…
every little-endian platform (**IsLittleEndian is a JIT constant**), so correctness on BE costs
nothing — and legacy is BE-correct via BinaryPrimitives, so anything less would be"* a regression.

So the vector arm takes the same shape: guard on `IsLittleEndian`, fall back to the existing scalar
path on big-endian. The JIT eliminates the dead arm on LE, so the guard is genuinely free — which
means "assume LE" would buy nothing and lose a correctness property the library currently has.

Note this is **specific to B20**: B19 sizes rather than stores, and a *length* is endian-independent.

**Isolatable, and easily**: a benchmark of scalar convert-and-store versus vectorised
narrow-and-store over a span needs no serializer at all, exactly as `PackedSizeBenchmarks` needed
none. Worth doing *because* it is cheap to answer, but note it ranks below B19 on reach: cross-width
columns are rarer than same-width ones, and the same-width case is already optimal.

### B21. SIMD for the packed varint WRITE — **tiers 1 and 2 LANDED; tier 3 still open**

Marc, 2026-08-14: can SIMD do something clever for the write — measure a block at once, then
"scatter/gather, switch, something"? Yes, but it separates into tiers that differ enormously in
cost and reach, and the honest answer is that the cheapest one carries the most traffic.

**Tier 1 — the homogeneous-block fast path. Portable, and the dominant case.**
If every value in a block is `< 128`, every varint is exactly one byte and there are no
continuation bits to interleave — so the encode collapses to **narrow-and-store**. Detect with
`Vector.GreaterThanAny(v, 127)`, then `Vector.Narrow` twice (`uint`→`ushort`→`byte`) and blit.
`DescriptorPayloadCensus.md` puts 99.7% of tags and most field values in the single-byte class, so
this arm would carry most real traffic — and it needs only `Narrow`, the same portable primitive
B20 wants. **This is the one to try first.**

**Tier 1 is now LANDED**, 2026-08-15, for all four varint element types — `uint32`, `int32`,
`uint64`, `int64` — on both the array path (every TFM) and the `CollectionsMarshal` span path
(net5+). `PackedVarintMeasure.WritePackedUInt32` / `WritePackedInt32` / `WritePackedUInt64`.
Measured in isolation by `PackedWriteBenchmarks`, 999 elements:

| element | scalar | tier 1 | where it fires | where it cannot |
| --- | --- | --- | --- | --- |
| `uint32` | 1449 ns | **169 ns** | **8.6×** | +3% |
| `int32` | 1448 ns | **170 ns** | **8.5×** | +6% |
| `uint64` | 1445 ns | **217 ns** | **6.6×** | +5% |

64-bit is behind 32-bit because it takes **three** narrowing steps rather than two, so a block is
eight vectors rather than four; the element count per block is 32 either way.

Two puns make four element types into three methods, and both were verified rather than assumed:
`long` rides on `WritePackedUInt64` (a negative `long` reinterprets as a large `ulong`, so it fails
the `< 128` test and is never blitted, and both encode as the same 64-bit two's-complement varint),
while `int32` needs its **own** method — the block test can be the unsigned one, but the scalar
*fallback* must write the 64-bit sign-extended form, so it cannot simply call the `uint32` version.

**The cost side is the number that mattered for the decision**, since the check runs on every block
whether it succeeds or not: +3% to +6% on a distribution where a block is essentially never
uniform. Against 6.6×–8.7× where it does fire, and a census that puts 99.7% of values in the
single-byte class, that trade is not close.

**A mixed block hands the REST to the scalar loop rather than falling back per-block.** That is
deliberate: resuming the vector loop after a wide value would need the tail written first to keep
byte order, and the pathological case (`oneWide`) measures at full speed anyway because a single
wide value in the ragged tail never breaks the block loop at all.

**Two methodology findings came out of this, and both generalise:**

- **The end-to-end harness could not resolve it.** `PackedMatrixBenchmarks` serializes a four-member
  contract, and the run-to-run spread on a single arm (7.26–7.84 µs for identical code) was
  *larger than the effect being claimed*; two successive runs put the same arm on opposite sides of
  its baseline, which would have supported either conclusion. The dilution has two named causes —
  the ~1 µs/member fixed overhead (item 3 in `notes/packed-writes.md`) and, before the 64-bit arm
  landed, half the members having no fast path. An end-to-end number is the right *final* check and
  the wrong instrument for attributing a delta to one loop; `PackedWriteBenchmarks` exists for that,
  at ±0.5% noise.
- **Watch what the control arm does.** Classic-emit tracked raw within 1% throughout, which looks
  like "the optimisation did nothing" and actually means "both models go through the same library
  `RepeatedSerializer`, so both got it". A control that shares the code under test is not a control.

**The test had a hole that only sabotage found.** `PackedBlockCopyTests.PackedVarintBlockMatchesTheEncodingRules`
sweeps 31/32/33/47/64/999 elements against a hand-written LEB128 oracle — but widening the
uniformity threshold from `0x80` to `0x100` left every case passing, because no fixture value lay
in **128–255**, the band the cutoff actually discriminates. With a `justOver` pattern added it
fails as it should. The differential suite is structurally blind here for the usual reason: both
sides go through `RepeatedSerializer`, so a wrong blit is wrong identically on both.

**Tier 2 LANDED 2026-08-15**, for zigzag and for the varint blits' scalar tails. It is worth +25%
on the `spread` distribution and ~nothing on `small` (where tier 1 already took the work), and it is
zigzag's *only* lever since that has no blit — 1.5× → 2.4×. Two things it taught:

- **"nearly free" was wrong about the shape.** The obvious form — measure the payload, check the
  room once, write the whole column unchecked — measured at **exactly zero**, because the writer's
  buffer is `BufferPool.BUFFER_LENGTH` = 1024 and a packed column worth optimising is precisely one
  that exceeds it. The guard could essentially never be true. The working form is **chunked**: stay
  unchecked while the current chunk provably holds one more worst-case element, and hand only the
  boundary element to the checked path.
- **it is bounded by what tier 1 leaves.** A bracket in `PackedWriteBenchmarks` (scalar loop vs a
  no-checks ceiling) put the available win at 2.7× for zigzag and 3.8× for a plain varint column;
  realised is well under that, because the ceiling also drops the writer entirely.

The original sketch follows, for the record:

**Tier 2 — measure, then write without per-element room checks. Nearly free, falls out of B19.**
SIMD-measure the block for its total length, reserve exactly that, then run the scalar encoder with
**no `RemainingInCurrent` test per element**, because the room is already guaranteed. That deletes
a compare-and-branch per element from the current raw path. Unglamorous, portable, and essentially
free once B19 exists.

**Tier 3 — full vectorised LEB128. Real, published, and a big lift.**
The shape is: encode each element into a fixed-width lane, derive a per-block length pattern, then
**compact via a shuffle table** indexed by that pattern (`pshufb`). It is what streamvbyte and
group-varint do. Two things bite:

- **LEB128 is deliberately SIMD-hostile.** Group-varint exists *because* interleaved continuation
  bits resist vectorisation — Google designed a different format rather than vectorising this one,
  and we cannot change the format;
- **the shuffle is not portable.** `Vector128.Shuffle`/`Ssse3.Shuffle` is .NET Core 3.0+/.NET 7+,
  not in the `Vector<T>` API and absent on net472. So tier 3 is a modern-TFM-only path with tiers
  1–2 as the fallback.

**There is no scatter/gather shortcut past this**: variable-width output needs a compaction step,
and compaction needs a shuffle. That is the whole difficulty, and it is why the format-level answer
(group-varint) exists at all.

Ordering: tier 1 is cheap, portable and hits the common case; tier 2 comes free with B19; tier 3 is
a research-shaped piece that should only start once tiers 1–2 have shown what is left to win.

### B22. ~~The raw PACKED path is natively UNMEASURED~~ — **CLOSED 2026-08-15, and it cost zero warnings**

**Found by audit, 2026-08-15, and it is a hole by this repo's own standard** ("whatever `AotSmoke`
does not cover is not fine, it is unmeasured" — AGENTS.md). `grep IsPacked src/AotSmoke/*.cs`
returns nothing, so the entire raw packed surface — six write methods, six measures, the SIMD blit,
the `MemoryMarshal.Cast` puns — has never run under ILC.

The risk is low rather than nil: it is all managed span work with no reflection, so the failure
modes that bit before (`MissingMethodException` from a trimmed constructor, "missing native code or
metadata") do not obviously apply. But `Vector<T>` under ILC and a `MemoryMarshal.Cast` over an enum
span are both unexercised there, and low-risk-but-unmeasured is exactly what the map members were
before adding three of them moved the warning count 20 → 29.

**Fix is cheap**: add packed members to `AotSmoke` covering a varint column, a fixed-width column, a
bool column and an **enum** column (the enum one being the sharp case, since it is the pun). Re-measure
the warning baseline on both sides when doing it, since the count tracks fixtures.

**Done.** Four columns on `Order`, 40 elements each — deliberately over the 32-element block so the
vector path engages *and* leaves a ragged tail; a shorter column would have exercised only the
scalar fallback and proved nothing about the blit:

| member | reaches |
| --- | --- |
| `Readings` (`int[]`) | varint over a span, values straddling 128 so the uniform-block blit **and** the scalar fallback both run |
| `Offsets` (`int[]`, `FixedSize`) | the flat block copy under a `Fixed32` header |
| `Flags` (`bool[]`) | the payload-IS-the-span blit, behind its vectorised canonical scan |
| `Levels` (`Status[]`) | the **enum pun** — `MemoryMarshal.Cast<Status, int>` at the call site, the sharp case, since nothing else here would show it wrong |

`win-x64` native publish **passes**, and the framing is verifiable by eye in the emitted payload:
field 59 is `DA-03-A0-01` — tag, then a length of 160, i.e. exactly 40 x 4 bytes.

**The warning count did not move: 19 before, 19 after**, with the composition unchanged (6 `IL2067`,
5 `IL3050`, 3 `IL2091`, 3 `IL2070`, 1 `IL2057`, 1 `IL2055`). Binary 3.44 MB.

That zero is worth recording rather than shrugging at, because the comparable case went the other
way: adding three *map* members moved the baseline 20 -> 29 on the spot. The difference is that the
raw packed surface is pure span work — no `Activator`, no `MakeGenericType`, no serializer resolved
from the model — so it demands no metadata at all. `Vector<T>` under ILC and a `MemoryMarshal.Cast`
over an enum span were the two genuinely unknown pieces, and both are free.

### B23. ~~Packed columns are limited to `T[]` and `List<T>`~~ — **CLOSED 2026-08-25: derived lists admitted, and the rest is a floor rather than a hold**

> **The hold is lifted.** A derived `List<T>` now takes the raw packed path, which makes the packed
> path deliberately **wider than the unpacked one** — and that asymmetry is the finding, not an
> inconsistency. The unpacked path refuses a derived list because `foreach` binds to the DECLARED
> type's `GetEnumerator`, which a derived type may hide with a redeclaration;
> `CollectionsMarshal.AsSpan` takes the `List<T>` and cannot be hidden.
>
> **The fixture makes that testable rather than assumed.** `PackedAll`'s `Readings : List<uint>`
> declares exactly such a hiding `GetEnumerator`, and it **throws** if anything calls it — so the
> gates fail loudly if the emit ever binds the wrong way, instead of agreeing by luck. One wrinkle
> the fixture had to work around: `[.. ]` collection-expression syntax binds to that hiding member
> too, so the sample is built with `Add` through a `List<uint>` cast, or it would throw while
> *constructing* the sample and say nothing about the generator.
>
> The predicate keeps a narrower guard in place of the blanket one: `TakesCollectionType` is still
> refused for anything that is not `CreateList`, because among the three span-yielding factories only
> `List<T>` *has* a derived form — an array has none, and `ImmutableArray<T>` is a sealed struct.
>
> **What is left is a floor, and this entry should not be reopened for it:**
>
> - **sets, queues, stacks, the concurrent family, and the immutable families other than
>   `ImmutableArray<T>` have no span at all**, so there is nothing to widen. Reaching them would mean
>   a *new* mechanism — copy into a pooled buffer, then blit — trading a rent-plus-copy against
>   per-element virtual writes. Worth measuring only against evidence of a real packed
>   `HashSet`/`Queue` workload, which nobody has produced;
> - **`List<T>` down-level** (net472, netstandard2.0) has no `CollectionsMarshal`, so it stays on the
>   stateful path and its contract stays measure-blocked there. Not fixable, and already recorded at
>   the predicate as a smaller optimisation rather than a broken build.
>
> Gates: goldens regenerated, `AotRefGen` re-run (the reference confirms ref-emit honours packing for
> this shape — `WriteRepeated` with `WireTypeVarint` and no `OptionPackedDisabled`), conformance 1842,
> corpus 3134 at 100%.

### B23 (original entry). Packed columns are limited to `T[]` and `List<T>` — `ImmutableArray<T>` done 2026-08-15; derived lists a hold

**`ImmutableArray<T>` now takes the span path**, for packed *and* unpacked, write *and* measure —
so it also stopped blocking measure-first for its contract. Three findings, in the order they
turned up:

1. **`AsSpan()` fails safe on a default instance, on both targeted runtimes.**
   `default(ImmutableArray<T>)` throws on `Length`, the indexer and `GetEnumerator`, but `AsSpan()`
   returns an **empty span** — checked on net472 *and* net8.0 rather than assumed from one, since
   the type comes from a package down-level and the shared framework on modern .NET.
2. **A default serializes exactly as empty**, not as absent: the packed member still writes its
   zero-length header (`12-00`). That follows from `ImmutableArraySerializer.Initialize` mapping
   `IsDefault` onto `Empty`. Together with (1) this means the emit needs **no guard at all** — an
   empty span produces precisely the bytes a default is defined to produce.
3. **...and the guard that was already there was actively WRONG.** `ImmutableArray<T>` declares
   lifted equality over `ImmutableArray<T>?`, so the generated `if (tmp != null)` *compiles* for it
   and evaluates to **false** for a default instance. So a default immutable array was skipped
   entirely. Invisible for an unpacked member (empty writes nothing anyway); for a **packed** one it
   dropped the zero-length header — a real wire divergence, and **pre-existing**, not introduced by
   this work.

That third one is the interesting one, because of how it was found: the corpus differential caught
it (`99% match`, one contract) on a contract that only existed because the *test* for (1) declared
one. Nothing in the fixtures had a packed `ImmutableArray`, so the bug had no way to show. The fix
is `NeedsNullGuard`, keyed on `Repeated.IsValueType`.

**`AsSpan` availability is probed** (`ProtoModelPlan.ImmutableArrayAsSpan`) separately from
`ListAsSpan`, because it is a different capability with a different origin — `CollectionsMarshal` is
a net5+ *framework* type, while this rides on the `System.Collections.Immutable` *package*, so a
net472 consumer can perfectly well have it. Absent it, the member keeps the stateful path.

**Derived lists remain the deliberate hold** described below — still no fixture, still not widened.

### B23 (original entry). Packed columns are limited to `T[]` and `List<T>`

`RawPackedWritable` admits `Factory is "CreateList" or "CreateVector"` only, so of the 28 repeated
factories the generator knows, **two** reach the raw packed path. Two exclusions are worth separating,
because one is a design decision and the other is unfinished work:

- **`ImmutableArray<T>` — unfinished.** The design note in `notes/packed-writes.md` explicitly lists
  it as one of the three shapes that yield a span (`.AsSpan()`), and it never got implemented. It is
  a struct, so it also needs the hazard settled that the design note flags and nobody has checked:
  **`default(ImmutableArray<T>)` is not null and throws on most access**, so whether `AsSpan()`
  survives a default instance decides whether the emit needs an `IsDefaultOrEmpty` guard the array
  case does not.
- **derived lists (`TakesCollectionType`) — a deliberate hold, with the reasoning already done.** The
  unpacked path excludes them because `foreach` binds to the DECLARED type's `GetEnumerator`, which
  could be a hiding redeclaration. `CollectionsMarshal.AsSpan` has no such hazard, so the packed path
  **could** be wider than the unpacked one. It is not, only because no fixture covers a derived
  packed list — and a widening nobody has a test for is not a widening.

Everything else in that table (sets, queues, stacks, the concurrent and immutable families) has no
span at all and is correctly out.

### B24. ~~`Serialize<object>` on a `RuntimeTypeModel` costs 41×~~ — **FIXED on main (#1280); the general half remains**

Found while disproving the "~1 µs per member" claim, and it is a real user-facing cliff rather than a
harness artefact — but note it is the **pair**, and neither half alone is slow:

| model | dispatch | per call | allocated |
| --- | --- | ---: | ---: |
| generated | generic | 58 ns | 0 |
| generated | `object` | 76 ns | 0 |
| `RuntimeTypeModel` | generic | 72 ns | 0 |
| `RuntimeTypeModel` | **`object`** | **2951 ns** | **2272 B** |

This is the call shape `PBN2011` already warns about for AOT reasons; it turns out to carry a large
throughput and allocation cost as well, on a shape plenty of pre-generic protobuf-net code still
uses.

**DIAGNOSED 2026-08-15, and it is a `main` bug, not a v4 one** — `RuntimeTypeModel.cs` is
byte-identical between this branch and `origin/main`, so it ships in 3.x today.

**Cause: negative serializer lookups are never memoised.** `RuntimeTypeModel.GetServices<T>` is

```csharp
=> (_serviceCache[typeof(T)] ?? GetServicesSlow(typeof(T), ambient));
```

and `GetServicesSlow` ends with `if (service is not null) { … _serviceCache[type] = service; }`. A
`Hashtable` miss and a cached null are indistinguishable, so a type with **no** service re-runs the
whole slow path on **every call**: a `lock (_serviceCache)`, `TryGetRepeatedProvider`, and
`FindOrAddAuto`. `typeof(object)` is exactly that type, and the object API asks for it every time.

Attributed exactly rather than guessed — `src/NanoBench/ObjectDispatchProbe.cs`, run with
`dotnet run --project src/NanoBench -c Release -- --probe`, using
`GC.GetAllocatedBytesForCurrentThread()` so it needs no profiler:

| | B/call |
| --- | ---: |
| `TryGetSerializer<object>` (never cached) | **2272.0** |
| `TryGetSerializer<Payload>` (cached) | 0.0 |

i.e. **100% of the cliff is that one lookup**. It is perfectly linear from 1 call to 1000, so it is
a fixed per-call cost and not a warm-up, and it is identical to a `Stream` and to an
`IBufferWriter`, so the destination is irrelevant.

**Scale**: 2.2 KB/call is ~22 MB/s of pure GC pressure for a service doing 10k messages/sec through
the non-generic API, for no work.

**Two candidate fixes**, and they are not the same size:

- **A, minimal.** Short-circuit `typeof(T) == typeof(object)` in `TypeModel.TryGetSerializer<T>`;
  `object` can never have a serializer, so nothing is lost.

  **This was first written up as "a JIT-time constant, so it folds away and costs every other `T`
  nothing". That is wrong, and Marc caught it: all reference-type instantiations share a single
  canonical JIT body (`__Canon`).** So for a reference-type `T` — which is every contract that
  matters here — the test does *not* fold; it becomes a runtime type-handle load and compare inside
  the shared code, paid by every caller. It folds only for value-type `T`, which get their own
  instantiation, and those are not the case in question.

  It is probably still fine, because `TryGetSerializer<T>` is called **per root serialize**, not per
  member, and one type-handle compare against ~72 ns of existing work is noise. But "probably fine"
  is a measurement, not an assertion, and the first version of this entry asserted it.
- **B, general and needs care.** Memoise negatives with a sentinel. Wider (it helps *any* repeated
  failed lookup, including the auxiliary-type paths) but it changes behaviour: a type that becomes
  serializable later would stay negative unless invalidated, and `ResetServiceCache` is called from
  only two `MetaType` sites — nothing obviously invalidates when a *new* type is added. The cache is
  also keyed on type alone while `GetServicesSlow` takes an ambient `CompatibilityLevel`; that is
  already true of positives, but caching negatives widens the exposure.

**The `__Canon` correction shifts the balance toward B**, which is worth saying plainly since A was
recommended on a false premise. B adds **nothing at all** to the generic path — the fast path stays
a single `Hashtable` hit — whereas A adds a comparison to every reference-type caller to fix a case
only the object API reaches. B's cost is entirely in invalidation semantics, which is a design
question with a testable answer, rather than a tax on the hot path.

A third option worth weighing with them: cache the negative **only for `typeof(object)`**, inside
`GetServices`/`GetServicesSlow` rather than at the generic call site. That has B's zero-overhead
property and A's zero-risk property — `object` cannot become serializable, so the invalidation
question does not arise — at the cost of being a special case rather than a general fix.

**Fix on a main-facing branch either way** (Marc, 2026-08-15: "we might break tradition and fix it on
a main-facing branch") so 3.x gets it, and let it flow into v4 by merge. Whichever is chosen, the
`--probe` numbers above are the before/after gate.

**FIXED on main — [PR #1280](https://github.com/protobuf-net/protobuf-net/pull/1280)**, 2026-08-15,
by the third option: an early return for `typeof(object)` in `GetServicesSlow`, plus
`ObjectSerializerLookupTests`. **2272 → 0 B/call.**

**Merged to `main` as `afb97b2d` and merged back here**, 2026-08-15, so `--probe` now reports
**0 B/call** on this branch too. The route was: cherry-pick onto a branch off `main`, drop the local
copy so exactly one version existed, then take it back by merge. That avoided reconciling a
duplicate — and, the real reason for the care, avoided any review change to #1280 turning that
duplicate into a conflict. In the event #1280 merged unchanged, so the caution cost nothing and
proved nothing; it was still the right shape for a fix whose review outcome was unknown.

**Still open, and the larger half**: general negative-caching, for the auxiliary-type paths. #1280
fixes only `typeof(object)`, which is the one type where "never has a service" is guaranteed
(`Add(typeof(object))` is refused), so it needs no invalidation. Doing it generally does.

### B25. ~~Doc links in SOURCE still point at `protobuf-net.github.io`~~ — **CLOSED, main #1279**

Main's move to `docs.protobuf-net.dev` swept `docs/` only; roughly ten links remain in source —
`ThrowHelper`, `DataContractAnalyzer`, `AotMigrationAnalyzer`, `AddProtoModelCodeFixProvider` and its
tests, `Issue722`, `NullWrappedValueAttribute`. Two of those are **analyzer `helpLinkUri`s and
exception messages**, i.e. consumer-visible.

Deliberately not fixed on this branch: every one is present in main with the same URL, so it is
main's sweep to finish, and doing it here would put unrelated churn in a merge. Marc is handling it
(2026-08-15). Recorded so it is not lost if that lands after this branch merges — note
`AotMigrationAnalyzer.cs` is the one file both sides touch, so expect a small conflict there.

**Done by main #1279** (`d5324e64`), merged here 2026-08-15. A grep for `protobuf-net.github.io`
across `*.md`/`*.cs`/`*.csproj` now returns only this heading. The predicted conflict in
`AotMigrationAnalyzer.cs` did **not** materialise — both sides touched the file but not the same
lines, so it auto-merged. Leaving it to main was the right call: no unrelated churn in a merge
commit, and the sweep landed as one coherent change rather than a scattered follow-up.

### B26. ~~Span unrolls: every collection SHAPE done; element KINDs mostly done, BCL level variants remain~~ — **CLOSED 2026-08-19: all four items done**

**Priority note, 2026-08-17.** `[ProtoDataFormat]` merged into `v4` (#1276), and its headline use —
`[assembly: ProtoDataFormat(typeof(Guid), DataFormat.FixedSize)]` at level 300 — lands squarely on
the tier this entry still owes. `RawMemberMeasureBlocked` blocks a member on *any* non-default
`DataFormat` (bar a packed column and `Group` on a unary message) and `BclMeasurable` gates on the
default format outright, so an ambient declaration takes members off measure-first and **one blocked
member removes its whole contract, to a fixed point through every referrer**. The feature's own
fixture demonstrates it: `FormatDefault.output.cs` emits `RawRead_` and **zero**
`Measure_`/`RawWrite_`.

That is a gap here, not a defect there — but it changes the ranking twice over. The consequence is
**silent**: a consumer who turns the attribute on loses write throughput with no diagnostic and no
way to discover why, and the symptom is "it got slower". And the arms it needs are the *cheapest*
ones outstanding, because the formats this attribute makes common are constant-width — a level-300
`FixedSize` `Guid` is 16 bytes, `FixedSize` `DateTime`/`TimeSpan` is 8. Doing the constant-width
cases alone would cover the motivating use.

Worth considering alongside them: an **info-level diagnostic** when an ambient format demotes
contracts off measure-first. Nothing else tells the consumer, and "your model got slower for a
reason you cannot see" is precisely the failure this codebase keeps writing notes about.


Marc, 2026-08-15: *"ensure we use span based unrolls when possible for lists/arrays/immutable arrays
for regular non-packed writes and measures of all types."* Half done, and the halves are worth
separating because only one of them is a whitelist.

**Collection shape — done.** `RepeatedSpan` is the single decision point and covers all three:
`T[]` directly, `List<T>` via `CollectionsMarshal.AsSpan` (net5+, probed), `ImmutableArray<T>` via
`AsSpan()` (probed). Both `EmitRawRepeatedWrite` and `EmitRawRepeatedMeasure` go through it, so
wherever the raw path is taken there is no enumerator, packed or unpacked.

**Element kind — still a whitelist.** `RawRepeatedWritable` admits `Bool`, the integer kinds,
`Char`, `Single`, `Double`, `String`, plus `Message` through `RawRepeatedMessageTarget`. Absent, and
therefore still on the stateful path *and* still measure-blocking their contract:

| kind | state |
| --- | --- |
| `Bytes` (`List<byte[]>`) | **DONE 2026-08-16.** Length-prefixed and shaped exactly like `String`; `WriteRawBytes` emits its own length and the measure is `tag + varint(len) + len`. Admitted for the `byte[]` element spelling only. |
| `IntPtr`/`UIntPtr`, `DateOnly`/`TimeOnly` | **DONE 2026-08-16**, scalar *and* repeated. All four are plain varints — `WriteDateOnly` is `WriteInt32(DayNumber)`, `WriteTimeOnly` is `WriteInt64(Ticks)` — so no library surface was needed after all. |
| `DateTime`, `TimeSpan`, `Guid`, `Decimal` | **still open**, and the only ones that genuinely need library work. |

Every kind added stops blocking measure-first for the contract that holds it, and that exclusion
runs to a fixed point — so the reach is wider than the member count suggests.

#### The last four: level 200/240 DONE, the level variants remain

**Landed 2026-08-16** — all four compatibility-level BCL types now measure arithmetically at the
**default format**, which is the common case since level 200 is the default:

| type | measure | shape |
| --- | --- | --- |
| `DateTime`, `TimeSpan` | `BclHelpers.MeasureDateTime` / `MeasureTimeSpan` | one `MeasureScaledTicks`, since both serialize as that message |
| `Guid` | `BclHelpers.MeasureGuid` | constant: empty, or two `Fixed64` fields at one-byte tags = **18** |
| `decimal` | `BclHelpers.MeasureDecimal` | value-dependent: three fields, each omitted when zero, so `0m` has an empty body |

Each measure sits **beside its writer** rather than in `BclHelpers` with the public entry points —
the two must agree field-for-field and adjacency is the cheapest way to keep that true.
`BclHelpers` just forwards. They take no `ISerializationContext`, because a generated `Measure_`
has none.

Proven against **bytes protobuf-net actually wrote** (`BclMeasureTests`, 29 cases): serialize a
one-member contract, read the length prefix back out, compare. Not against a second copy of the
arithmetic, which would agree with itself. Verified able to fail.

**Still open**, in the order worth doing them:

1. ~~**`DataFormat.FixedSize` on `DateTime`/`TimeSpan`**~~ — **DONE 2026-08-19.** The flat eight-byte
   form under a `Fixed64` header, so the whole member folds to `len += tagLen + 8` — one literal, no
   length prefix, no body local. `BclFixedWidth` is the single decision point; `BclMeasurable` and the
   blanket `DataFormat != Default` gate in `RawMemberMeasureBlocked` both consult it, so the carve-out
   sits beside the ones for `Group` and packed rather than duplicating their shape. Ref-emit's own
   output (`BclFixedSize.reference.cs`) independently shows the `WireType.Fixed64` header the constant
   assumes, which is the check worth having — the arithmetic is otherwise self-confirming.

   **The tuple arm of this is defensive and unreachable**, and that is worth stating so nobody
   "tests" it: the third measure site fires on `contract.IsTuple`, for a tuple's own synthesised
   members, which carry no attributes and therefore no `DataFormat`. The arm is written anyway,
   because the failure mode when a path is missed is `len += 1 + ;` rather than a wrong number.
2. ~~**level 240+ `Timestamp`/`Duration`**~~ — **DONE 2026-08-19.** `MeasureSecondsNanos` sits beside
   `WriteSecondsNanos` on `PrimaryTypeProvider` and mirrors it exactly: both fields are omitted when
   zero, so a default `Timestamp`/`Duration` has an **empty body**, and negatives sign-extend to the
   ten-byte varint form (which `ProtoWriter.MeasureInt64`/`MeasureInt32` already account for).

   **`NormalizeSecondsNanoseconds` has to run first, with the same `isTimestamp` flag** — it is what
   decides the final pair, so measuring the un-normalised values would agree on ordinary inputs and
   disagree at every boundary. That is why `BclLevel240.input.cs` carries sub-second, exact-second and
   negative samples rather than a couple of ordinary dates.

   As predicted by item 3's restructuring, this needed **no generator change** beyond letting
   `BclMeasurable` through: `BclSuffix` already picked `Timestamp`/`Duration` for the writer, and
   `BclMeasureBody` follows it. `BclMeasurable` is now level-agnostic for all four kinds.
3. ~~**level 300 `GuidString`/`GuidBytes`/`DecimalString`**~~ — **DONE 2026-08-19.** All three stay
   length-prefixed, so the emitted shape is the usual `tag + varint(len) + len` and only the body
   measure differs: `GuidHelper.Measure` is a constant 16 or 36 (and **0** for `Guid.Empty`, which
   the writer short-circuits to an empty payload), while `MeasureDecimalString` formats for real with
   the same `Utf8Formatter` call as the writer — the only honest way to agree with it.

   **The structural change is the one worth keeping**: `BclMeasureBody` is now keyed on
   `BclSuffix`, *the same selector the writer uses*, instead of on the member kind. The level and
   format pick `Guid`/`GuidString`/`GuidBytes` and `Decimal`/`DecimalString`, and deriving measure and
   write from one function is what makes them unable to drift. It also means item 2 below needs no
   generator change at all beyond `BclMeasurable` — just the two new measures.

   `RawMemberMeasureBlocked`'s blanket format gate now asks `BclMeasurable` rather than carrying a
   second special case, so `FixedSize`-on-`Guid`-at-300 (the only format that reaches these) is
   admitted in one place.
4. ~~**repeated BCL elements**~~ — **DONE 2026-08-19.** The ordering trap was real and is exactly
   why nothing admitted them: the repeated branch of `RawMemberMeasureBlocked` runs **before** the
   BCL arm, so a single `List<DateTime>` dropped its whole contract back to write-to-count.

   **The key realisation is that measure and write eligibility are INDEPENDENT**, and already were:
   a *unary* BCL member is measurable while being written statefully (`WriteFieldHeader` +
   `BclHelpers.WriteX`). So there is no need for a raw repeated BCL *write* — the member keeps the
   stateful `RepeatedSerializer` path, and only the measure has to predict its bytes:
   `tag + varint(body) + body` per element, the unary shape in a loop.

   `RawRepeatedBclMeasurable` is the predicate. Two details: `RawScalarWireBits` does not know these
   kinds are length-prefixed (it answers for the raw *scalar* kinds), so the tag is forced to wire
   type 2; and the per-element body takes its own `bcl{n}` local rather than the shared `sub`, which
   is reserved for sub-message lengths and is declared by matching on `sub = Measure_`.

   Nullable elements are excluded — protobuf-net rejects null elements outright, so there is no wire
   form to agree with.

**B26 is closed**: every collection shape and every element kind now measures, at every compatibility
level and for the formats that reach them.

**The trap to expect, because it has now happened three times:** the measure emitter reaches BCL
kinds from **three** places — the nullable path, the tuple path, and the main switch — and each
asks `RawScalarMeasure`, which returns null for these and is dereferenced with `!`, emitting
`len += 1 + ;`. Landing `DateTime`/`TimeSpan` exposed the nullable one; widening to `Guid`/`decimal`
exposed the tuple one, via an *unrelated* fixture (`Diagnostics/TupleLevels`). Anyone adding the
level variants should expect a fourth. The goldens catch it; review did not.


#### The unary formatted scalars — DONE 2026-08-22

`FixedSize` and `ZigZag` on a unary integer scalar now measure, which is the tail this entry and B30
both pointed at as "the easiest arms, being constant-width". `FixedSize` folds to a literal;
`ZigZag` is a varint over the zig-zagged value, using the same shift pair `WriteRawZigZag32/64`
apply, inline rather than as a call.

Two things had to be right together, and only the second is obvious:

- **the tag's wire bits are not derivable from the KIND.** `ZigZag` is wire type 0 like any varint —
  `SignedVarint` is a protobuf-net distinction, not a wire one — while `FixedSize` is 5 or 1 by
  width. The measure sites took `RawScalarWireBits(member.Kind)`, which would have tagged a fixed32
  as a varint; they take `ScalarWireBits(member)` now;
- **it is deliberately UNARY only.** A repeated member with a format is either packed (which vets
  its own format and has its own measure) or blocked; admitting one here would reach
  `EmitRawRepeatedMeasure`, whose element wire type is still computed from the kind alone. The write
  is untouched throughout — it stays on `WriteFieldHeader` + `WriteInt32`/`WriteInt64` — which is
  the usual measure-and-write independence.

All three scalar branches were updated together (nullable, tuple, main switch), the trap `AGENTS.md`
names by number. `Formats.input.cs` gained a `Sized` contract because the existing `Formatted` one
carries an unpacked repeated ZigZag member, which is blocked and therefore takes the whole contract
— it could say nothing about whether a formatted scalar measures. That is the third time in this
session a new arm was green while never firing; **check the emitted output, not just the gates.**

### B27. ~~`AotDifferential` loads the generator from **Debug first**, whatever it was built as~~ — **FIXED 2026-08-19**

Found 2026-08-16 while merging main into v4: a `-c Release` run reported *"the generated model does
not compile"* against `WriteRawPackedVarint`, an API that exists on `schema-breadth` and nowhere
else — while checked out on `v4`, which neither defines nor emits it.

`Corpus.LoadGenerator` walks `new[] { "Debug", "Release" }` and takes the first
`protobuf-net.BuildTools.dll` it finds, so a **stale Debug build left behind by another branch wins
over the Release build the run was asked for**. The harness then compares a generator from one
branch against a library from another and reports the disagreement as a corpus failure, which is
exactly the wrong place to look.

Note this is *not* what #1264 fixed: that made the **corpus scan** follow the configuration the
harness was built as, and the generator load was left on its own Debug-first path. So the file
already contains the right idea, applied to the other half.

It is a sharp edge rather than a wrong answer — the run fails loudly rather than passing falsely,
and `rm -rf src/protobuf-net.BuildTools/bin/Debug` clears it. But it fails *blaming the corpus*, and
the same class of mistake ("a control that shares the code under test is not a control") has already
cost this project weeks once, in the packed arc. The fix is to load the configuration the harness
itself was built in, and to say so when the dll it picks is older than the library it is testing.

**Fixed 2026-08-19.** `LoadGenerator` now tries the `Configuration` const first — the same one
#1264 gave the corpus scan — and only then the other, announcing it when it falls back. Verified
three ways rather than assumed: with a stale `bin/Debug` planted, a Release run now picks Release
and matches 3058 at 100% (it previously failed with *"the generated model does not compile"*); with
only Release present, no note fires; and with only Debug present, the note **does** fire, so it is
not dead code.

**A staleness check was written and then removed**, which is worth recording because it looked
obviously right: "warn if the generator is older than the library it will be compared against". It
fires on a **three-second build-ordering gap** — i.e. on every ordinary build — and a warning that
cries wolf is worse than none, as B32's sixteen standing warnings demonstrate. Any threshold that
silenced it would have been invented, which is the objection that removed an earlier probe test in
B16. The configuration fix alone addresses the recorded failure.

### B28. Is `Impl*` dispatch a bottleneck on the CLASSIC write path? — **no on the real write; DEFINITIONALLY yes on the measuring pass**

Marc, 2026-08-16, having read how the two halves differ: the reader's `Impl*` family is **gone**
(zero occurrences in `ProtoReader*.cs`) — it went with the backend classes, replaced by one
`_source switch` in `GetNextBuffer`, i.e. a type test per *refill* instead of a virtual call per
*primitive*. The writer still has all 11, abstract on `ProtoWriter` and overridden three times
(`BufferWriter`, `Stream`, `Null`). Reasonable to suspect that of being a write-path bottleneck.

**The closest available measurement says no.** The `int32`-bypass fix (`notes/nano-writer.md`,
"Two findings from reading a golden") removed exactly that cost — runtime tag encode, `WireType`
set and reset, **and the `ImplWriteVarint32` virtual hop** — for the commonest member shape in
protobuf, and measured **10.192 → 10.207 µs (+0.15%)**, with the Google.Protobuf gauge drifting
2.5% between the same two legs. That was the fifth consecutive write-path micro-optimisation to
measure flat, and the payload census explains it: the descriptor set is **71.5% UTF-8 string
payload**, so per-field overhead is diluted.

**What IS costing the classic writer** is length discovery, not dispatch: `docs/aot.md`'s gRPC
table has the runtime model at **+85%** for measure+serialize over plain serialize (write-to-count
against the null writer, plus buffer-and-patch back-fill), against +51% for the generated model.
That is what measure-first replaces, and it is why B5's counting mode and the writer swap are one
piece of work — `ProtoWriter.Null` exists precisely to implement `Impl*` as "count, don't store".

**Still genuinely untested**: an *unpacked numeric-dense* payload, where there are no strings to
hide behind. The census note is explicit that the descriptor payload cannot speak for one. The
packed results (3.4×–32×) do not answer it either, since packing replaces the loop with a block
write. `PackedMatrix` already builds the columns, so running them unpacked through classic vs raw
would isolate per-field write overhead the way `PackedSizeBenchmarks` isolated sizing.

**But there IS one path where it is a bottleneck by construction: the NULL writer** (Marc, asked
after the above). `NullProtoWriter` never acquires a buffer — `CreateNullProtoWriter` returns
`new State(obj)`, whose constructor is `this = default; _writer = writer;`, and the file contains
**no** `state.Init`, `GetMemory`, `GetSpan` or lease anywhere. So `RemainingInCurrent` is
permanently 0, **every** raw op fails its room check and takes the `[NoInlining]` slow arm, and the
override counts instead of storing (`ImplWriteVarint32` → `Advance(MeasureUInt32(value))`,
`ImplWriteString` → `Advance(expectedBytes)`).

That is elegant — the polymorphism *is* the measuring switch, and no branch anywhere asks "am I
counting?" — and it means the answer to this whole entry sharpens to: **`Impl*` dispatch is not a
bottleneck on the real write, and is definitionally a per-primitive cost on the MEASURING pass**,
where the fast arm is unreachable. That is the `+85%` in the gRPC table, and it is exactly the pass
measure-first deletes. So the dispatch question and B5 are the same question asked twice.

Two details that follow, both checked rather than assumed:

- **the drift check (B16a) stays valid under the null writer**: `GetUncommitted` is overridden only
  by the buffer-writer and stream backends, so the null writer inherits `=> 0` and `Position64` is
  just `_position64`, which `Advance` maintains. A counted length is proven exactly as a written one
  is;
- **generated measurable contracts do not normally reach it**: `ProtoWriter.cs`'s
  `IMeasuringSerializer<T>` + `OptionTrySkipWritingWhenMeasuring` interception calls `Measure(...)`
  and caches the length instead of traversing. The null traversal is the fallback — a
  non-measurable contract, or `TryMeasureRaw` answering -1 for a non-writer context.

**Ranked low deliberately** (Marc): the raw path already demotes `Impl*` from the hot arm to the
overflow arm — every raw primitive is a `RemainingInCurrent` room check with a `[NoInlining]`
`Impl*` fallback, so the virtual call fires per *buffer boundary*, exactly as the reader's type
test does. So the question only characterises the **classic** writer, which is on a deliberate
go-slow as the control and the fallback. It matters for consumers who have not adopted
`[ProtoModel]` — and `docs/aot.md` shows that population got nothing from v4 on serialize
(20.59 → 20.39 µs) while deserialize improved 23%.

### B29. ~~`ProtoReader.cs` cites a `PORTING.md` that does not exist~~ — **FIXED 2026-08-19**

The "museum bridge" comment — the one that explains liquify/resolidify and is the best short
statement of how the legacy reader relates to `State` — ends *"Museum API, museum prices - see
PORTING.md"*. There is no such file anywhere in the repo (`git ls-files` finds nothing).

**Repointed rather than deleted**, since the pointer earns its place — it is what someone follows
when they wonder why the instance API is slow. It now names `notes/nano-core.md`, which actually
holds the arc and its cuts, and says outright that there is no `PORTING.md` so nobody goes looking
again. Writing a real porting guide is still worth doing if the museum API ever needs a migration
story for consumers; that is a documentation decision, not a dangling-link bug.

### B30. ~~`[ProtoDataFormat]` follow-ups~~ — **CLOSED 2026-08-22: all five items done**

Merged into `v4` on 2026-08-17. The feature is sound: **inert when unused** (with no declaration
anywhere the resolver returns `Default` and the emitted bytes are identical, so the blast radius for
existing consumers is zero rather than small), wire-correct where used (AotDifferential 100%, its
fixture covering nullable / repeated-nullable / map exemption / explicit-member-wins / `WellKnown`
promoting 200→240), and in the right layer — `Parse.cs`, the plan rather than the emit, so
`ClassicEmit` and raw both inherit it and neither engine diverges from the other.

Its measure-first cost is recorded in **B26**, which is where the work is. The rest:

1. **Generator-side caching and an early-out.** The runtime helper gained a cache after the
   contributor's own final review; `GetDataFormatDefault` did not. It walks the contract's base
   chain plus module plus assembly attributes **per member**, and builds a `Qualified` key before
   checking whether any declaration exists at all. This is the only cost that falls on compilations
   that never use the feature, which is what makes it grate against the `ProtoBufDisableBuildTools`
   promise that unwanted tooling costs one dictionary lookup. **Unmeasured** — the magnitude is not
   asserted here, only the shape.
2. **A refusal should name the ambient source.** `PBN3001: "DataFormat.ZigZag on a BCL type"`
   reported against a member carrying no format attribute is baffling, and it costs the whole
   contract plus its referrers.
3. **A declaration that can never match is a silent no-op** — `typeof(Guid?)`, `typeof(List<Guid>)`
   — because both sides unwrap the *member* but never the declared type. Analyzer-shaped.
4. **No `GetSchema` test.** The attribute rewrites the emitted `.proto` (`fixed64` vs `int64`,
   `bytes` vs `string` for a `Guid`), which is arguably its most user-visible consequence and is
   covered nowhere.
5. ~~**`decimal` + `ZigZag` is a live JIT/AOT divergence**~~ — **FIXED 2026-08-19.** `decimal` is now
   exempt from the ZigZag refusal, and the fixture proves the premise rather than asserting it:
   `DecimalZigZag.reference.cs` shows ref-emit emitting `WriteFieldHeader(1, WireType.String)` +
   `WriteDecimal` for the ZigZag member — **byte-identical to the plain one at field 2** — and
   `AotConformanceTests` compares our bytes against exactly that, so the comparison could not pass if
   the runtime refused the shape. Original note, retained because the reasoning is the reusable part:

   **PRE-DATES this feature.** The generator
   drops any BCL-kind member with `ZigZag`; the runtime *ignores* the format for `decimal` entirely
   (`ValueMember.cs`'s `ProtoTypeCode.Decimal` arm sets `WireType.String` unconditionally and calls
   `DecimalSerializer.Create(compatibilityLevel)` with no `dataFormat` argument). So the runtime
   model serializes and the generated model drops the contract and cascades. Reachable today with a
   plain `[ProtoMember(1, DataFormat = ZigZag)]`; `[ProtoDataFormat]` only widens the aperture.
   AGENTS.md already calls the refusal "a small deliberate over-reach" — the one-line fix is to
   exempt `decimal` from it.


#### Items 1, 2 and 4 — DONE 2026-08-22

- **1, the early-out.** `HasAnyDataFormatDeclaration` asks "does any declaration exist at all"
  before any per-member work, and asks it **without building a key**; the answer is cached for the
  contract rather than recomputed per member. So a compilation that never uses the feature now pays
  one attribute scan per contract instead of a base-chain walk plus a `Qualified` string per member,
  which is what made this grate against the `ProtoBufDisableBuildTools` promise. The magnitude is
  still unmeasured — the *shape* is what was wrong.
- **2, the refusal names the ambient source.** `PBN3003` now reads *"DataFormat.ZigZag on a BCL type
  (applied to this member by a `[ProtoDataFormat(typeof(System.DateTime), DataFormat.ZigZag)]`
  declaration on its contract, module or assembly, not by the member itself)"*. Phrased as a
  parenthetical because `Option` appends *" is not supported yet."* and the first draft ran into it
  ungrammatically — the golden `.txt` is what showed that, which is the reason to fixture a message
  rather than eyeball it. `Data/Diagnostics/AmbientFormatRefusal.input.cs` pins it, and is
  **contract**-scoped deliberately: the golden tests compile each input alone, but `AotRefGen` and
  `AotConformanceTests` link every fixture into one assembly, so an assembly- or module-scoped
  declaration would silently re-format every other fixture's members.
- **4, the schema tests.** `AmbientDefaultReachesTheEmittedSchema` and
  `AmbientDefaultSwitchesGuidBetweenStringAndBytesInTheSchema` cover the two shapes worth covering:
  width (`sfixed64`/`sint32`) and *kind* (a level-300 `Guid` is `string` by default and `bytes`
  under `FixedSize`). The first also carries a second `long` member with no attribute of its own, so
  a per-member rather than per-type default would show up.

**Item 3 — DONE 2026-08-22, as `PBN0031`** (it was `PBN0027` until the 2026-12-19 merge of `main`, where 3.4.57 had shipped that id for the bytes `OverwriteList` warning first). A declaration naming a type the resolver can never be
asked about (`typeof(Guid?)`, `typeof(List<Guid>)`, `typeof(Guid[])`) is now a warning naming the
type to use instead. The analyzer is the right layer rather than the generator: the declaration is
wrong wherever it sits, whether or not any contract in *this* compilation reaches it.

Registered on the **attribute** rather than on a declaration, so one callback covers every scope the
resolver reads — a type, a module, an assembly. `string` is excluded from the collection test
deliberately: it is a scalar here and a reasonable thing to declare a default for, despite being
`IEnumerable<char>`. The tests assert both directions, since a rule that never fires and a rule that
always fires look identical from a green build.

### B31. ~~An EXTERNAL serializer takes its member off measure-first~~ — **NARROWED 2026-08-22 to a non-measuring one**

`RawMemberMeasureBlocked` excludes any member whose sub-serializer is external:

```csharp
if (member.SubSerializer is not null || member.SubSerializerIsScalar
    || member.SubSerializerDynamic) return false;   // ...i.e. not raw-writable
```

and the exclusion runs to a fixed point, so the *containing* contract and everything referencing
it fall onto the classic write-to-count path with it. The comment at the site states the reason
and it is a good one: **a hand-written or deferred-category serializer frames itself and cannot be
second-guessed**, so there is nothing for `Measure_` to do arithmetically.

That has always been true of `[ProtoContract(Serializer = …)]`. What `[ProtoSerializer]` (#1275)
changes is the *reach*: a serializer can now be bound to a type **you do not own** — a BCL type, or
anything whose assembly cannot reference protobuf-net — so a single declaration can attach to a
widely-used value type and demote every contract that contains one. Narrower than B26's blast
radius (only explicitly-bound types, not every member of a scalar kind across an assembly), but the
same shape, and equally **silent**: no diagnostic says a contract left the fast path.

**Not a defect in the feature, and not fixable in GENERAL** — the whole point of a hand-written
serializer is that we do not know what it emits. But "in general" is doing a lot of work in that
sentence, and the 2026-08-22 Core audit narrowed it considerably: `Guid`, `decimal`, `DateTime`,
`TimeSpan`, `Duration`, `Timestamp` and `Empty` all measure now, so the serializers a real consumer
is most likely to meet through `[ProtoSerializer]` **do** answer. Two things could narrow it
further, the first now much more worthwhile than when it was written:

- an **`IMeasuringSerializer<T>` external serializer could be asked**, exactly as the classic engine
  already asks one (`ProtoWriter.cs`'s `OptionTrySkipWritingWhenMeasuring` interception). A
  hand-written serializer that implements the measuring interface is telling us it can size itself
  arithmetically; the raw path currently ignores that and blocks anyway;
- the **info diagnostic** proposed in B26 would cover this case too, since it is the same question
  from the consumer's side: *why did my model leave the optimised path?*

#### Narrowed and BUILT, 2026-08-22

Marc: *"presumably this logic for surrogates also applies to item 4 on our list?"* — it does, and the
first bullet above was already the answer; a ranked-list entry summarising this gap had meanwhile
claimed the opposite (*"unknowable at compile time by definition, so probably correctly out"*), which
is the summary being worse than the note it summarised.

**The size never needed to be knowable at compile time.** The measure runs at run time; all it has
to be is *arithmetic rather than a traversal*, and a serializer implementing
`IMeasuringSerializer<T>` is saying precisely that. So the member-level block is now
`SubSerializerMeasurable`, and the emitted measure delegates:

```csharp
sub = ((IMeasuringSerializer<Gauge>)SerializerCache.Get<GaugeSerializer, Gauge>())
    .Measure(context, WireType.String, tmp1);
len += 1 + MeasureRawVarint64((ulong)sub) + sub;
```

Four conditions, each for its own reason:

- **the serializer must implement the interface** for that exact target — an ordinary Roslyn check
  against `AllInterfaces`. Note this works for the **inbuilt** provider too: `GetSubSerializer`
  returns the expression `"null"` there because `PrimaryTypeProvider` is internal and a consumer
  cannot *name* it, but un-nameable is not un-**inspectable** — the symbol is right there. The
  measure names it through the public `TypeModel.GetInbuiltSerializer<T>(default, default)`;
- **the category must be KNOWN** (`SubSerializerIsScalar`/`SubSerializerDynamic` both refused). An
  undetermined category defers framing to `WriteAny` at run time, so the measure cannot tell whether
  a length prefix is in play — and a scalar one is framed by the serializer's own wire type, which
  is a different sum;
- **default `DataFormat` only** — `Group` on a unary message is otherwise allowed through, and is a
  different framing again;
- **no slot is reserved.** The write hands this member to the stateful engine, which computes its
  own length, so reserving here would shift every later length in the payload (gap B38's rule).

**This pays off much more since the same day's Core audit**, which made `Guid`, `decimal`,
`DateTime`, `TimeSpan`, `Duration`, `Timestamp` and `Empty` measuring — those are exactly the
serializers a real consumer meets through an inbuilt type or a `[ProtoSerializer]` declaration.

##### The surrogate half, and a formal DECISION on the rest

**Decided (Marc, 2026-08-22): a custom serializer that does not measure is a FALLBACK scenario, not
a gap.** It falls to the classic write-to-count path, which is correct and is what protobuf-net did
before v4; the cost is throughput, and the remedy is entirely in the consumer's hands — implement
`IMeasuringSerializer<T>` and the member, its contract and every referrer come back onto
measure-first. Nothing further is owed here, and this line exists so it is not re-argued as an
absence.

`RawMeasurableShape` now admits a delegating surrogate on the same test, so
`[ProtoContract(Surrogate = …)]` where the surrogate carries its own measuring serializer is
measured by converting and asking it. Verified end to end on **`AotNodaTimeSmoke`**, which is the
shape this exists for: `Instant` → `WellKnownTypes.Timestamp`, whose serializer became measuring in
the same day's Core audit. All four NodaTime types now emit a `Measure_`, **and so does the
consumer's own `Appointment` contract** — the cascade arriving, which is the actual payoff.

Two things about it are load-bearing:

- **measurable does NOT imply raw-writable here.** Such a contract has a `Measure_` and no
  `RawWrite_` — its body is the delegation. So `RawNativeMessageTarget` and
  `RawRepeatedMessageTarget` both exclude it (`DelegatesMeasure`), leaving a referring member on the
  stateful write and, critically, reserving **no slot**. Without that the member would call a static
  that was never emitted, breaking the consumer's build;
- **the fixed point must skip its members.** For these contracts `memberSource` stays the
  *underlying* type, so `Members` holds properties that are never serialized — the surrogate's
  serializer writes the whole body. Testing them would decide measurability on irrelevant shapes,
  and would have done so silently in either direction.

`ExternalSerializer.input.cs` grew `GaugeSerializer`/`Gauge` (measuring, message category) and a
`Panel` contract holding one. `Panel` is deliberately separate from `Holder`, which carries the
NON-measuring `Thing`: a measuring member there would have proven nothing, since one blocked member
takes the whole contract. The serializer's body is fixed-width so a wrong prefix is unmissable, and
a zero-reading sample is included because that body is written regardless.

**It also found a third spelling for `AppendFoldingLengthTemp`.** That helper declares the `sub`
local by matching assignment text, and knew `sub = Measure_` and `sub = state.RawSlots.Next()`. The
delegating form matched neither, so the first build emitted an undeclared `sub` — **in the
consumer's compilation**, which is where that class of mistake always lands. Same failure as when
the buffer spelling was added.

### B32. ~~`PublicAPI.Shipped.txt` has drifted~~ — **24 of 28 symbols fixed 2026-08-19; the residue is `#if DEBUG` API, which no tracking file can satisfy**

Noticed 2026-08-17 while running `AotRefGen`; **pre-dates both external PRs** and is nobody's recent
doing. `TypeModel.GetInbuiltSerializer<T>` produces `RS0016` (symbol not part of the declared API)
and `RS0017` (declared API symbol not found) simultaneously, in `protobuf-net.Core` and again in
`protobuf-net` via the type-forward — 16 warnings on a plain `v4` build. The declared entry has no
default values; the real one does.

Note this **contradicts a claim in `AGENTS.md`**, which says release tracking "is not actually
*enforced* here (the `Microsoft.CodeAnalysis.Analyzers` RS2000 rules are not active), so the table is
documentation rather than a build gate". That is true of the **RS2000** release-tracking rules and
false of the **RS0016/RS0017** PublicApiAnalyzers rules, which are plainly live and shouting. The
sentence should be narrowed when this is fixed.

**Investigated properly on 2026-08-19, and the first diagnosis above was too narrow.** A clean
per-configuration build shows **28 untracked public symbols**, and only four of them are the
signature problem described above:

- **24 were simply never declared**, and 20 of those are **our own**: the eight `WriteRawPacked*`
  and eight `MeasureRawPacked*` members from the packed arc, and the four `BclHelpers.Measure*`
  from B26's level-200 tier. The other four are `ProtoDataFormatAttribute` from #1276. All added
  public API and none added a tracking entry. **Fixed**: Debug now reports **zero**.
- **4 are `#if DEBUG`-conditional public API**, which is the real B32 and cannot be fixed by editing
  a file: `TypeModel.ForwardsOnly` exists only in DEBUG (a test hook), and
  `TypeModel.GetInbuiltSerializer<T>` has **two different signatures** — without default arguments in
  DEBUG (*"I always want these explicitly specified in the library code; so: enforce that"*) and with
  them in Release. One tracked signature cannot match both configurations: declaring the Debug form
  makes Release report `RS0016` + `RS0017`, and declaring both makes each configuration complain
  about the other.

  So the options are all design changes, not bookkeeping: drop the `#if DEBUG` split and enforce
  explicit arguments another way; suppress `RS0016`/`RS0017` project-wide (which loses the coverage
  that just found 24 real omissions); or accept the noise. **Left for Marc** — it is his deliberate
  mechanism, and the third option is what has been happening.

The lesson that generalises: those 24 omissions hid *inside* the 192-warning noise, which is exactly
the failure this entry predicted — "16 standing warnings are how a new one goes unnoticed" — except
the number was larger and the new ones were ours.

### B33. ~~Move the working notes into per-arc sub-folders~~ — **`main` DID IT, 2026-08-20; one open question left**

Marc, 2026-08-17; closed on the `main` merge of 2026-08-20.

**`main` performed this independently, and in the shape proposed here**: `notes/aot/coverage.md`,
`notes/aot/differential.md`, `notes/aot/findings.md` — sub-folder per arc, redundant prefix dropped,
alongside the `notes/editions/` that already existed. It also added `notes/readme.md` stating the
`docs/` vs `notes/` split, which is now the reference for it; `AGENTS.md` points at that rather than
restating it.

**The predicted conflict is exactly what happened.** This entry called a rename against a concurrent
edit "the one conflict class worth not inviting", and the merge produced three `rename/rename`
conflicts — the same file renamed two ways from the same base. Resolved to `main`'s layout
throughout. Git carried the content merge to *both* paths, so resolution was: keep `main`'s path,
delete ours, strip the markers. Cheap because both sides were only ever a self-referencing path
inside the file.

**What is still flat, and the one decision that needs re-taking:** `gaps.md`, `nano-core.md`,
`nano-writer.md`, `packed-writes.md` and `aot-schema-model.md` are untouched, since `main` never had
them.

- `aot-schema-model.md` → `notes/aot/schema-model.md` is uncontroversial and follows the convention
  exactly;
- `nano-*.md` / `packed-writes.md` want a folder of their own (`notes/nano/`?) — they are the
  reader/writer engine, not the AOT generator;
- **`gaps.md` stays at `notes/gaps.md`, and the question that looked open is answered.** This entry
  sent it to `notes/aot/gaps.md` on the grounds that "its content is entirely this arc"; the merge
  made that look wrong (C14 is *editions*, and `main` now has a `notes/editions/`). Sorting the file
  settled it, because it forced the sections to be read for what they are rather than for what their
  headings suggest: **A and C are the AOT generator** (C is `[ProtoSchema]`, the generator's schema
  front-end — C14 sits there because editions changed *that*, not because the file is about
  editions), while **B is the v4 engine** — the nano reader/writer, which is not the AOT arc at all.
  So no single sub-folder owns this file, and a top-level `notes/gaps.md` indexed from `AGENTS.md`
  is right. A split would also cut B35 in half, which reasons across the boundary by design.

The sweep cost stands at ~148 references across ~25 files, in `.cs` and `.proto` comments as well as
markdown, so whichever way it goes it is a sweep and not a `git mv`.

**Sorting the file turned up a worse filing problem than the folders, 2026-08-20.** Six entries —
**B22, B23, B23 (original), B24, B25, B26**, some 335 lines — were sitting *under the `## C. Schema
front-end` heading*, having been appended to the end of the file rather than to their section. They
are packed writes, span unrolls, `Serialize<object>` cost and doc links: nothing to do with
`[ProtoSchema]`. Anyone reading section C for "what is left in the schema front-end" got six
writer-arc entries, and anyone scanning section B for B24 did not find it.

Both series are now in numeric order (`B1`–`B37`, `C1`–`C14`), with `B1 addendum` and `B23 (original
entry)` riding directly behind their parents. The move was proven content-preserving by sorting the
old and new files line-by-line and diffing — **identical**, so it is pure reordering.

How they got there is not recoverable — the history is squashed and `--follow` does not reach past
the `docs/` → `notes/` move — so no mechanism is claimed here. What is worth keeping is the failure
mode: **the entries were individually correct and correctly numbered, so nothing about them looked
wrong**; only the heading above them was, and a heading is the one thing you do not re-read when
appending under it. A section heading is invisible from inside an entry. Check which one you are
under before adding to this file, and note that numeric order is now a property worth preserving —
it is what made this visible at all.

### B34. ~~**BLOCKER: PR #1282 (build-time gRPC proxies) lands before #1277**~~ — **MERGED 2026-08-20; the measurement held**

**Closed.** #1282 merged to `main` as `427e3e80` and was merged into `v4` on 2026-08-20. Every prediction below was made from a trial merge on 2026-08-17 and is recorded as written; what actually happened is at the end of this entry.


Marc, 2026-08-17. `grpc-aot-generator` → **`main`**, **+11,500 / −85 across 105 files**, and it will
land first. So #1277 absorbs it, not the other way round. Trial-merged against `schema-breadth` on
2026-08-17 rather than guessed at; the estimate below is from that merge, not from the diff size.

**The headline is that it does not go where we go.** Zero changes to `protobuf-net.Core` or
`protobuf-net` — no library changes at all, as intended. Its own weight is a new gRPC generator
(19 files under `protobuf-net.BuildTools`), its own test corpus (`Grpc/Data`, ~57 goldens) and a new
`AotGrpcSmoke` project.

**Nine conflicted files, of which one is interesting:**

| file | shape |
| --- | --- |
| `ProtoModelGenerator.Emit.cs` | **the same fix, twice** — see below |
| `docs/aot.md`, `AnalyzerReleases.Unshipped.md`, `PublicAPI.Unshipped.txt` ×3 | list appends |
| `Reflection/Descriptor.cs`, `Reflection/Internal/CustomProtogenSerializer.cs` | **generated output**; regenerate, never hand-merge — the latter is CI's "Generated model drift" gate |
| `src/version.json` | trivial |

**The `Emit.cs` conflict is not divergent work.** Both branches carry the *same* fix — a
`WriteCondition` (`Specified`/`ShouldSerialize`) must replace the `[DefaultValue]` guard rather than
compose with it — because it was made on `v4` and independently on `main`. **Ours is a superset**: we
also gate on `!member.IsRequired`. Resolution is take-ours, then check `#1282`'s new
`ConditionalDefault` fixture still says what it means to.

**The one shared file that matters auto-merges**: `ProtoModelGenerator.Parse.cs` gains **+17/−0**, a
call to `GrpcProxyGenerator.CollectPayloadsForModel` that seeds the model from `[ProtoGrpc]`
declarations. That is the entire functional coupling between the two arcs.

**Golden churn is 1 file, not 57.** Only `ConditionalDefault.{input,output,reference}.cs` touch
`Aot/Data`, and its `.output.cs` was generated on `main`'s emitter, so it will be stale against ours
(depth guard, folded length temps, drift asserts). Its ~57 `Grpc/Data` goldens contain no
`RawWrite_`/`RawRead_`/`Measure_` at all — checked — so our emitter changes cannot touch them.

**No diagnostic-id collision, and this is worth noting as evidence rather than luck**: #1282 takes a
fresh `PBN4000`–`PBN4018` block and *references* `PBN3000`–`PBN3013`, i.e. it was written against a
`main` that already had #1283's renumber. The owner table in `AGENTS.md` did its job first time out.

**Estimate**: well under an agent-session — five list-append resolutions, one take-ours, two
regenerations and one golden. The gate battery dominates the wall-clock, not the merging.

**Two things to watch, neither large:**

- the path is `#1282 → main → v4 → schema-breadth`, two hops, and the `Emit.cs` duplicate-fix
  conflict surfaces on the **v4** hop rather than ours;
- `CustomProtogenSerializer.cs` is committed generator output, so it churns on *every* hop; regenerate
  at each, and expect the final shape to be ours.


**What actually happened, 2026-08-20.** The shape was right and the estimate was right; two things
were missed, both additions from `main` rather than errors in the measurement:

- **the conflicts were nine, but not the nine listed** — the two hops predicted here collapsed into
  one, because #1277 had already squashed into `v4`. `Emit.cs` did not conflict at all (the
  duplicate `WriteCondition` fix resolved on the earlier hop, exactly as predicted), and neither did
  `PublicAPI.Unshipped.txt`. What conflicted instead was `AGENTS.md` (13 hunks, 12 of them the
  `notes/` rename from B33) and `docs/aot.md` (3, all additive — both sides added sections in the
  same places and both are kept).
- **`main` brought two new gates with it**, neither of which this entry anticipated, and both bit:
  - **release tracking is now enforced** (`RS2000`/`RS2001`/`RS2002` as errors). It failed the build
    on `PBN1900`. Not a collision — this entry was right that the id blocks do not collide — but a
    rule change about how ids must be *declared*. See the commit and the `AGENTS.md` note: the
    tracker discovers ids from `DiagnosticDescriptor` declarations, not from `SupportedDiagnostics`;
  - **`ReferenceProvenanceTests`** stamps every `*.reference.cs` with its input's sha256 and failed
    13 of our fixtures. Twelve were merely unstamped; one, `DynamicCategory`, was **genuinely stale
    and short a member**. A gate arriving and immediately finding a real defect is the argument for
    it.

**The gate battery after the merge, all green:** traversal build 0 errors; `BuildToolsUnitTests`
624/624 (Debug *and* Release); `AotConformanceTests` 1709/1709; `protobuf-net.Test`, `Examples` and
`protobuf-net.Reflection.Test` on net8.0 *and* net472; the corpus differential **3123 compared, 0
differ** (up from 2988 — the merge widened the corpus, 1392 → 1448 seedable, 93% emitted);
`AotSmoke` native win-x64 **19 IL warnings, matching the recorded baseline**, passing in both Release
and Debug; and `main`'s two new legs, `AotGrpcSmoke` (native) and `AotGrpcMetadataDiff`, both passing.

### B35. ~~Delimited (`DataFormat.Group`) writes did NOT get the optimized emit~~ — **DIAGNOSED AND FIXED 2026-08-19; delimited is now 4.5× FASTER than length-prefixed**

Marc, 2026-08-19, from `marc/bench-delimited-v4` (branched off `schema-breadth`). **Captured, not
started.**

**Provenance, and why it raises the stakes:** this came out of a write-up of the **editions**
feature — hence "delimited" rather than `Group`. That is not a naming footnote. **C14** records that
editions' `features.message_encoding = DELIMITED` *resurrects group encoding as a first-class
choice*, and that protobuf-net is "unusually well placed" because the wire form is already
implemented on both paths. B35 puts that premise in question: the framing editions promotes is the
one that got **none** of the v4 write optimisation, and is now 5.7× slower than the alternative it
used to beat.

**Corrected 2026-08-19, having first written the opposite:** editions is not pending. It **shipped**
— #1287, GA in **3.3.21** on 2026-08-17 — so "fix this before editions ships" was already too late
when it was written. The real shape is worse and more specific:

- **today, on 3.3.21**, a consumer who sets `features.message_encoding = DELIMITED` gets the
  *faster* framing — 14% at depth 512, 27% at depth 64;
- **on v4** the same consumer gets 81,270 ns against length-prefixed's 14,258. Choosing the
  spec-blessed option would cost them **5.7×**, and leave them 4% slower than the release they
  upgraded from.

So this is a **regression for users of a GA feature, arriving at the v4 upgrade** — not a scheduling
preference. It is worth weighing as a v4 release-blocker candidate on that basis: v4's whole pitch is
that everything gets faster, and this is a now-standard encoding choice, on the one wire form
protobuf-net backed 15+ years before the spec caught up, where it would not.

**C14 predicted it five days early** and the prediction is why the diagnosis has a favourite: that
entry warned on 2026-08-14 that groups defeating measure-first "would make an editions-delimited
payload slower rather than faster until it is fixed". B14 was marked done the same day. B35 measures
the predicted slowness anyway — so **"B14 regressed, or its fix never covered this shape"** outranks
the other two candidates below.

**The finding.** Length-prefixed framing got the optimized write emit; delimited did not. On
`schema-breadth`, delimited is now the slower framing in *every* serialize cell, by up to **5.7×**.
Serialize to `Stream`, deep chain of 512, ns, via the compile-time model, same source file on both
branches:

| framing | 3.3 | `schema-breadth` | |
| --- | ---: | ---: | --- |
| prefixed | 90,798 | 14,258 | **6.4× better** |
| delimited | 77,941 | 81,270 | **4% worse** |

Every other cell carries the same signature — prefixed improved 1.2–1.7×, delimited did not move.
**The two framings swapped places**: on 3.3 delimited was 14% faster at depth 512 and 27% faster at
depth 64; here it is 5.7× and 1.6× slower.

**The read path is fine** and is not implicated: deserialize improved on both framings (deep-512
prefixed 14,842 → 5,930, delimited 14,968 → 6,336) and now beats Google.Protobuf in all six cells.
Write emit only.

**Ruled out before filing** (Marc): not a runtime-model fallback — a generated model is closed over
compile-time types and would throw rather than reflect; not a payload difference — `Setup` asserts
byte-equality against Google.Protobuf for all four payloads, passing on both branches; not noise —
5.7× at StdDev under 1%.

**Repro**: `--filter *DelimitedEncoding*` on that branch. `SerializeDeep_ProtobufNet_Delimited` at
`Size=512` against its prefixed sibling is the single cell to watch.

#### DIAGNOSED 2026-08-19: a **repeated** grouped member disqualifies its whole contract

Not the stated hypothesis, and not a B14 regression. Established by emitting the benchmark's own
generated code (`-p:EmitCompilerGeneratedFiles=true` on `src/Benchmark`) and counting:

| contract | `Measure_` | `RawWrite_` |
| --- | ---: | ---: |
| `LengthPrefixedNode` | 6 | 4 |
| `DelimitedNode` | **0** | **0** |

Then the counterfactual, which is what makes it proof rather than correlation: **delete the one
repeated grouped member** and rebuild — `DelimitedNode` immediately emits **3 `Measure_` + 3
`RawWrite_`**. (The build then fails because the wide benchmarks reference `Children`; the generator
runs first, so the evidence is complete regardless.)

The benchmark's contract is:

```csharp
[ProtoMember(2, DataFormat = DataFormat.Group)] public DelimitedNode Child { get; set; }
[ProtoMember(3, DataFormat = DataFormat.Group)] public List<DelimitedNode> Children { get; set; }
```

`RawMemberMeasureBlocked`'s carve-out is `DataFormat == Group && Kind == Message &&
Repeated.Factory is null && Map.Factory is null` — so `Child` passes and **`Children` fails on
`Repeated.Factory is null`**. `RawRepeatedMessageTarget` independently requires `DataFormat ==
Default`, so a grouped repeated message is excluded from the raw repeated path in both directions.

**Two things make the effect much larger than the cause looks.** Measurability is a *static*
property of the contract, so the deep benchmark pays in full even though it never populates
`Children`; and the exclusion cascades to a fixed point, so a self-referential contract like this one
is removed entirely. That is the whole 5.7×: `Child` — the member the benchmark actually uses — would
have been emitted perfectly, and never gets the chance.

**B14 did not regress; its carve-out never covered the repeated case**, and says so: *"Restricted to
a unary message member: a grouped COLLECTION or MAP frames each element, which is a different sum and
is not attempted here."* What nobody drew out is that declining the *sum* costs the *contract*.
That is the general lesson worth keeping — in a fixed-point exclusion, "we do not attempt X" is never
local.

#### FIXED, and measured: 81,270 ns → 3,047 ns

All four sites landed together. Re-measured on the reporting branch, deep chain, `Size=512`,
`SerializeDeep_ProtobufNet_*`:

| | 3.3 | `schema-breadth` before | after the fix |
| --- | ---: | ---: | ---: |
| length-prefixed | 90,798 | 14,258 | 13,769 |
| **delimited** | 77,941 | 81,270 | **3,047** |

So delimited is **~27× faster than it was an hour ago**, and now runs at **ratio 0.22 against
length-prefixed — 4.5× faster**, having been 5.7× slower. The same shape holds at the other sizes:
0.22 at 64, 0.49 at 8. It also allocates nothing.

**That is the outcome B14 and C14 both predicted and neither had ever been able to show**: a
fully-grouped tree writes with **no measure pass at all**, so once it is admitted to the raw path it
must beat length-prefixed, which pays a measure plus a write. C14's claim that protobuf-net is
"unusually well placed" for editions is now true of the write performance as well as the wire form —
`features.message_encoding = DELIMITED` is, on v4, the fast choice.

The generated-code check that started this now reads: `DelimitedNode` **0 → 4 `Measure_` + 4
`RawWrite_`**, matching its length-prefixed twin.

#### The fix, scoped: four sites, and it must be done in one go

The arithmetic is easy — a grouped element is `start-tag + body + end-tag`, and both tags fold to the
same constant because the field number is shared and only the wire type differs (3 vs 4). It is the
same shape as `MeasureAddGroup`'s `len += 2 * tagLen + payload`, applied per element.

1. `RawRepeatedMessageTarget` — admit `Group` as well as `Default`;
2. `RawMemberMeasureBlocked` — drop `Repeated.Factory is null` from the carve-out, letting the
   repeated branch decide;
3. `EmitRawRepeatedWrite` — emit start/end tags per element instead of the `| 2` tag plus length
   prefix (it currently hard-codes wire type 2 for message elements);
4. the repeated measure arm — `len += 2 * tagLen + sub` per element instead of
   `tagLen + MeasureRawVarint64(sub) + sub`.

**All four together or none**: AGENTS.md's standing warning is that widening one of these predicates
without a matching measure arm makes the generator *throw*, surfacing as every model in the
compilation losing its `Instance` accessor with the real message buried in a `CS8785`. That trap has
bitten three times.

Worth a decision before starting, because it is a **widening** rather than a repair: the alternative
is to leave the sum unattempted and instead stop it costing the whole contract — but there is no
obvious way to do that, since a member either measures or it does not.

#### The stated hypothesis is contradicted by the code, which makes it MORE interesting

Marc's hypothesis, explicitly flagged unconfirmed: *the optimized emit declines group-encoded members
and leaves them on the classic bodies*. It fits the numbers exactly — v4-delimited ≈ 3.3-delimited
while v4-prefixed pulled 6.4× ahead.

But the emitter as written says the opposite, in two places, and **B14 is recorded as done**:

- `ProtoModelGenerator.Emit.cs` has a dedicated raw grouped-write arm whose own comment is *"THE
  point of a group, and the whole of gap B14: framed by a start/end tag pair rather than a length
  prefix, so there is no length to compute and the measure call is not merely cheap — it is ABSENT.
  A fully-grouped tree therefore writes without a single measure pass."*;
- `RawMemberMeasureBlocked` carves `Group` out of the blanket non-default-format block, for exactly
  this shape: `DataFormat == Group && Kind == Message && Repeated.Factory is null && Map.Factory is
  null`.

So a deep chain of grouped message members *should* be fully raw **and** measure-free — i.e. strictly
less work than the prefixed path, which pays Measure_ plus write. That is the reverse of what the
benchmark reports. Three ways that can be true at once, and they are what the diagnosis has to
separate:

1. the contracts are being dropped from the measurable/raw set **upstream**, for a reason unrelated
   to `Group` — the cascade runs to a fixed point, so one unrelated member would do it;
2. the carve-out is **not being reached** — e.g. the benchmark's chain member is not
   `ProtoMemberKind.Message` as the predicate requires;
3. **B14 regressed** since 2026-08-14 and nothing caught it, which would make this the first evidence.

#### Two cheap confirmations, neither needing a benchmark

- **Count the methods.** `-p:EmitCompilerGeneratedFiles=true` on the bench project, then count
  `Measure_`/`RawWrite_` for the delimited contract. This is the diagnostic `AGENTS.md` already
  prescribes — *"a model with zero of them is not exercising the raw writer at all, whatever its name
  says"* — and it distinguishes all three cases above in seconds. Note the trap recorded with it: an
  absent or empty `generated/` folder is indistinguishable from a generator that emitted nothing.
- **A `ClassicEmit` control on the same branch.** `[ProtoModel(ClassicEmit = true)]` for the
  delimited fixture: if v4-delimited ≈ v4-classic-delimited, that confirms it is on the classic
  bodies. This is a *better* control than the 3.3 comparison because it isolates emit mode without
  crossing branches or packages — and B18 exists precisely so that comparison is available.

#### Two things the report does not pin down

- **What the six cells are.** The read-path claim is "all six cells" and the write signature is
  "every other cell", but the matrix is never stated — a reader cannot reconstruct which
  depths/shapes/framings were run. Worth one line in the PR body.
- **Terminology.** The report says *delimited* throughout and the cause is `DataFormat.Group`; these
  are the same thing (proto2 groups, renamed "delimited" by editions), but the codebase says `Group`
  everywhere and a cold reader will be searching for the wrong token. Worth stating the synonym once,
  and it will matter more as C14 (editions) lands.

### B36. ~~`DataFormat.Group` vs editions' `DELIMITED`~~ — **DONE 2026-08-19: `Delimited` is the preferred spelling; `Group` kept, but hidden from IntelliSense**

Marc, 2026-08-19, agreeing the terminology gap is real: **at a minimum change the IntelliSense** on
the enum member so the link is explicit, and **consider** an alias `DataFormat.Delimited` with
`[Obsolete]` on `Group`.

**Landed as the suggested shape**, per Marc ("synonym sounds good… we'll call it a v4 addition"):
`DataFormat.Delimited = Group`, both members documented in terms of the other, and **`Group` is not
obsoleted**. Two risks were checked rather than assumed before doing it:

- **protogen's output cannot change.** The `{dataFormat}` interpolations in both code generators
  interpolate a **string** (`out string dataFormat`, assigned from `nameof(DataFormat.Group)`), not
  the enum — so the duplicate value can never make `ToString()` pick the other name in generated
  code. That was the one way a synonym could have done harm silently.
- **the public-API analyzers do track enum members** (`ProtoBuf.DataFormat.Group = 4 -> …` is in
  `PublicAPI.Shipped.txt`), so `Delimited` is declared in `Unshipped.txt` for Core *and* for
  protobuf-net's forwarded surface. RS0016/RS0017 are live here — see B32 — so omitting it would
  have added to that noise rather than being silently fine.

**`Group` is additionally hidden** — `[Browsable(false), EditorBrowsable(EditorBrowsableState.Never)]`
(Marc's call; I had argued against it, and he is the one who has to answer the support questions).
It matches the house pattern, though note every *existing* use of that pair here also carries
`[Obsolete]` — `RepeatedSerializer.CreateReadOnySet`, and three members of `TypeModel`. Hiding
without deprecating is new to this codebase.

Facts established by probe before doing it, since two of the three were guesses otherwise:

- **it compiles cleanly on an enum member** — no warning, and `EditorBrowsable` produces no build
  diagnostic of any kind, so nothing in our own tree or a consumer's starts complaining;
- **`ToString()` still returns `"Group"`.** For duplicate-valued members the *first declared* name
  wins, so the hidden name is the one the runtime reports. Harmless here — nothing stringifies a
  `DataFormat` (both code generators interpolate a `string` obtained from `nameof`) — but worth
  knowing before anyone reads a log and cannot find the member;
- **`[Browsable(false)]` alone would do nothing for this**: it targets the designer property grid.
  `EditorBrowsable` is the one that reaches IntelliSense, and only for *referenced* assemblies, which
  a consumer of protobuf-net satisfies.

**Unverified, and worth checking in a real IDE**: whether VS honours `EditorBrowsable` on enum
members specifically. It is honoured for referenced assemblies generally; enum-member support has
historically been patchy across versions, and nothing here can test IDE completion.

**protogen still emits `Group`** — deliberately, per Marc, for compatibility: emitting `Delimited`
would make newly-generated DTOs require a protobuf-net new enough to have it. So generated code
references a member that IntelliSense will not offer, which is the accepted cost.

Still true, and the reason `Group` stays: obsoleting it would raise warnings in `protogen`-generated
files consumers cannot edit.

The problem is now permanent rather than cosmetic: editions is **GA** (3.3.21) and the spec's word
for this encoding is `DELIMITED`, while the codebase says `Group` everywhere. Anyone arriving from
the editions documentation — including whoever writes the next bug report, as B35 shows — greps for
the wrong token and finds nothing.

**The doc change is unambiguous and free.** `DataFormat.Group`'s XML summary should name
`features.message_encoding = DELIMITED` outright, so IntelliSense closes the gap at the point of use.
Same for `[ProtoMember(DataFormat = …)]` and the `[ProtoInclude]`/`[ProtoMap]` overloads that take
one.

**The alias is a compatibility question, not a naming one**, and that is the part worth knowing
before deciding:

- `nameof` saves us from the obvious trap. Duplicate-valued enum members make `ToString()` pick
  unpredictably between the two names, but the codegen path uses `nameof(DataFormat.Group)`
  (`CSharpCodeGenerator.cs:979`, and the VB twin), which is compile-time and unambiguous. So an alias
  would *not* silently flip generated output.
- **`[Obsolete]` on `Group` is the disproportionate part.** protogen writes that token into consumer
  source — `tw.Write($", DataFormat = global::ProtoBuf.DataFormat.{dataFormat}")` — so obsoleting it
  makes every contract-first consumer's **generated** DTOs raise warnings in code they did not write
  and cannot edit. Fixing that means flipping protogen to emit `Delimited` in the same release, which
  then makes newly-generated DTOs require the newer protobuf-net. A rename would be paying a
  compatibility cost for a vocabulary problem.
- a `case DataFormat.Group: case DataFormat.Delimited:` pair is **CS0152** (duplicate label), so any
  consumer switching on the enum has to pick one. Minor, but it is the kind of thing that surfaces
  after the fact.

**Suggested shape, if it is wanted at all**: add `Delimited` as a documented synonym, do **not**
obsolete `Group`, and leave protogen emitting `Group` until there is a reason to break that. New
code and editions-driven users get to write what the spec says; nobody's build starts warning. The
XML doc alone may be enough — it costs nothing and fixes the discoverability problem, which is the
actual complaint.

### B37. Incoming from `main`: new analyzers will fire on existing fixtures

Marc, 2026-08-19, as a heads-up rather than a defect: new analyzers on `main` (the
`[DefaultValue]`/implicit-default family — see the open `marc/analyzer-*` PRs) will trigger against
**pre-existing tests whose default-value setups conflict**. Expect noise on the next `main` → `v4`
merge that is nothing to do with whatever change is being merged.

**Suppression in the affected fixtures is fine** (Marc), because those fixtures exist to pin a
*known state* — several deliberately encode contradictory or degenerate declarations precisely so
the behaviour is nailed down. `Partial.input.cs` already sets this precedent, suppressing `PBN0008`
and `PBN0010` with `#pragma` rather than the analyzer being changed: pinning a precedence rule
requires a contradiction to resolve, so there is no version of that test the analyzer would allow.

The thing to avoid is the reflex of "a warning appeared, soften the analyzer". Where a fixture is
deliberately contradictory, suppress at the fixture and say why in a comment; where it is *not*, the
analyzer has found something and the fixture is wrong.

### B38. ~~Length-prefixed writes lag Google.Protobuf on wide graphs~~ — **BUILT 2026-08-21: positional length transport, 1.3×–2.3×, and wide-512 now leads Google**

Marc, 2026-08-21: *"iirc there's still some scenarios in the tables where we lag Google.Protobuf -
from memory, serialize prefixed?"* Correct, and `docs/delimited.md` concedes it in its own closing
bullet: *"Google still leads the length-prefixed writes of wide graphs."*

**Which cells, exactly** (`BufferWide`, re-measured on `v4` at 4270ee79, unchanged from the doc):
every **length-prefixed** serialize of a *wide* graph, plus the shallow `deep, 8` pair — Google by
1.5×–2.3×. Every delimited cell and every deserialize cell is ours, and the deep prefixed cells are
ours by 4×–56× (Google's `CalculateSize()`-per-level goes quadratic).

**It is not B35 repeating.** The first check was the B35 diagnostic — count `Measure_`/`RawWrite_` in
the benchmark's generated model. Both contracts emit them; the prefixed path *is* on measure-first.

**The tell is internal, and needs no comparison with Google at all.** Measure-first should cost about
**two passes**, so prefixed ought to land near 2× delimited. It was landing at **3.6× (wide)** and
**6.3× (deep)**. That excess is the whole story.

**What it is:** `state.RawLengths` is a `Dictionary<object, long>` with a custom
`IEqualityComparer<object>` (`NetObjectCache.RawLengthComparer`), so every operation is an interface
call plus `RuntimeHelpers.GetHashCode`. The delimited writer performs **none**, which is exactly why
it is the floor.

**The count per node is 2 or 3, depending on shape, and the difference matters** — an earlier
version of this entry said "three" flatly, which is wrong for the wide case. The emitted write site
is `if (!TryGetValue(x, out len)) { len = Measure_(x); lengths[x] = len; }`, i.e. **lazy**: the probe
*is* what triggers the measure, so there is no separate lookup afterwards.

- **wide** (leaf children): probe-miss + insert = **2**. `Measure_` on a leaf touches the dictionary
  not at all.
- **deep**: the first write site's miss triggers one measure walk that inserts every descendant
  (miss + insert each), and the write then descends hitting each = **3**.

**Isolated by construction rather than by inference** — `src/Benchmark/LengthCarrierBenchmarks.cs`,
which holds writer, graph and output bytes constant and varies *only how a measured length reaches
its write site*: the generated statics (dictionary) against a hand-written pair carrying the same
lengths in an append-only `long[]` consumed by index. Both are checked **byte-for-byte** against the
model in `[GlobalSetup]`, and the hand-written pair carries the same depth guard,
`ThrowUnexpectedSubtype` and null-element checks the generated one does, so the comparison is fair.

| shape, n | dictionary (today) | ordered array (eager) | delimited (floor) | gain | Google | vs Google after |
| --- | ---: | ---: | ---: | ---: | ---: | --- |
| wide, 8 | 187 | 129 | 86 | 1.44× | 93 | 1.39× behind |
| wide, 64 | 1,155 | 678 | 334 | 1.70× | 641 | 1.06× behind |
| wide, 512 | 9,058 | 5,226 | 2,514 | 1.73× | 5,258 | **level** |
| deep, 8 | 219 | 107 | 81 | 2.05× | 108 | **level** |
| deep, 64 | 1,624 | 618 | 291 | 2.63× | 6,776 | **11× ours** |
| deep, 512 | 13,967 | 5,125 | 2,233 | 2.73× | 787,929 | **154× ours** |

**The change takes every cell Google currently leads to level or ahead, bar the two smallest wide
payloads** — and what is left there is fixed per-call cost, not framing. **B39 measures it**: 28 ns
of that is opening and shutting a writer with nothing written at all, which is 30% of Google's entire
93 ns at wide-8, and another ~28 ns is `Serialize<T>` dispatch that a typed overload removes. Neither
is the length machinery, and neither is touched by this entry.

**A caveat on the Google column, since it applies to every table above:** those figures are Google's
*whole public path* (`value.WriteTo(bufferWriter)`), while the array prototypes called
`ProtoWriter.State.Create` directly and so skipped `TypeModel.Serialize<T>`. Like-for-like at the
public API, add B39's dispatch cost back to our side until the typed overloads exist — which is
exactly why B39 is worth doing alongside this.

**The right-hand columns are the proof, not the left.** Removing the dictionary moves
prefixed-over-delimited from 3.6×/6.3× to **2.1×/2.3×** — which is what two passes *should* cost.
The anomaly is fully accounted for; what remains is the irreducible price of needing a length.

**Against Google this closes the gap but does not beat it**, and that correction matters: at
wide-512 it is 5,235 against Google's 5,258, i.e. **level**, not ahead. At wide-64 (677 vs 641) and
wide-8 (130 vs 93) we would still be a little behind, on fixed cost. The deep cells were never in
question.

**Why the cache is expensive here is a design point, not a bug.** In the generated raw path the
`Measure_` statics are a single recursive arithmetic traversal, so within one measure pass every node
is visited once *by the shape of the recursion*. What the dictionary buys is **lazy** measurement:
`RawWrite_` measures a child on cache-miss at the write site, and the entries that measure deposits
are what stop the next level re-measuring — without it, lazy measurement is O(n²) in depth. So the
dictionary is not redundant; it is what makes the *current* scheme linear.

An ordered array is therefore **not a drop-in replacement for the container** — it is a different
scheme: **measure eagerly at the raw boundary, then write**, with position as the correlation. That
is already what the `IMeasuredProtoOutput` path does, so it is not a new idea in the codebase.

**Do not confuse this cache with the classic one.** `NetObjectCache` holds two: `_knownLengths`
(keyed by `ObjectKey`) serves the **classic** measure-by-writing path, where memoisation genuinely
prevents 2^depth crawls and `AtMostTwiceHoweverDeepTheNesting` pins it — note that test builds a
`RuntimeTypeModel`, so it does not exercise `_rawLengths` at all. `AGENTS.md`'s "AT MOST TWICE"
paragraph explains the raw cache using the classic cache's rationale, which is how this sat
unexamined. The invariant itself is unaffected: eager-measure-then-write is still exactly two passes.

**EAGER measure is not a detail of the prototype, it is REQUIRED — proven by getting it wrong.**
The obvious refinement is to keep the generator's existing *lazy* shape (measure triggered from the
write site) and just swap the container: mark the cursor, measure, rewind, consume. It is faster on
wide graphs — 4,084 ns against eager's 5,226 at wide-512, because a leaf child is measured inline
immediately before being written instead of the child list being walked twice. **And it is O(n²) on
deep ones: 586,745 ns at depth 512, against 5,125 eager.** Every level re-measures everything below
it, which is precisely Google.Protobuf's 787 µs shape.

The reason is the one this entry already records and the author still walked into: **the dictionary's
probe is what makes lazy linear.** Take the probe away and the only thing that can stop the
re-measure is having measured the whole subtree up front. So the choice is not "eager or lazy" — it
is "dictionary + lazy" or "array + eager", and the array pays a second traversal of every child list
(~30%) as its entry fee. It still wins by 1.7×–2.7× regardless, because zero hashing is worth more
than one extra traversal.

Recorded because the wide-only measurement looks like a free further win and is a trap. A refinement
does exist — measure lazily where the contract statically cannot contain another length-prefixed
sub-message — but it does **not** fire for the common shape: `Node` *declares* sub-message members
and merely holds null in them at run time, so the static test says no. Not worth building on that
evidence.

**What it would cost to build, and the risk to weigh** (not started — decision owed):

- an ordered array is **positional**, where a dictionary is self-correcting by identity. It is sound
  only while `Measure_` and `RawWrite_` visit sub-messages in the same order — true by construction
  (one plan, identical guard conditions, slot taken pre-order before recursing) but a real coupling.
  `DebugAssertPosition` already catches a desync in DEBUG; a Release-cheap "the write consumed
  exactly as many slots as the measure produced" check is worth having too;
- **mutation between the passes gets worse, not merely equally bad.** Today a stale length corrupts
  one field; positionally it shifts every subsequent field. Both are already why
  `[ProtoBeforeSerialization]` disqualifies measure-first, so this narrows no supported scenario;
- **the shape that would genuinely break positional is UNSTABLE ENUMERATION, not aliasing** — a
  member whose second traversal yields different items (a lazily-evaluated `IEnumerable<T>`, or a
  derived collection whose `GetEnumerator` is a hiding redeclaration). **That is already closed, for
  an unrelated reason.** `RawRepeatedMessageTarget` admits only `CreateList`/`CreateVector` with
  `!TakesCollectionType`, and `RawRepeatedWritable` adds `CreateImmutableArray` on the same terms —
  i.e. `List<T>`, `T[]` and `ImmutableArray<T>` **exactly**, all traversed as a span over a backing
  array. Derived lists are already excluded with the comment *"foreach binds to the DECLARED type's
  GetEnumerator, which could be a hiding redeclaration"*. So the conservatism that protects the
  write already supplies the determinism positional indexing needs, and nothing reaching the raw
  path can enumerate differently twice. Worth re-checking if those predicates are ever widened;
- **aliasing does NOT break it, and does not even flip the verdict** (Marc raised this: one instance
  used several times in parallel, not recursively). Correctness holds *because* the array does not
  dedupe — each occurrence takes its own slot and its own recursive slot-run, and both passes
  traverse every occurrence, so they stay in lockstep. Only the memoisation is lost: the dictionary
  measures a shared subtree once and the array measures it per occurrence, bounded at 2× the total
  traversals (`m + k·m` visits against `2·k·m`). Measured on a root holding the **same** 9-node
  subtree instance *n* times, bytes asserted identical:

  | n | dictionary (today) | ordered array | delimited | gain |
  | ---: | ---: | ---: | ---: | ---: |
  | 8 | 908 | 609 | 404 | 1.49× |
  | 64 | 6,182 | 4,469 | 2,874 | 1.38× |
  | 512 | 48,855 | 35,725 | 22,548 | 1.37× |

  So the array wins even where the dictionary is at its best: re-measuring a small shared subtree is
  cheaper than the hashing that avoiding it costs. 1.37× is the **floor** of this change, against
  1.74×/2.77× on ordinary trees;
- the array must ride the same lifecycle the dictionary does in `NetObjectCache` — the null-writer
  sidecar and `MeasureState`→`Serialize` hand-off both share it today;
- **a positional cursor cannot cross the classic-interop boundary, and this is the one real design
  constraint.** `TryMeasureRaw` hands the cache out so the classic engine's measure hook
  (`ProtoWriter.Measure` → `IMeasuringSerializer<T>.Measure`) can fill it, and a *later*
  `ISerializer<T>.Write` → `RawWrite_` consumes it. Those are separate calls with arbitrary work
  between them — the engine may measure several objects before writing any, which is what
  `SetKnownLength`/`TryGetKnownLength` exist for. Identity spans that; a cursor does not. Three ways
  out, in preference order:

  1. **a boundary map** — an identity map used *only at crossings*, `object → cursor start`.
     `Measure_` entered through the hook records where its run began; `RawWrite_` entered through
     `Write` looks it up **once** and consumes positionally from there. One hash per crossing, zero
     per node, and "at most twice" holds everywhere;
  2. use the array only when the whole model is raw-measurable — a compile-time property the
     generator already has — and keep today's dictionary otherwise;
  3. accept that a classic-interop subtree measures twice and writes once (three passes).

  **Decided (Marc, 2026-08-21): 1, falling back to 2; 3 is out.** The ordering turns on one
  distinction that is easy to miss — and did get missed once here, which is why it is spelled out:
  **3 is the only option that makes anything WORSE than today.** A mixed model goes from two passes
  to three. 2 merely declines to *improve* mixed models, leaving them exactly where they are, so the
  worst case is a missed opportunity rather than a regression — and it turns "be fully raw" into an
  incentive instead of turning "not fully raw" into a new penalty. Marc: *"having the entire trick
  only good on full raw mode is fine: it is a reason to drive full raw."*

  Note this does not touch the measurements above: `DelimitedModel` is fully measurable, so the hook
  never fires on the measured path.


**There is NO cheap partial. Both candidates were tried and both fail** — recorded because each
looks obviously right until checked, and the first was offered here before it was.

- **`CollectionsMarshal.GetValueRefOrAddDefault` is unusable in this position.** The idea was to
  collapse the measure side's probe-then-insert into one hash. But the `ref` it hands back is
  invalidated by *any* later mutation of the dictionary, and the recursive `Measure_` sitting between
  the probe and the store inserts every descendant into **that same dictionary** — so by the time the
  child's length is written through the ref, the ref points at the old bucket array. Demonstrated
  rather than reasoned: take a ref, insert 64 entries, write 42 through it, read back — **0**. The
  value is lost silently, which is the worst available failure. Reordering to measure-then-add
  removes the hazard but also removes the probe, which is the next bullet.

  It would also have needed a TFM condition: `GetValueRefOrAddDefault` is **net6+**, and
  netstandard2.0/net472 have no `CollectionsMarshal` at all (verified by compiling). The existing
  `listAsSpan` probe would not have covered it — `AsSpan` is net5+, so the capabilities differ by a
  version and need separate probes, exactly as `immutableArrayAsSpan` already does for its own reason.
- **"drop the measure-side probe" cannot be done either, because in the lazy scheme the probe IS the
  mechanism.** Without it, `RawWrite_` re-measures each child's whole subtree at every level, which
  is O(n²) in depth — precisely the shape that makes Google.Protobuf's prefixed deep case 787 µs.
  Measured in the eager framing where it *is* expressible: 11,936 ns → 10,162 ns at wide-512, still
  far worse than the array's 5,235 and worse than today's lazy 9,087.

**The ordered array needs no framework API whatsoever**, so unlike either partial it carries **no TFM
condition** and helps a netstandard2.0 or net472 consumer exactly as much as a net10 one. Given the
partials are dead, it is this or nothing.

**BUILT AND VERIFIED, 2026-08-21.** `ProtoBuf.RawLengthBuffer` replaces the dictionary on the
generated raw path. Measured on the **public** path (`model.Serialize` to an `IBufferWriter`), so
like-for-like with Google's `value.WriteTo`:

| shape, n | was | now | gain | Google | vs Google |
| --- | ---: | ---: | ---: | ---: | --- |
| wide, 8 | 214 | 168 | 1.28× | 97 | 1.73× behind |
| wide, 64 | 1,173 | 696 | 1.68× | 664 | 1.05× behind |
| wide, 512 | 9,091 | 5,150 | 1.77× | 5,179 | **ours** |
| deep, 8 | 226 | 146 | 1.55× | 112 | 1.30× behind |
| deep, 64 | 1,636 | 757 | 2.16× | 6,174 | **8× ours** |
| deep, 512 | 14,044 | 6,034 | 2.33× | ~788,000 | **130× ours** |

The remaining small-payload gap is **B39**, not this: fixed writer setup plus `Serialize<T>`
dispatch, neither of which the length machinery touches.

**Three things were got wrong on the way, every one caught by a gate rather than by reading**, and
none of them predictable from the design. They are the durable content of this entry:

1. **Measure-eligibility is WIDER than write-eligibility.** The measure arm takes anything in
   `measurable`; the write arm additionally refuses a nullable member, a non-default `DataFormat`,
   and more. Under a dictionary that asymmetry was free — an entry nobody read cost nothing.
   Positionally, a slot nobody consumes shifts every later length. A sub-tree the write will not
   walk is now measured with **`RawLengthBuffer.Discard`**, which suppresses reservation all the
   way down. (It was a literal `null` until 2026-08-22, which did *not* suppress anything — the
   callee's `Reserve()` sites are unconditional. See B15.)
2. **A contract can be raw-WRITING without being MEASURABLE**, in which case nothing has filled its
   slots and each site must measure on demand — exactly what the dictionary's `TryGetValue` *miss*
   did ("the miss arm serves a root write"). Removing the probe removed that arm. It is a
   compile-time question, so the emitter asks whether the *enclosing* contract is measurable.
3. **A grouped sub-message consumes no slot**, and a fully-grouped tree consumes none at all, so it
   must not be given a measure prologue. Emitting one unconditionally cost **2,453 ns → 3,934 ns**
   on a 512-wide grouped graph — quietly undoing B35. The prologue is gated on a transitive
   slot-consumer set.

Points 2 and 3 are why **the slot belongs to the CALL SITE, not to the contract being measured**: a
slot is reserved exactly where the write calls `Next()`, one for one, in order. The first draft had
`Measure_` claim a slot for itself, which cannot express "measured but not read".

**Gates:** `AotConformanceTests` 1709/1709; corpus differential **3123 compared, 0 differ**; goldens
624/624; `protobuf-net.Test`, `Examples` and `protobuf-net.Reflection.Test` on net8.0 *and* net472;
the "Generated model drift" CI gate clean; native publish **19 IL warnings, the recorded baseline**,
passing; and `AotSmoke -c Debug`, where `DebugAssertPosition` checks every length-prefixed write
against the bytes actually written — the sharpest available test of a positional scheme.

**One measurement still owed:** delimited reads ~4% (wide) and ~7% (deep) above its pre-change
figure. The grouped path emits identical code, so this is most likely run-to-run variance between
sessions rather than a regression — but it was not measured in the same session, so it is recorded
as unconfirmed rather than dismissed.

**The edit list, enumerated from the source rather than estimated** (14 sites; the slot layout above
is what keeps it this small):

*Core* — `NetObjectCache` gains `long[] _rawSlots`, an append high-water `int`, a read cursor, and
the boundary map `Dictionary<object, int>` (reusing the existing `RawLengthComparer`). All four ride
the lifecycle `_rawLengths` already has: cleared by `ClearAndMaybeTrim`, and **swapped** by
`InitializeFrom` — that swap is the `MeasureState`→`Serialize` hand-off, deliberately O(1) rather
than a copy (a copy once cost 22 KB and 11%), so the count and map swap with the array and the read
cursor resets. `ProtoWriter` exposes it, `ProtoWriter.State.Raw.cs` carries the API
(`Reserve`/`Next`/`Mark`/`SeekTo`/`RecordBoundary`/`TryEnterBoundary`), and **every new member takes
`[Experimental("PBN9002")]`** — the policy in `AGENTS.md`, which is easy to skip because the repo
`NoWarn`s it and nothing here fails. `TryMeasureRaw` hands out the slot buffer in place of the
dictionary. New members go in `PublicAPI.Unshipped.txt` with the `[PBN9002]` prefix.

*Generator* — `Measure_` swaps its `Dictionary<object, long>` parameter, claims `int self =
slots.Reserve()` on entry and writes `slots[self] = len` before returning; its four sub-message sites
lose the probe-and-insert and simply recurse. `RawWrite_`'s four sub-message sites lose the
probe-and-insert and read `state.RawSlots.Next()`. **The two struct arms collapse into the general
one** — today they are special-cased ("a struct has no reference identity to key on") and call
`Measure_` directly; positionally a struct child is an ordinary slot, so that carve-out disappears
rather than needing a new branch. The entry points do the eager measure and the seek, and
`IMeasuringSerializer<T>.Measure` records the boundary.

*Gates* — every `.output.cs` golden churns (regenerate in **Debug**, review the diff); no
`.reference.cs` moves, since ref-emit is untouched. Add the Release-cheap check that the write
consumed exactly as many slots as the measure produced, to sit alongside `DebugAssertPosition`.

**A methodological note, because the harness caught the author out.** `DictBaseline` — a hand-written
copy of the current scheme, added to prove the harness reproduces `Generated` before trusting deltas
from it — came in at **11,936 ns against `Generated`'s 9,087**. It was not faithful: it measured
*eagerly* and then wrote, where the generator measures *lazily* at the write site. That is a second
full traversal of every child list, and it costs 31%. Two things follow: the "3 hashes everywhere"
claim above was wrong, and **eager-vs-lazy is itself worth ~30% independently of the container** — so
the ordered array pays that traversal cost and still wins by 1.74×, rather than being flattered by it.

**A secondary, smaller finding fell out of making the comparison fair:** the per-node guards
(`ThrowUnexpectedSubtype` plus the null-element test) cost ~745 ns across 513 nodes, ~1.45 ns/node —
14% of the prefixed time at wide-512. `sealed` elides `ThrowUnexpectedSubtype` and Google's generated
DTOs *are* sealed while this benchmark's are not, so a slice of the residual wide gap is that rather
than framing. `docs/aot.md` already records the effect at ~0.6% on a message-dense payload; on a
graph this node-dense it is larger.

### B39. ~~The `Serialize` entry path costs ~28 ns a call~~ — **typed overloads BUILT 2026-08-21; they recover 17 ns of the 28, and the writer-setup floor is now the larger half**

Marc, 2026-08-21, prompted by B38's small-payload residue: *"is our Serialize path wrong? what
happens if we add per-root-type typed (non-generic) Serialize methods that take overload priority
away from the existing setup code... maybe experiment with a manually added single example rather
than write the generator code?"* Done exactly that way — one hand-written overload on the
benchmark's model, not a generator change.

**First, a correction to how B38's comparison was framed.** Google's side of that benchmark is
`value.WriteTo(bufferWriter)` — one interface call — while the array prototypes called
`ProtoWriter.State.Create` directly and so **skipped `TypeModel.Serialize<T>` entirely**. Comparing
our path-minus-dispatch against Google's whole path flattered us at the small end. Everything below
is like-for-like.

| n | `StateOnly` | via `Serialize<T>` | typed overload | saved | array + typed | Google |
| ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| 8 | 28 | 216 | 188 | **28** | 129 | 93 |
| 64 | 28 | 1,178 | 1,152 | **26** | 679 | 641 |
| 512 | 28 | 9,127 | 9,089 | **38** | 5,272 | 5,258 |

**The typed overload works and recovers essentially all of the dispatch.** A non-generic
`Serialize(IBufferWriter<byte>, TRoot)` on the model beats `TypeModel.Serialize<T>` at any call site
naming a concrete type, and lands within noise of calling the generated static directly (188 against
190). What it skips, per call, is a `TypeHelper<T>.ValueChecker.IsNull` indirection,
`TryGetSerializer<T>` resolution, two `CheckClear`s, two `GetPosition`s and `WriteAsRoot`'s feature
dispatch — all of it re-deciding at run time what a typed overload knows at compile time. Note
`FEAT_DYNAMIC_REF` is documented in the csproj but **never actually defined**, so `SetRootObject` is
compiled out and a typed path does not have to reproduce it.

**Second, and larger at small sizes: `StateOnly` is 28 ns and does not vary with payload.** That is
`State.Create` + `Close` + `Dispose` with *nothing written*. At wide-8 the whole cost decomposes as:

| | ns | |
| --- | ---: | --- |
| fixed writer setup | 28 | **30% of Google's entire 93 ns** |
| write work | 56 | (delimited 84 less the setup) |
| measure work | 45 | (129 less delimited 84) |

So our **write alone** (28 + 56 = 84) is 90% of what Google spends doing measure *and* write *and*
setup. At tiny payloads the gap is not framing, not the length cache, and — once the typed overload
lands — not dispatch either: it is that a protobuf-net writer costs 28 ns to open and shut.

**Where that leaves B38's headline:** with both changes, level at 512, 1.06× behind at 64, 1.39×
behind at 8. The array is what closes the large end; the remaining small-end gap is this entry, and
the two are independent — either can land without the other.

**BUILT, and measured on the shipped emission rather than on the prototype** — which matters,
because the two are not the same and the difference is the whole design decision:

| n | `Serialize<T>` | typed overload | saved | | `StateOnly` |
| ---: | ---: | ---: | ---: | ---: | ---: |
| 8 | 159 | 143 | **17** | 10.5% | 30 |
| 64 | 687 | 669 | **18** | 2.6% | 30 |
| 512 | 5,100 | 5,196 | −97 | −1.9% | 30 |

**It recovers 17 ns of the prototype's 28, and that shortfall is deliberate.** The prototype called
`RawWrite_` directly, skipping `SerializeRoot` *and* `WriteAsRoot`. The shipped one stops at
`SerializeRoot`, because `CheckClear` and `Abandon` are internal and generated code cannot reproduce
the root sequence's guarantees — so it recovers the `TypeHelper<T>.ValueChecker` indirection and
`TryGetSerializer<T>` resolution, and keeps paying `WriteAsRoot`'s feature dispatch. **~11 ns is the
price of not reimplementing root semantics in generated code, and it is worth paying.**

The 512 row is **noise, not a regression**: 5,196 against 5,100 with errors of ±98 and ±56, which
overlap. Expected, since the whole saving is a fixed per-call cost — it is 10.5% of a small payload
and arithmetically invisible on a large one.

**So the honest summary is a real but modest win**, worth having because it is free at run time and
zero-risk, but not the headline the 28 ns figure implied. **The larger half of the small-payload gap
is now `StateOnly`**: 30 ns to open and shut a writer with nothing written, which is 21% of the
entire typed call at n=8 and untouched by anything here.

**Still open** — two candidates, in order:

- **the ~30 ns writer-setup floor**, now the bigger prize at small payloads and untouched by both
  B38 and the overloads. Unmeasured beyond the total — whether it is the writer pool, the buffer
  lease or `Close`/`Dispose` is not yet known, and should be measured before anything is designed;
- **a typed `Deserialize`**, which cannot use overload resolution at all (there is no instance to
  bind on) and is therefore B40's problem rather than this one's.

### B40. Steering call sites, and making the core APIs VIRTUAL — **the non-generic API was BROKEN under AOT; fixed 2026-08-23. The steering/analyzer half is still a design call**

> **Read this first: the framing changed.** This was logged as a *dispatch cost* question. Built
> out, the non-generic entry points turned out to be **silently broken under native AOT** on a
> generated model, which makes the first half of this entry a correctness item rather than a perf
> one. The measured in-situ dispatch gap is small (below); the AOT break was not.

#### The break, and it was unmeasured rather than fine

`Serialize(Stream, object)` and `Deserialize(Stream, object, Type)` go `TypeModel` → `DynamicStub`
→ `MakeGenericType`, where the *generic* API resolves through `SerializerCache<TProvider, T>` and
never reflects. Under ILC that `MakeGenericType` has no instantiation to find, and
`DynamicStub.TryCreateConcrete` **catches** the failure and returns a `NilStub` — so it degrades to
*"Type is not expected, and no contract can be inferred"* from a model that plainly knows the type.

`AotSmoke` used only the generic API, so nothing measured this. Proven by native publish in **both**
directions: the new check fails on the binary built without the fix and passes with it.

**The fix is to name each contract concretely at a call site**, making the instantiation statically
reachable: `TypeModel.RegisterRootTypes()` (virtual) and `RegisterRootType<T>()` (static), with the
generator overriding the former with one call per contract.

**On `beforefieldinit`** — Marc's question, and the answer goes the other way: a static create
method on a static field cannot carry this, because a `beforefieldinit` type's initializer is only
guaranteed before a **static field access**, and nothing on the non-generic path makes one (the call
is an instance method on a model the consumer already holds). So the hook is the **`TypeModel`
constructor**, which gives the semantic wanted: *any model that exists has registered its roots*. A
virtual call from a constructor, deliberately — the override is documented and generated to touch no
instance state.

#### The cost, measured on both sides rather than estimated

win-x64, `AotSmoke`, clean publishes:

| | bytes | warnings | non-generic API |
| --- | ---: | ---: | --- |
| without registration | 3,673,088 | 19 | **broken** |
| with registration | 3,885,056 | 28 | works |
| | **+211,968 (+5.8%)** | +9 | |

All five new *unique* warnings are `IL2091` on `ConcreteStub<T>`'s members, which names the cause:
`ConcreteStub<T>` declares no annotation on `T` while its members call
`TypeModel.TryGetSerializer<T>`, which demands `ContractType`. So the 212 KB is **real generic code
for the non-generic path** — about 4 KB across the 53 contracts `AotSmoke` registers — rather than
accidental metadata. It is the code that used to be reflected into existence.

**The lever not taken:** registering only the *seeded* roots would be 3 calls rather than 53 here.
Not free correctness — `TrySerializeRoot` walks up base types so a hierarchy is covered by its base,
but a non-seeded contract serialized directly as a root would break, and that is a fair thing to do.
On-by-default is safer given the failure mode is silent; making it selectable is a design call.

#### The in-situ dispatch numbers, which are the modest half

`EntryPointDispatchBenchmarks` (new) measures the three routes on one payload, where the earlier
benchmarks measured the *mechanisms* in isolation:

| route | ns | vs typed |
| --- | ---: | ---: |
| typed overload (model-typed receiver) | 261 | 1.00 |
| generic `TypeModel.Serialize<T>` | 267 | 1.02 |
| non-generic `TypeModel.Serialize(object)` | 300 | 1.15 |

So the generic path is **already** essentially the `Helper<T>` shape (`SerializerCache<TProvider, T>`),
and there is ~6 ns in it — the `Helper<T>` idea has nothing left to win there. The non-generic path
costs ~39 ns, unchanged by this commit, since registration only changes what ILC generates.

**Still open:** the analyzer/steering half below, and whether registration should be selectable.

B39 shows a typed non-generic `Serialize` recovers ~28 ns a call. This entry is the follow-on
question Marc raised with it: *how do consumers actually end up on it*, and what the equivalent is
for reading. **Logged deliberately without starting**, so the write-path sweep is not interrupted.

**The shared constraint, which shapes every option below:** both a non-generic overload and a
`new`-hiding generic bind only when the call site's **static receiver type is the generated model**.
`TypeModel.Serialize<T>` is **not virtual** (checked — only `GetSerializer<T>`/`GetSerializerCore<T>`
are), so a model cannot override it; anyone holding a `TypeModel` reference keeps the slow path
whatever we emit. That is the same problem `PBN3010`'s fixer already solves by swapping the receiver
to `Model.Instance`, so the machinery exists.

**On `[Obsolete]` versus a diagnostic — the diagnostic, and this is already settled policy here.**
`[Obsolete]` is `CS0618`, which is *global*: a consumer suppressing it to keep one legitimate generic
call site loses the warning everywhere, including on genuinely obsolete API. A custom id is
suppressible on its own. That is the standing preference and it applies cleanly here.

But the decisive argument is Marc's, and it is about *precision* rather than harshness:

> the advantage of the diagnostic approach is that we can decide in the analyzer whether they're
> using generics **at the call site**

`[Obsolete]` cannot tell `Serialize<Order>(...)` from `Serialize<TValue>(...)` inside a generic
method — it fires on both, and the second has no typed overload to move to, so the warning would be
unactionable and would train people to suppress it. An analyzer reads the type argument: **concrete
→ report and offer the fixer; still-open type parameter → say nothing.** That distinction is the
whole feature, and only an analyzer can make it. It also gets a code fix, which `[Obsolete]` never
does.

**The read path is harder, and the reason is structural:** there is usually no instance to pass, so
overload resolution has nothing to bind on — `Deserialize<Order>(source)` and
`Deserialize(typeof(Order), source)` both name the type rather than supplying a value. Options as
raised, none evaluated:

- **named methods per root** — `DeserializeOrder(...)`, with the analyzer redirecting both spellings
  to it and a fixer applying it. Works, but puts a generated name per contract into the model's
  surface, and reads oddly next to `Serialize(...)` overloads that need no suffix;
- **make the generic path itself cheaper**, which would help every call site including the ones no
  analyzer can reach (`TypeModel`-typed receivers, open type parameters). B39 already itemises what
  the write side spends per call; the read side wants the same treatment before choosing;
- a **`new`-hiding generic** on the model, dispatching through a generated type switch. Same
  receiver-type constraint as the overloads, and still pays generic dispatch — probably dominated by
  the other two.

**Do not build the analyzer before the entry points exist**, and check `AnalyzerReleases.Unshipped.md`
plus the owner table in `AGENTS.md` for a free id when it does — `PBN3010`–`PBN3013` is
`AotMigrationAnalyzer`'s block and this belongs beside it.


#### Reframed 2026-08-22 (Marc): make the core APIs VIRTUAL, and benchmark the dispatch first

> I would say that B40 covers *both* read and write paths, when we consider folks binding to the
> TypeModel API. Our existing generated overloads *help* steer writes, but don't eliminate the
> generic (and possibly even non-generic) path entirely. I think we should give open thought to
> making the core APIs virtual - probably 2x read and 2x write and possibly 2x measure, where the 2x
> is generic+non-generic.

That subsumes the "steering" framing above rather than replacing it: an analyzer can only reach call
sites it can see, and a `TypeModel`-typed receiver is exactly the one it cannot. A virtual core API
needs no call-site cooperation at all — which is why it is worth costing before choosing.

**What is virtual is not one decision but up to six**: `Serialize<T>` / `Serialize(object)`,
`Deserialize<T>` / `Deserialize(Type)`, and possibly the two `Measure` shapes. Each has a *different
input shape*, and the input shape — not the strategy — turns out to be what decides the answer.

**`src/Benchmark/TypeDispatchBenchmarks.cs` measures the dispatch in isolation**: no serialization,
every case resolving a contract to an `int` index and nothing else. Four strategies (a
`Dictionary<Type,int>`, an if-chain, a C# type-pattern `switch`, and a per-`T`
`Helper<T>.Index` static), across the three shapes the real signatures have (generic `T`, an
`object` instance, a bare `Type`), at model sizes 8/64/512 - small, medium and huge - and — for the position-sensitive
strategies — with the target first, last, and rotating through every type. `VirtualOnly` is the
floor: an abstract method overridden once, so every other number reads as *that plus the dispatch*.

`TypeDispatch.generated.cs` is its companion: **512** empty contract types and three sizes of each
chain, generated because writing a 512-arm chain four ways by hand is exactly the sort of thing that
acquires a typo nobody notices.

##### Results: the GENERIC shape (net8, 2026-08-22)

Model size is a first-class axis, not a footnote (Marc: *"we need to consider small, medium and huge
model sizes, in terms of the number of types"*) — the strategies differ in how they **scale**, and a
ladder that stops at 64 cannot tell an O(1) lookup from a short linear scan. Small **8**, medium
**64**, huge **512**:

| strategy | small | medium | huge |
| --- | ---: | ---: | ---: |
| `Helper<T>.Index` | 0.001 ns | 0.001 ns | **0.001 ns** |
| `Dictionary<Type,int>` | — | — | **5.93 ns** |
| if-chain, target **last** | 0.72 ns | 5.94 ns | **47.5 ns** |
| if-chain, target **first** | — | — | 0.21 ns |

**`Helper<T>.Index` wins outright on the generic path, and is the only strategy that does not care
how big the model is.** It is a static field on a per-`T` generic type, so there is no lookup at
all: the JIT resolves the address per instantiation. Registration is one assignment per contract at
model construction, and **0 means "not mine"**, so a model that has never heard of a type answers
without branching on a lookup *result*.

Two honest caveats on that number:

- **0.001 ns means "optimised away", not "measured as fast"** — with a constant `T` in a tight loop
  the read hoists. The real figure is "a static field read", which is ~0-1 ns, not zero; the
  benchmark cannot separate the two and should not be quoted as if it could;
- it is **per-`T` global state**, so two models in one process share the slot. That is a design
  problem, not a performance one, and it is the thing to solve before adopting this: an index into
  *which* model's table? The obvious answers are a per-model generation counter, or making the slot
  hold the serializer rather than an index.

**The if-chain is ~O(n) and that is the finding the wide ladder bought.** 0.72 → 5.94 → 47.5 ns
worst-case. At 64 types it is already level with the dictionary; at 512 it is **8× worse**. Note
also that it is *not* free even in the best case (0.21 ns at the front of 512), because for a
reference type the generic code is shared (`__Canon`) — `typeof(T) == typeof(Foo)` is a real runtime
comparison, not a folded constant. A value-type contract would fold; contracts are overwhelmingly
classes.

**The dictionary is flat at ~5.9 ns** and does not care about size, which is the point of comparison
for everything else: any strategy that cannot beat ~6 ns is not worth the API churn.

##### Results: the NON-GENERIC shapes (net8, 2026-08-22)

`VirtualOnly` — an abstract method overridden once — is **~1.15 ns** and flat. That is the price of
virtualising at all, before any steering, and every number below should be read against it.

**`object` shape** (the non-generic `Serialize(Stream, object)`), ns:

| size | dictionary | if-chain (first / last / rotating) | type-pattern switch (first / last / rotating) |
| ---: | ---: | ---: | ---: |
| 8 | 7.6–8.1 | 1.17 / 2.14 / 2.18 | 0.98 / 2.12 / 1.82 |
| 64 | 7.6–7.9 | 1.17 / 12.5 / 6.99 | 1.15 / 12.5 / 7.08 |
| 512 | 7.5–8.4 | 1.16 / **95.9** / 51.1 | 1.34 / **95.5** / 51.3 |

**`Type` shape** (the non-generic `Deserialize(Stream, object, Type)`), ns:

| size | dictionary | if-chain (first / last / rotating) |
| ---: | ---: | ---: |
| 8 | 6.5–7.1 | 0.52 / 1.08 / 0.88 |
| 64 | 6.5 | 0.97 / 6.69 / 5.69 |
| 512 | 6.5–7.0 | 0.96 / **47.7** / 32.6 |

**Four things fall out, and the first kills one of the four candidate strategies.**

1. **A C# type-pattern `switch` is not a strategy — it is an if-chain with different syntax.** The
   two are within noise of each other at *every* size and position (95.45 vs 95.85 ns at 512/last).
   Roslyn compiles a type switch to sequential `isinst`; there is no jump table to be had, because
   type tests are not ordinal. So "a switch block, specifically for Serialize which has an object"
   is answered: it buys nothing over the chain, and it cannot express the `Type` shape at all.
2. **The `object` shape costs about twice the `Type` shape in a chain** — 95.9 vs 47.7 ns at
   512/last. `isinst` against an instance is more work than comparing two type handles. So the
   non-generic *write* path is intrinsically the more expensive of the two to steer, which is the
   opposite of where the analyzer work has been aimed.
3. **The dictionary is the only non-generic strategy that does not care about model size**, at
   ~6.5 ns (`Type`) and ~7.6–8.4 ns (`object`, which additionally pays `GetType()`). The crossover
   against a chain is around **64 types** for the realistic rotating case — below that a chain wins,
   above it the chain loses badly.
4. **Dispatch dominates virtualisation.** At ~6.5–8.4 ns the lookup is five to seven times the
   ~1.15 ns virtual call, so the question "should these be virtual" is not really a question about
   the `callvirt`; it is a question about what the override then has to do.

**The asymmetry that matters for the design:** there is no `Helper<T>` for the non-generic shapes —
`T` is what makes that trick possible. So a virtual non-generic entry point pays a real lookup
whatever we do, while a virtual *generic* one need not. If only some of the six are made virtual,
that is the line to draw them on.

##### Results: how the map is SPELLED is worth ~2×

Since a lookup is unavoidable for the non-generic shapes, the question stops being "map or chain"
and becomes "how good can the map be". `Dictionary<Type,int>` is the obvious spelling and is not the
best one: `Type`'s equality and hashing go through virtual members, while the thing actually being
compared is a **type handle** — a pointer. `MapRepresentationBenchmarks` (ns):

| shape / size | `Dictionary<Type,int>` | `Dictionary<IntPtr,int>` on `TypeHandle.Value` | binary search over handles |
| --- | ---: | ---: | ---: |
| `Type`, 8 | 6.56 | **3.00** | 3.36 |
| `Type`, 64 | 6.61 | **3.14** | 5.84 |
| `Type`, 512 | 6.83 | **3.08** | 8.50 |
| `object`, 8 | 7.80 | **3.51** | — |
| `object`, 64 | 7.82 | **4.14** | — |
| `object`, 512 | 8.16 | **3.83** | — |

**The handle-keyed map is ~2× the obvious one, at every size, on both shapes** — and stays flat,
which the binary search does not (O(log n): it beats `Dictionary<Type,int>` at 8, ties around 64,
and loses at 512). So the non-generic floor is **~3–4 ns**, not the ~6.5–8.2 ns the first pass
suggested.

**Caveats before anyone banks it**, none of them fatal but all of them real:

- an `IntPtr` key does **not keep the `Type` alive**. That is fine *here* only because a model
  already holds its contract types through their serializers — but it means the map cannot be the
  only reference, and a collectible `AssemblyLoadContext` could in principle unload a type and see
  its handle reused. A model that spans ALCs is not a shape protobuf-net supports today, so this is
  a "write it down" rather than a blocker;
- it is a *runtime-internal* identity. It is stable within a process, which is all a per-model table
  needs, but it must never be persisted or compared across processes;
- `object` still pays `GetType()` on top, which is why its column is consistently ~0.5–1 ns above
  the `Type` one.

##### Where that leaves the decision

| shape | best strategy | cost | scales with model size? |
| --- | --- | ---: | --- |
| generic `T` | `Helper<T>.Index` | ~0 (a static field read) | **no** |
| `Type` | handle-keyed map | ~3.1 ns | **no** |
| `object` | handle-keyed map | ~3.5–4.1 ns | **no** |

Plus the ~1.15 ns `callvirt` in every case. So a virtual non-generic entry point costs on the order
of **5 ns** of steering — against the ~28 ns B39 measured for the entry path it would be steering
*onto*. That is the shape of the argument for doing it; the design questions that remain are not
performance ones:

1. ~~**`Helper<T>` is per-`T` global state**~~ — **answered below**: nest it in the generated model
   and the slots are distinct by the type system, and have it hold the serializer interface rather
   than an index so there is no switch to generate either.
2. **Which of the six** become virtual. The generic pair can be near-free; the non-generic pair
   cannot. `Measure` follows whichever way its siblings go.
3. **Chains are only worth it for small models** — competitive to about 64 types, catastrophic at
   512 (95 ns worst case). A generator that emits one would need a size cutoff, which is a second
   thing to get wrong; the handle map is one shape at every size.

##### Marc's two proposals, measured (2026-08-22)

> Helper<T> is local, and rather than int, uses some interface that the services or typemodel
> implements for multiple T, allowing static construction to be `Helper<Foo>.Instance = Instance;`
> ... for non-generic, that is harder because of the overlap; maybe a delegate tuple?

**The generic proposal is right, and it is better in three separate ways rather than one.**

1. **Nesting `Helper<T>` inside the generated model removes the shared-slot objection outright** —
   not mitigates it. `MyModel.Helper<Foo>` and `OtherModel.Helper<Foo>` are *different types*, so
   the statics are distinct by the type system rather than by convention. That was the one real
   problem with the `int` version and it is gone.
2. **Holding the interface rather than an index removes the second half of the job.** An `int` still
   has to become a call, which means a `switch` arm per contract *in the generated source*. The
   interface form has no index, no switch, and no generated source that grows with the model - the
   static already holds the thing you wanted, so it is one field read and a call.
3. **`null` means "not mine"** and falls through to base, exactly as `0` did.

Measured (`HelperShapeBenchmarks`), with `IThing.Do` reading a field off its argument so it cannot
constant-fold:

| | ns |
| --- | ---: |
| direct call, no dispatch | 0.007 |
| `Helper<T>.Instance`, model of 8 | 0.017 |
| `Helper<T>.Instance`, model of 64 | 0.004 |
| `Helper<T>.Instance`, model of 512 | 0.004 |
| `Helper<T>.Index` then switch, model of 8 | 0.030 |

**Do not quote these as measurements** — every arm is below what the harness can resolve, and the
ordering across them is noise (512 "beating" 8 is the tell). The two claims they *do* support are
the ones that were in doubt:

- the generic path is **at most a fraction of a nanosecond**, against ~3-6 ns for any lookup;
- **512 interfaces on one services type costs nothing measurable.** That was the genuine risk - the
  runtime's interface dispatch cache - and it does not materialise.

**The non-generic side: the finish is not where the cost is, and the tuple copy was never a problem.**

| size | lookup only | delegate | tuple (copied) | handler object | tuple by **ref** |
| ---: | ---: | ---: | ---: | ---: | ---: |
| 8 | 3.58 | 4.33 | 4.11 | 4.14 | 4.32 |
| 64 | 3.60 | 4.41 | 4.18 | 4.20 | 5.08 |
| 512 | 3.91 | 4.77 | 4.46 | 4.73 | 4.83 |

- **finishing the job costs ~0.5-0.9 ns** on top of the lookup, and all four finishes sit within
  ~0.4 ns of each other. **The choice is not a performance decision.**
- **`CollectionsMarshal.GetValueRefOrNullRef` does not pay here**, which is worth recording so it is
  not retried: it is level with the copy at 8 and 512 and slightly worse at 64. The copy it avoids
  is three word-moves, and the `ref` costs a call plus an `Unsafe.IsNullRef` test to save them.
  (The `GetValueRefOrAddDefault` sibling is the "add if missing" form and is the wrong shape - a
  miss should fall through to base, not plant an empty entry.)
- **caveat on the copied tuple**: the benchmark uses one of the three delegates, so the JIT can drop
  the other two field-loads as dead. The number therefore says "a tuple is free *when you use one
  delegate*", which is the common case but not the general one. Using two or three, or letting the
  struct escape, would not be covered by this measurement.
- **the ref is safe here for a reason worth writing down** (Marc: *"we won't be mutating post
  construction, so that's fine"*): `GetValueRefOrNullRef` hands back a reference into the entry,
  invalidated by any mutation - and a model's table is built at construction and never written
  again.

So: choose the non-generic finish on **ergonomics and AOT-friendliness**, not speed. A delegate or
delegate-tuple can be prepared statically by the generator; a handler object costs one allocation
per contract but can carry state; the `int`-plus-`switch` form is the only one whose *generated
source* scales with the model, and it buys nothing for that.

##### Can the helper be passed IN to one shared implementation? (Marc) — yes, and the duplication was not buying anything

The shape asked about is that the generated override collapses to one expression, with the writer
setup living once in the base:

```csharp
public override long Serialize<T>(Stream dest, T value, object userState)
    => SerializeCore(dest, value, Helper<T>.Instance, userState);
```

Measured (`SharedImplementationBenchmarks`; every core is `[MethodImpl(NoInlining)]`, so all arms
pay exactly one real call and only what the callee *knows* about its argument differs):

| | ns | vs baked |
| --- | ---: | ---: |
| generic: baked into the caller | 0.18 | — |
| generic: passed in as `IThing<T>` | 1.34 | +1.16 |
| generic: passed in as `TThing : IThing<T>` | 1.10 | +0.92 |
| non-generic: baked into the caller | 0.27 | — |
| non-generic: passed in as `Handler` | 0.30 | **+0.03** |

**Non-generic: passing it in is free** (+0.03 ns, inside noise). The call is virtual either way, so
there is nothing for the baked form to win.

**Generic: passing it in costs ~1 ns — and the baked figure is not reachable anyway.** That is the
part that answers the question rather than the timing does. The baked arm is fast because the JIT
sees the concrete services type and devirtualises `Do`; **a generic override cannot be written that
way**, because inside `Serialize<T>` the `T` is open and the services type implements
`ISerializer<T>` only for its own contracts — which the compiler cannot prove for an open `T`. So
duplicating the body per model would *not* recover the 0.18 ns; an open `T` can only carry an
interface. There is no trade being made.

The constrained form (`TThing : IThing<T>`) is marginally better (1.10) and still not free, for the
same reason the if-chain was not free on the generic path: for **reference** type arguments the
generic is shared code (`__Canon`), so the constraint specialises nothing. It also needs the caller
to know *both* types, so it is available only to per-contract typed overloads, not to the override.

**Which makes the two mechanisms complementary rather than competing:**

- **typed per-contract overloads** — what the generator already emits, and what `PBN3010`'s fixer
  steers call sites onto — are the ones that *can* bake, and they get the 0.18 ns;
- **a shared virtual core taking the helper** catches everything the analyzer cannot reach (a
  `TypeModel`-typed receiver, an open type parameter at the call site) for about a nanosecond,
  **once per top-level operation — not per member**, against the ~28 ns entry path B39 measured.

So: share the implementation. The duplication buys nothing on the path that would need it.

### B41. ~~A HIERARCHY is off measure-first entirely~~ — **CLOSED 2026-08-22: measured AND written raw, 2.99× at depth 16**

**Status in one line: hierarchies are on measure-first, both halves, and the superlinearity in depth
is gone.** Landed in two commits on 2026-08-22 - `6676b011` (measure) and `7700b849` (write) - and
the second exists because the first was measured and found to be a **regression on its own**. The
history below is kept because the two-stage shape is the lesson, not an accident of sequencing.

#### What landed

`MeasureSub_` mirrors `WriteSubType` statement for statement, and `RawWriteSub_` mirrors
`MeasureSub_`. A length-prefixed marker writes tag, the length from the slot the measure reserved,
then the sub-type's layer walk; a delimited one writes start tag, body, end tag and reserves nothing.
The recursion is between the **statics**, never back through the interface, so the measure prologue
runs once per top-level write however deep the chain.

Four things needed care, and three of them were not in the design:

- **a hierarchy is ALL-OR-NOTHING in the measurable set.** Every layer's `Measure_` forwards to the
  root's `MeasureSub_` and each marker arm calls its sub-type's, so one unmeasurable layer leaves
  calls to bodies that were never emitted. The symptom is a pile of `CS0103` in the **consumer's**
  build, not a diagnostic here - which is exactly how it was found, five of them in the corpus.
- **only the ROOT may use `Leave`.** The boundary recorded by `IMeasuringSerializer<T>` describes a
  root-based run, because `Measure_T` forwards to the root. A derived layer's own `WriteSubType` is
  reachable only from the stateful engine and its run would be a different, shorter one, so it
  always measures afresh rather than seeking to a boundary describing something else.
- **a marker-only layer asks `IsSubType` before measuring at all.** A root instance that is not
  sub-typed writes no marker, so the prologue would walk for a length nobody reads; the measure
  takes the same branch on the same object, so the two stay paired. Left unconditional this cost
  **18% at depth 1** - enough to put the generated model *behind* the classic engine on that shape.
- **a hierarchy target has no `RawWrite_`.** `RawWriteEntry` names the root's `RawWriteSub_`, which
  keeps the member's measure and its write both root-based.

#### The numbers, like-for-like against the previous generator

`InheritanceDepthBenchmarks`, net8.0, same job both sides. Generated, length-prefixed markers:

| depth | before | after | |
| ---: | ---: | ---: | --- |
| 1 | 295 ns | 304 ns | parity - no marker is written at all |
| 4 | 1,115 ns | 620 ns | **1.80×** |
| 16 | 5,058 ns | 1,693 ns | **2.99×** (0.71 → **0.24** of the classic engine) |

Delimited markers improve too - 2,573 → 1,190 ns at depth 16, **2.16×** - because the layer's own
members go raw even where the markers never needed a length.

`InheritanceCascadeBenchmarks` (new) covers what the depth suite structurally cannot: a contract
that HOLDS a hierarchy, which is what the cascade reaches.

| shape, depth 16 | before | after | |
| --- | ---: | ---: | --- |
| carrier with 2 other members | 5,603 ns | 1,839 ns | **3.05×** |
| carrier with 26 other members | 6,180 ns | 2,488 ns | **2.48×**, and the 48 B/op is gone |

**The falsifiable half was the SHAPE, and it held.** The baseline note said the win would be real
only if the per-layer curve *flattened* rather than merely shifting, since length-prefixed markers
were superlinear in depth (173 ns/layer at 16 against 105 at 1). It is now **304 / 155 / 106 ns per
layer at depth 1 / 4 / 16 - decreasing.** Nested length discovery is gone, not smaller.

Measurable contracts in the corpus: **2499 → 2657, +158** at the time of that measurement; **2803**
once B6's message-valued maps landed on top (and 164 hierarchy layers now carry a `MeasureSub_`,
up from 153, because the map work unblocked hierarchies that a map member had been holding out). Note the census predicted +179 and was
over by 21, all of it the all-or-nothing rule evicting hierarchies it had counted - a constraint
nobody knew about when the census was run. Of the +158, **153 are hierarchy layers**, so the cascade
contributed exactly **5** - which is what the census independently predicted, and confirms its
finding that hierarchies are effectively leaves in this corpus.

#### Stage 1 alone was a REGRESSION, and that is the transferable lesson

The plan was explicitly staged: hierarchies join `measurable`, the write stays stateful, "that gets
the whole +179 with no change to what is written". It passed every gate - corpus 3134/0, conformance
1767, goldens - and was **slower**: 3-5% and +48 B/op on the 26-member carrier.

The cause is obvious in hindsight and was not predicted: the carrier measured the hierarchy
arithmetically, and the engine then re-crawled the same sub-tree to write it. **A measure that
nothing consumes is pure cost.** It also allocated the slot buffer that a measure-first root needs.

So "measurable but not raw-writable" is a sound *state* - a delegating surrogate is exactly that -
but it is not a sound *milestone* for something whose write could consume the measure. Had the gates
been the only evidence, this would have shipped as a win.

**It is also why `InheritanceCascadeBenchmarks` exists.** `InheritanceDepthBenchmarks` serializes
the hierarchy as a ROOT, so it was flat before and after stage 1 - correctly, and uninformatively.
A benchmark that cannot see the change you made is not evidence that the change was neutral.

#### The original design and sizing, kept

What 2026-08-22 produced is the
design (agreed, and it is just a nested sub-message), the size of the prize measured two independent
ways, a perf baseline to prove any future claim against, and one real bug found and fixed on the way.
The feature itself is not built.

Found on the `main` merge of 2026-08-21, by running the "count the methods" diagnostic over the
fixture that arrived with #1317. `OutOfBandSubType.output.cs` emits **zero** `Measure_` and **zero**
`RawWrite_` — against `Simple.output.cs`'s two of each — while still emitting `RawRead_`. So reads
are optimised and **writes are entirely classic** for that model.

That is not new and not a merge fault: `RawMeasurableShape` has always required
`RootTypeName is null && SubTypes.Count == 0`, so any contract in a hierarchy is excluded, and
exclusion cascades to a fixed point through every referrer — one hierarchy can take a whole model
off the raw write path. **What is new is the reachability.** `[ProtoSubType]` exists precisely to
add a hierarchy to types you do *not* own, from beside the model, so a consumer can now turn a
fully-measurable model into a fully-classic one by adding an attribute somewhere else entirely, with
no diagnostic and nothing at the contract to look at.

Two things make this worth an entry rather than a shrug:

- **the failure is silent and non-local.** The contract that loses measure-first is not the one
  carrying the attribute, and the cascade means the loss is not even confined to the hierarchy;
- **the write path is where v4's gains are.** B38 measured 1.3×–2.3× on length-prefixed writes and
  wide-512 overtaking Google.Protobuf; a model in this state gets none of it, while its reads still
  look fast, which is exactly the shape that reads as "v4 didn't help much" in a consumer's
  benchmark.

**ESTABLISHED 2026-08-21: it is "never taught", not "cannot be done"** — read off the emitted
hierarchy rather than reasoned from the predicate.

Two things the golden shows immediately. **A layer's own members are already written raw**
(`state.WriteRawTag((1 << 3) | 2); state.WriteRawString(tmp1);`), so the member half needs nothing
new. And **the only stateful part is the sub-type dispatch** — `state.WriteSubType(100, sub100,
this)` — which is structurally just a nested length-prefixed frame, the same thing a sub-message
member already measures today:

```
Measure_Shape(value, depth, slots):
    len = 0
    if (TypeModel.IsSubType(value)) {
        if (value is Circle c)      { slot; sub = Measure_Circle(c, ..); len += 2 + varint(sub) + sub; }
        else if (value is Square s) { sub = Measure_Square(s, ..);       len += 2 + sub + 2; }  // StartGroup
    }
    ... this layer's own members, arithmetic exactly as today ...
```

The tag widths fold, as everywhere else — field 100 is a constant. A `StartGroup`-framed sub-type
(`[ProtoInclude(.., DataFormat = Group)]`) carries no length, so it takes **no slot**, which is the
same carve-out B38 already needed for grouped members.

**The positional invariant holds without new machinery**: both passes dispatch on `value`'s runtime
type via the identical `is` chain, and that cannot differ between them — mutation between the passes
is already unsupported for exactly this reason — so the branch taken, and therefore the slot order,
agrees by construction.

**STARTED AND BACKED OUT, 2026-08-21 — and the reason is the part worth keeping.** The two
predicate changes are easy and were made in minutes: drop the hierarchy clause from
`RawMeasurableShape`, and add a `HasRawWrite(contract)` guard to `RawNativeMessageTarget` /
`RawRepeatedMessageTarget` so nothing emits a direct call to a body a hierarchy does not have
(measurable and "has a `RawWrite_`" stop being the same question). Both compiled first time.

What stopped it is the **interaction with B38's positional slots**, which reading the predicate does
not reveal and reading the emitted hierarchy does:

- `EmitSubTypeContract` writes a layer's own members with `raw: rawWrite`, so **a layer's members are
  already written raw** — including `len = state.RawSlots.Next()` for a measurable sub-message
  member. That write is reached from `WriteSubType`, i.e. from the *stateful* path;
- so a hierarchy's slots would be produced and consumed across the classic-interop boundary, which
  is exactly the case B38's boundary map exists for — but the boundary there is per *contract*, and
  a hierarchy's measure spans several layers with the marker frames interleaved between them;
- and a sub-type marker **can be** length-prefixed — not always is (Marc): `[ProtoInclude(..,
  DataFormat = Group)]` and `[ProtoSubType(.., isGroup: true)]` both make it **delimited**, which
  carries no length and so takes no slot, exactly as a grouped member does under B38. So a
  hierarchy's slot pattern depends on each link's framing, and the two cases have to coexist within
  one chain. Where a marker *is* length-prefixed it either takes a slot — and the stateful
  `WriteSubType` must be taught to consume it, which it currently cannot — or it does not, and the
  measure must pass `RawLengthBuffer.Discard` down, suppressing the layer's members' slots too,
  which changes what those members' *writes* expect.

That is a genuine design question about where the measure/write boundary sits in a hierarchy, not a
plumbing detail, and getting it wrong produces **wrong bytes rather than a build error**. Backed out
with the tree green rather than half-landed.

**The shape to design first, before touching the emitter again:** a leaf's `ISerializer.Write`
delegates to the **root's** `WriteSubType` (`=> ((rootSub)this).WriteSubType(ref state, value)`), so
`Measure_Circle` must equal `Measure_Shape` — two functions per layer, not one:
`MeasureSubType_{layer}` for the layer's own contribution (its marker chain plus its own members),
and `Measure_{layer}` delegating to `MeasureSubType_{root}`. Decide the slot question against that
shape rather than against a single contract.

**What that leaves as the real work**, none of it novel: emit a `Measure_` per layer mirroring
`WriteSubType`'s chain; relax `RawMeasurableShape`'s `RootTypeName is null && SubTypes.Count == 0`;
and keep the all-or-nothing rule the hierarchy already has for dropping (one unmeasurable layer must
take the whole hierarchy, since every type routes through the root). The `is` chain in the measure
must be emitted from the *same* plan data as the write's, or the two can diverge — which is the
B38 lesson restated, and the reason to generate both from one place rather than two.

Related: `notes/gaps.md` B13 already measured `ThrowUnexpectedSubtype` in both shapes and decided to
leave the hierarchy *check* alone; that is about the per-write type test, not about measurability,
and does not answer this.


#### The design is settled (Marc, 2026-08-22), and a first attempt is recorded below

> what is confusing me, however, is that inheritance is actually modelled **exactly** on nested
> sub-messages that individually can be either grouped or length-prefixed, and optional. We seem to
> have solved for *that* problem, so my question is: what is different about inheritance?

**Nothing structural, and the exclusion was never principled.** Checked rather than argued:
`ProtoWriter.State.WriteSubType(fieldNumber, value, serializer)` is literally
`WriteFieldHeader(fieldNumber, WireType.String)` followed by the engine's sub-item machinery — so a
marker is a nested sub-message, optionally grouped (`[ProtoInclude(DataFormat = Group)]` writes its
own start/end tags) and optionally present (the runtime type decides). Every one of those shapes is
already handled for members.

**The earlier objection recorded here was wrong and is withdrawn.** It said a marker is
"length-prefixed but *optionally* delimited, so one slot per marker is not a fixed shape". That
assumed the marker would be raw-written and need a slot. It is not: the engine frames it, so the
slot count is zero either way, and group-versus-length is two arithmetic branches exactly as
`GroupFramed` already picks between for a member.

**Three things really are different, all small:**

1. the marker's "members" are chosen by **runtime type**, not declaration — so the measure needs the
   same `is` chain the write has, *in the same order*, and order is load-bearing where one sub-type
   derives from another (`Puppy : Dog` in `Inherit.input.cs`). Emit once, use twice, or they drift;
2. the recursion is **per LAYER**, not per type: a marker's body is the derived layer's
   `WriteSubType` — its own markers plus its own declared members — which is not "measure a Dog". So
   it needs a `MeasureSub_` per type mirroring `WriteSubType`, *alongside* `Measure_`;
3. what a **member** of declared type `Dog` measures is the whole chain from the **root**, because
   `ISerializer<T>.Write` routes to the root's `WriteSubType` whatever `T` is.

##### Sizing (corpus census, 2026-08-22)

Instrumented the generator to run the measurable fixed point twice, once with the hierarchy clause
relaxed:

```
total contracts   2730          measurable now  2417 (88.5%)
                                if hierarchies  2596 (95.1%)
hierarchy types    174
```

**+179 contracts, closing a little over half the remaining gap (313 → 134).** Note a prediction of
mine that the census contradicted: I expected the cascade to make this "considerably bigger than the
count of hierarchy types themselves", and it does not — 179 against 174, so the cascade contributes
about **five**. In this corpus hierarchies are effectively leaves. Half of it is `.proto`-generated
and protobuf has no inheritance, so every hierarchy here comes from the hand-written half; a
consumer codebase built around inheritance could cascade harder, but this corpus is no evidence for
that.

##### First attempt, 2026-08-22 — BACKED OUT, and what it established

The plan was stage 1 only: hierarchies join `measurable`, the **write is untouched** (still
`ISubTypeSerializer` and the stateful engine), so the contract is measurable-but-not-raw-writable
exactly as a delegating surrogate is. That gets the whole +179 with no change to what is written.

It got as far as **green fixtures** — conformance 1767/1767 including `Inherit`, `GenericHierarchy`,
`Interface` and `OutOfBandSubType`, and goldens 652/652 — so the emitted layer measure is *correct*
on every hand-written shape. It then **killed the corpus differential**:

```
Fatal error. Internal CLR error. (0x80131506)
   at System.Delegate.DelegateConstruct(...)
   ... at ProtoBuf.AotDifferential.Filler.Construct(...)
   ... at ProtoBuf.AotDifferential.Program.Compare(...)
```

An `ExecutionEngineException` inside the harness's reflection-based `Filler`, before any comparison
output — not a wrong-bytes failure. Bisected as far as was productive:

- **not** the `IMeasuringSerializer<T>` hook or the interface-list change — removing both for
  hierarchies still crashes;
- **not** tiered compilation (`DOTNET_TieredCompilation=0` unchanged);
- **not** the schema corpus (`PBN_NO_SCHEMAS=1` unchanged);
- deterministic, and reverting restores 3134 compared / 0 differ.

**DIAGNOSED AND FIXED 2026-08-22 (`da8274e2`) — it was the HARNESS, not the generated code.**
Reproduced standalone rather than reasoned about, which is why this is a fact: `Filler.Construct`
reaches a **delegate** type, which has no parameterless constructor, so it falls to the candidate
loop and finds the runtime's `(object, IntPtr)`. `Build` then supplies a function pointer from
`Scalar` — `(IntPtr)(n + 1)`, so **never zero** — and `Delegate.DelegateConstruct` validates it,
fails, and FailFasts. A 20-line repro produces byte-identical output to the trace above, down to the
error code and the frame order.

Two details are the whole reason it stayed hidden. The `try { … } catch { /* try the next */ }`
around the invoke **cannot see it** — an engine failure is not an exception — so the process dies
with no comparison output. And a **zero** pointer *would* have been caught (verified: it throws
`TargetInvocationException`); it is the counter never yielding zero that makes it fatal.

The fix refuses delegates up front. Nothing there could ever build one, so it only refuses something
already impossible — just survivably, reported as "no route" like any other. **The corpus is
unchanged by it** — 3134 compared, 0 differ, the same 4 unbuildable — which is the point: this
removes a landmine rather than papering over a failure.

**What is still not established is why stage 1 REACHED a delegate**, and that is now a much smaller
question than it was: on current `v4` the guard refuses nothing, so no delegate is reached today. The
retry therefore starts by re-applying stage 1 and re-running — and if something still goes wrong,
it now produces a diagnosable error instead of killing the process, which was the real obstacle.

**Worth generalising:** a gate that can FailFast is worse than a gate that fails, because it reports
nothing at all — and the bisection recorded above ("not the hook, not the interface list, not
tiering, not the schemas") was expensive precisely because every probe returned the same
zero-information crash.

##### The perf baseline, 2026-08-22 — and it is the strongest argument for doing this

There was **no inheritance perf coverage at all** before this: `grep -rln "ProtoInclude"
src/Benchmark/*.cs` had zero hits. `DelimitedEncodingBenchmarks` compares length-prefixed against
delimited, but only through ordinary sub-message *members*, never through sub-type markers — and
those are the two things that multiply, because a hierarchy writes one marker **per layer**.

`InheritanceDepthBenchmarks` fills that in. Two 16-deep `[ProtoInclude]` chains differing in exactly
one thing (`DataFormat.Group` on the include), serialized through the ROOT so the runtime type
decides how many markers are written; depth 1 is the no-inheritance control. **No Google.Protobuf
column, and there cannot be one** (Marc) — it has no concept of inheritance, so every comparison
here is internal. `GlobalSetup` asserts classic and generated produce identical bytes before any
timing, so a silently-dropped hierarchy cannot masquerade as a fast one.

| depth | classic prefixed | classic delimited | generated prefixed | generated delimited |
| ---: | ---: | ---: | ---: | ---: |
| 1 | 104.9 ns | 113.3 (1.08) | 78.7 (0.75) | 79.6 (0.76) |
| 4 | 459.2 ns | 290.1 (0.63) | 302.1 (0.66) | **167.8 (0.37)** |
| 16 | 2,773.2 ns | 1,273.9 (0.46) | 1,702.5 (0.61) | **736.0 (0.27)** |

**The finding is the SHAPE, not the ratio: length-prefixed markers are superlinear in depth and
delimited ones are linear.** Per layer:

| | depth 1 | depth 4 | depth 16 |
| --- | ---: | ---: | ---: |
| classic prefixed | 105 | 115 | **173** |
| classic delimited | 113 | 73 | **80** |
| generated prefixed | 79 | 76 | **106** |
| generated delimited | 80 | 42 | **46** |

That is the quadratic the design predicts: every length-prefixed marker needs its whole sub-tree
counted, and there are *depth* of them, so the crawls nest. A delimited marker needs no length, so
its per-layer cost stays flat — B35's finding reappearing, amplified by depth exactly as expected.
Delimited is the bigger of the two levers (2.2× on the classic engine alone, against 1.6× for the
engine alone), and together they are **3.8× at depth 16**.

**This sizes B41 independently of the contract count, and as a falsifiable prediction rather than a
hope.** Generated-prefixed at depth 16 is 1,702 ns where generated-delimited is 736 ns, and the
entire gap is length discovery. Measure-first replaces those nested crawls with arithmetic, so it
should (a) close most of that gap — up to ~2.3× on prefixed hierarchies — and (b) **flatten the
per-layer curve**, which is the part that would prove the quadratic is gone rather than merely
smaller. If it lands and the curve is still bent, the diagnosis was wrong.

**One anomaly recorded rather than smoothed over:** at depth 1 there are no markers at all, so the
two families do identical work — yet classic shows 104.9 against 113.3, an 8% gap. Generated shows
78.7 against 79.6, which is noise. The classic 8% is unexplained and no explanation is claimed.

##### The one thing worth keeping, and it is a real fix

`EmitWriteMembers` decided "have my slots already been reserved?" as
`measurable.ContainsKey(contract.TypeName)`. That is **not sufficient**: a contract can have a
`Measure_` while its write is not the measure-first raw shape at all — a delegating surrogate today,
a hierarchy layer if this lands — and those are entered with no measure prologue, so nothing has
filled the slots. The write then consumed slots nobody reserved and emitted **a length of zero**;
`GenericHierarchy` caught it within minutes. The guard is now
`measurable.ContainsKey(...) && !DelegatesMeasure(contract)`, which is inert today (a delegating
surrogate emits no members of its own) and correct in advance.

### B42. **THE MEASURE-FIRST EXCLUSION LIST** — every way a contract loses the raw write path, in one place

Marc, 2026-08-21: *"how many other big gaps do we have? inheritance? callbacks? do we have a list?"*
Not really, until now: the authoritative list is the two predicates themselves, and `gaps.md` covered
only some of them. This entry is the index; it is **derived from the source, not remembered**, and
should be re-derived rather than trusted if the predicates move.

**Why it matters more than the count suggests:** exclusion is computed to a **fixed point**, so one
blocked member removes its *whole contract*, and that removes every contract that references it. A
single awkward member can take an entire model off measure-first, and the only symptom is that
writes are slow — reads still look fine, because read eligibility is separate and much wider.
The diagnostic is to count methods in the generated output: **zero `Measure_`/`RawWrite_` means the
model is entirely on the classic write path.**

#### Contract-level (`RawMeasurableShape`) — six exclusions

Note the count is historical: `RawMeasurableShape` is now down to the surrogate pair, inheritance
having gone on 2026-08-22. Re-derive from the predicate rather than trusting the number.

| what | gap? | tracked |
| --- | --- | --- |
| ~~**inheritance** (`RootTypeName`, `SubTypes`)~~ | **DONE 2026-08-22 — measured AND written raw, 2.99×** | **B41** |
| ~~surrogate (`SurrogateTypeName`)~~ | **DONE 2026-08-21 — also "never taught"** | below |
| surrogate with a NON-MEASURING serializer | **fallback, not a gap — DECIDED 2026-08-22** | below |
| ~~external serializer~~ (`[ProtoContract(Serializer=)]`, `[ProtoSerializer]`) | **DONE 2026-08-22 when it MEASURES** | **B31** |
| ~~`[ProtoContract(IsGroup = true)]`~~ | **DONE 2026-08-21 — it was "never taught"** | below |
| ~~`[ProtoBeforeSerialization]`~~ | **DONE 2026-08-21 — I was wrong that it was load-bearing** | below |

**The callback one — I said "not a gap, must not be fixed", and that was wrong** (Marc, same day:
*"does it have the State? could the State gain the context?"*). The correct statement is narrower:

- firing **only** in `RawWrite_` would indeed be wrong, since the object could change between the
  passes and the measured length would not match the bytes;
- firing in **neither** is what happens today — the contract is refused outright;
- firing in **both** is correct, and is **exactly what the classic buffer-writer path already
  does**: `IsMeasuring` true, then false. AGENTS.md records that the doubling there is *required*,
  not incidental, and Marc's 2026-08-14 decision was that twice becomes the consistent normal.

So the refusal is a consequence of the **signature**, not of the semantics. `Measure_(value, depth,
slots)` simply was never given a context — and one is in scope at both entry points already:
`state.Context` (public) from `ISerializer<T>.Write`, and the `ISerializationContext` argument
directly from `IMeasuringSerializer<T>.Measure`. `ProtoWriter.IsMeasuring(context)` is public too,
which is how a consumer's callback already tells the passes apart.

**The cheap shape**: thread the context only into the `Measure_` of contracts that *have* a
before-serialize callback, so the common case keeps its current signature and pays nothing.

**The threading cascades, and that is the point rather than the cost** (Marc): with
`Foo → Bar → Blap` and the callback on `Blap`, both `Bar` and `Foo` need the parameter purely to
pass it along. So the "needs a context" set is a fixed point over referrers — the same shape as
`measurable` and as B38's `slotConsumers`, and computed with the same machinery.

**What makes that cheap rather than expensive is that the cascade already exists today, in a worse
form.** `Blap`'s callback does not merely refuse `Blap`: exclusion propagates up through referrers,
so `Bar` and `Foo` lose measure-first *entirely* and fall to write-to-count. Threading replaces a
cascade of **exclusion** with a cascade of **parameter passing** — strictly better for exactly the
contracts that are penalised now, and untouched for everything else. A model with no callbacks has
an empty set and sees no change at all. Then
measure fires with `IsMeasuring == true` and the write fires with `false`, which is the behaviour a
consumer already gets from the buffer-writer backend.

**What actually needs settling before building it** — counts, not correctness:
`CallbackMeasurePassTests` pins exact firing counts per route, and generated models would move from
"refused" to "twice". That is the alignment Marc asked for in B17/B14 rather than a regression, but
it is a deliberate behaviour change and the test is the place it has to be argued. The awkward case
is the classic-interop boundary, where `ProtoWriter.Measure` **caches** by identity and may call
`IMeasuringSerializer.Measure` a variable number of times — so "at most twice" needs re-checking
there specifically, not assumed from the pure-raw path.

##### Callbacks — built, 2026-08-21

The plan above survived contact, with **three things it had not anticipated**, each found by a gate
rather than by reading:

- **the context has to be a MEASURING one, and `state.Context` is not.**
  `ProtoWriter.IsMeasuring` was `context is ProtoWriter writer && writer.IsMeasuringPass` — i.e. it
  answers for the classic backend by that backend *being* a counting writer (`NullProtoWriter`).
  The raw measure has no writer at all; it is arithmetic. So handing `state.Context` straight
  through fires the callback twice with **`false` both times**, which is strictly worse than the
  old refusal: the consumer's side-effects double and nothing tells them. `RawLengthBuffer` now
  hands out a wrapper carrying the real context's model and user-state and differing only in that
  one answer, recognised through an internal `IMeasuringPassContext` marker — so the two backends
  give the same answer from different places, which is what that method's own doc always said
  should happen. It is cached against the context it wraps, so a serialize costs one allocation and
  a reused writer costs none; and a model with **no** serialize callback anywhere never emits the
  call at all (`measuresCallbacks`, a model-level flag threaded beside `slotConsumers`).
- **the generator did not accept the one callback signature that can ask.** It took a callback
  taking nothing or a `StreamingContext`; `ISerializationContext` is the only flavour carrying the
  context *object* rather than a copy of its data, and so the only one `IsMeasuring` works on. It
  is now the third accepted shape (`ProtoCallbackArgument`). Without it the feature was
  unusable by construction — and the symptom was the smoke test *dropping the contract*, not
  disagreeing about hooks, which is a much better failure than it sounds.
- **after-serialize fires in the measure pass too.** `TypeSerializer.Write` fires both
  unconditionally, so the classic null-writer pass has always run the pair; a generated measure
  firing only the first would hand the same consumer a *different sequence* on a path the backend
  chose for them. So it is `bs,as,bs,as`, matching classic, rather than `bs,bs,as`.

The classic-interop worry turned out to be unfounded in the direction it was raised: that boundary
caches by identity through `RawLengthBuffer.Enter`/`Leave`, so a repeat crossing reuses the measured
slots rather than re-measuring, and the count stays at two.

Pinned by `MeasurableContractTests.TheMeasurePassIdentifiesItselfToCallbacks` (`bs*;as;bs;as;`, the
`*` being `IsMeasuring`) and by `AotSmoke`, which is the only place a consumer callback runs under
ILC. Verified: conformance 1640/1640, corpus 3131 compared 0 differ, goldens 639/639, smoke passed,
`protobuf-net.Test` 1578/1578 — including `CallbackMeasurePassTests`, whose per-route counts are
unchanged, it being an exercise of the classic backend.

**Note the twin had to be seeded too.** `ClassicEmitTwins.cs` declares a `ClassicEmit` model per
fixture, and a seed added to the fixture model but not to its twin fails as *"Type is not expected"*
from six different test classes at once — which reads like a generator fault and is bookkeeping.

##### The `IMeasuringSerializer` audit, 2026-08-22 (Marc: *"a quick audit that our existing custom serializers aren't unnecessarily omitting it"*)

The suspicion was right and broader than `Duration`. The recent BCL measure work (B26) added the
**arithmetic** for five families so the *generator* could call it, and never exposed any of it
through `IMeasuringSerializer<T>` — so nothing else could ask. Swept and closed:

| serializer | arithmetic | interface, before | now |
| --- | --- | --- | --- |
| primitives, `DateOnly`/`TimeOnly` | yes | **yes** | unchanged |
| `Duration`, `Timestamp` (+nullable) | `MeasureSecondsNanos` | no | **added** |
| `Guid` (+nullable) | `MeasureGuidBody` | no | **added** |
| `decimal` (+nullable) | `MeasureDecimalBody` | no | **added** |
| `ScaledTicks`, `TimeSpan`, `DateTime` (+nullable) | `MeasureScaledTicks` | no | **added** |
| `Empty` (+nullable) | trivially `0` | no | **added** |
| `EnumSerializer<TEnum, TRaw>` | yes | **yes, already** — see below | unchanged |

**Adding the interface changes no bytes on any path**, which is what makes this safe rather than a
judgement call, and both halves of that were checked rather than assumed:

- the **classic** engine consults a measure only when the serializer *also* declares
  `OptionTrySkipWritingWhenMeasuring` (`ProtoWriter.Measure`, and the stream writer's equivalent).
  **No library serializer sets that flag** — only generated models do. So the classic path cannot
  reach any of these, and the control stays a control;
- `RepeatedSerializer`'s **packed** branch tests `serializer is IMeasuringSerializer<TItem>` with
  *no* flag gate — but it is guarded by `TypeHelper<T>.CanBePacked`, which is **false** for every
  type above (it admits enums and the numeric/bool/char type codes only).

**`EnumSerializer` was never an omission, and the first draft of this audit said it was — wrongly,
from a source that had already been corrected.** The concrete `EnumSerializer<TEnum, TRaw>`
implements `IMeasuringSerializer<TEnum>` and `<TEnum?>` (line 110); only the *public abstract*
`EnumSerializer<TEnum>` does not, which is what a casual grep sees. Enums therefore already measure
and **already pack** — `PackedBlockCopyTests.PackedEnumsAreActuallyPacked` pins the bytes.

That claim came from `AGENTS.md`'s "a repeated enum is never actually packed", which **B1 above had
already retracted on 2026-08-15** and `AGENTS.md` had not caught up with. Repeating a retracted
claim from the other document is exactly the failure mode this file exists to prevent, so: the
retraction is now in `AGENTS.md` too, and the real remaining enum item is B1's much smaller one — a
packed enum does not reach the fast varint arms (they match `typeof(T) == typeof(uint)`), so it pays
an enumerator step and a virtual write per element, 2.54 ns against 1.74.

The general caution the wrong reasoning produced is still worth keeping, because it applies to
anything else added here: **`RepeatedSerializer`'s packed branch tests for `IMeasuringSerializer`
with no feature-flag gate**, so giving a measure to a type with `CanBePacked == true` changes bytes.
It just does not apply to enums, which already had one.

One detail worth keeping, because it is the reason the interface takes a context at all:
**`DateTime`'s measure must ask the model** whether to include the `Kind`
(`TypeModelOptions.IncludeDateTimeKind`), because `ISerializer<DateTime>.Write` does. So it does
**not** reuse `BclHelpers.MeasureDateTime`, which hard-codes the kind-less form — correct for a
generated writer, which never takes that option, and wrong here.

**`IsGroup` at contract level — established and fixed, 2026-08-21.** The suspicion was right: a
grouped contract carries no length prefix of its own, so measuring it is *easier*, not harder, and
the exclusion was "never taught" rather than necessary — the same shape as B35, where blocking
grouped *members* turned out to be backwards.

What made it load-bearing until now is that **two sites decided framing from the MEMBER's
`DataFormat` alone** and did not know the *target contract* was grouped: the raw write's
start/end-tag branch, and the measure's `MeasureAddGroup` branch. Removing the exclusion without
teaching them would have emitted a length prefix over a group-framed body — wrong bytes, not a
build error.

Both now ask `GroupFramed(member, target)`, which honours **both routes to group framing**:
`[ProtoMember(DataFormat = Group)]` on the member, and `[ProtoContract(IsGroup = true)]` on the
target, whose features carry `WireTypeStartGroup` and which `InheritFrom` supplies wherever the
member states no wire type of its own.

Verified: `ContractOptions`'s `Grouped` contract now emits a `Measure_` where it previously emitted
none; conformance 1747/1747, corpus 3123 compared 0 differ, goldens 639/639.

**Surrogates — done, 2026-08-21, and the third "never taught" in a row.** A surrogated contract's
body already *was* raw: the emitted write converts (`var surrogate = (CodeSurrogate)value;`) and
then writes the surrogate's members with `WriteRawTag`/`WriteRawVarint64`. Only the measure was
missing, and only because `EmitMeasureMembers` hard-coded `value` as the instance while
`EmitWriteMembers` had always taken one. Both now emit the same conversion, so they walk identical
members.

**A surrogate carrying its own SERIALIZER stays excluded, and that one is real**: there are no
members to inline — the body is delegated to that serializer — so there is nothing to measure
arithmetically.

**The trap it sprang, twice, is the same one B39 hit**: on a surrogated contract `IsValueType`
describes the **surrogate**, so a member typed as a surrogated *struct* (`Money`, `Ticks`) got
`!= null` emitted against it (CS0019), and its repeated form got `is null` (CS0037). Every null
guard that asks "can this MEMBER be null?" must use `DeclaredIsValueType`; seven sites, and the two
in the repeated-element checks were missed on the first pass because I edited by line number after
the file had shifted. Textual replacement caught them.

Effect: `Surrogate` went from 6 `Measure_` occurrences to 16, `ModelSurrogate` 6 to 18.

#### Member-level (`RawMemberMeasureBlocked`) — what blocks a member, and so its whole contract

| what | gap? | tracked |
| --- | --- | --- |
| **maps** — a MESSAGE value (blocked on B43), a message key, a repeated value, or a non-default format | **yes** | **B6** |
| ~~maps — ENUM sides~~ | **DONE 2026-08-22** | **B6** |
| ~~maps — plain scalar/string sides at the default format~~ | **DONE 2026-08-21** | **B6** |
| ~~null-wrapping — lone, both collection scopes, message elements~~ | **DONE 2026-08-22** | below |
| ~~null-wrapping — maps~~ | **DONE 2026-08-22** (scalar/string values) | below |
| ~~non-default `DataFormat` on a unary scalar~~ | **DONE 2026-08-22** | **B26** |
| non-default `DataFormat` on a REPEATED member, unpacked | yes | **B26**, and **B30** for the ambient-default angle |
| a repeated member that is neither raw-writable, packed, BCL-measurable, nor a measurable message | yes | partly B26 |
| ~~a **nullable struct** message member~~ | **DONE 2026-08-21** — and the park reason was wrong | below |
| ~~a **value-type bytes** member~~ | **DONE 2026-08-21** | below |
| a message member whose target is not itself measurable | **this is the cascade, not a gap of its own** | — |

**Nullable-struct message members — done, and the recorded reason for parking them was not the real
one.** The note said the measure and write each take their own `GetValueOrDefault()` copy and that
the shape was "parked until a fixture proves it rather than reasoned safe" — but `Structs.input.cs`
already carried `Point? MaybeLocation` *with* a present-but-all-default sample, so the fixture
predated the park.

The actual blocker was structural and had nothing to do with copies: **such a member's write stays
stateful** (`state.WriteMessage<Point>(..., this)`), and `RawWrite_` is a **static**, so `this` was
not available — `CS0026`. That is the same wall behind several other exclusions, so it was worth
removing properly rather than working around: the services type now holds a
`private static readonly ... Self = new()` and the write emitter threads a `self` (defaulting to
`this`, so nothing else changes). `SerializerCache<TProvider>.InstanceField` would have been the
natural singleton and is `internal`, unreachable from generated code; a second instance is harmless,
the type being stateless bar a `[Conditional("DEBUG")]` constructor assert.

**And it sprang the trap AGENTS.md documents by name.** The measure emitter reaches scalar kinds from
three branches, and the *nullable* branch runs before the main switch — so the `case
ProtoMemberKind.Message when member.IsNullable` arm I first added was unreachable, and the nullable
branch's `RawScalarMeasure(...)!` turned null into an empty string and emitted `len += 1 + ;`. Third
time that has bitten; the fix belongs beside the BCL arm that was added for exactly the same reason.

Effect: `Structs` 3 → 7 `Measure_` occurrences, `Getter` 6 → 10, `TupleMembers` 12 → 16.

**Value-type bytes — done, 2026-08-21.** `Memory<byte>`, `ReadOnlyMemory<byte>` and
`ArraySegment<byte>` are written **unguarded** (they cannot be null), so the measure must not guard
either or the two disagree on a default instance. The only wrinkle is that `ArraySegment` counts with
`.Count` and the other two with `.Length` — sidestepped entirely, since all three convert implicitly
to `ReadOnlyMemory<byte>`, so one cast serves all of them and no type spelling has to be matched.
(`DeclaredTypeName` is no help: it is populated only for tuple read locals.) `Bytes.output.cs` went
from **zero** `Measure_` occurrences to two — that contract had no arithmetic measure at all.

**Null-wrapping — the LONE form is measurable, 2026-08-22; collections and maps are not.** The
write stays on `WriteAny` and always will — the extra message layer is not expressible as features
on an ordinary write — but the *size* is arithmetic, which is the same measure-vs-write independence
that B6 turned on for maps.

**The wire shape was PROBED, and three of the answers contradict what the ordinary write guards
would predict.** A lone wrapper's inner field follows `IValueChecker<T>.HasNonTrivialValue`, which is
*not* the member's own write guard:

| | bytes | inner field |
| --- | --- | --- |
| `int? 0` | `0A-00` | **omitted** |
| `int? 1` | `0A-02-08-01` | present |
| `string ""` | `0A-02-0A-00` | **present** — protobuf-net writes `""` for compat |
| `byte[] []` | same shape | **present**, same reason |
| `enum? Zero` | `0A-02-08-00` | **present** — `EnumSerializer` supplies no checker, so the default "non-null is non-trivial" applies |
| `int? 0`, `AsGroup` | `0B-0C` | omitted, and no length prefix — a start/end tag pair |

So reusing the member's `!= default` guard would have been right for the numeric kinds and wrong for
enums, in exactly the zero case; and reusing `!= null` would have been wrong for every numeric zero.
`WrappedTrivialTest` mirrors the checker instead, and throws for any kind not on the probed list —
the generator's usual "slipped eligibility" self-check rather than a silent short prefix.

`WrapMeasure.input.cs` exists because `Wrapped.input.cs` **cannot** cover this: it also carries
wrapped collections and maps, and one blocked member takes the whole contract. Its samples put every
wrapper present with every inner value trivial, which is the single case where all three candidate
rules disagree, and a field past 15 so a folded-tag mistake shows up as a two-byte tag.

A `string` needed its own arm: it has no `RawScalarMeasure` entry, and `MeasureRawString` already
includes the payload's own length prefix. Missing that emitted `long wrapN = 1 + ;` — the fourth
place the `!`-turns-null-into-nothing trap has bitten, and again the goldens caught it rather than
review.

Still blocked, and untracked beyond this line: **wrapped collections and wrapped maps**
(`[NullWrappedValue]` on a collection/map, and `[NullWrappedCollection]` in either scope). Those are
pure features composition on the write, so the size is derivable in principle — the element form
adds `OptionWrappedValueFieldPresence`, which means the inner field is written *even when trivial*,
i.e. **the opposite of the lone rule above** and a separate arm rather than a reuse of this one.

**...and the COLLECTION scopes, same day.** Both of them, plus the two composed, on the same probe-
first footing. The shapes, and the reason they are a separate arm rather than a reuse:

| | bytes |
| --- | --- |
| element-wrapped `[1,null,0]` | `0A-02-08-01` `0A-00` `0A-02-08-00` |
| element-wrapped `[""` ,`null`, `"a"]` | `0A-02-0A-00` `0A-00` `0A-03-0A-01-61` |
| element-wrapped group `[1,null,0]` | `0B-08-01-0C` `0B-0C` `0B-08-00-0C` |
| collection-wrapped `null` / `[]` / `[1,0]` | *nothing* / `0A-00` / `0A-04-08-01-08-00` |
| collection-wrapped group `[1,0]` | `0B-08-01-08-00-0C` |
| both, `[1,null]` | `0A-06-0A-02-08-01-0A-00` |

Three facts drive the emitter, and only the first was predictable:

- **an element wrapper always carries its inner field**, zero or not — that is
  `OptionWrappedValueFieldPresence`, and it is the **inverse** of the lone rule recorded above. So
  the collection arm has *no* trivial-value test at all, only a null one, and sharing code with the
  lone arm would have been actively wrong in both directions;
- **a collection wrapper renumbers its contents to field 1**, so the element tag is not the member's
  own — and the elements inside it are unconditional, zero included;
- **the two scopes compose by nesting**, which falls out for free: the element sum accumulates into
  a local and the collection wrapper then measures that local exactly as it would any body.

`null` versus `[]` is the whole point of collection wrapping and is the pair a single rule gets
wrong, so the fixture carries a sample with every collection present and empty, beside one with a
null element in every element-wrapped scope.

**Message elements went in on the same pass**, and cost less than the paragraph parking them
suggested: a wrapped element's payload is `1 + varint(sub) + sub` exactly as a scalar's is
`1 + payload`, so the only new thing is *where* `sub` comes from. It comes from the target's own
`Measure_` reached with a **null slot buffer** — the write leaves a wrapped element to the stateful
engine, which computes its own sub-lengths, so this sub-tree must reserve **nothing** or every later
length in the payload shifts. Same rule as a nullable-struct sub-message.

The sharp sample is an **empty** message element: `0A-02-0A-00`, a present inner field over a
zero-length body, where a *null* element is `0A-00`. A measure that treated "empty" and "absent"
alike would agree with ref-emit on every populated sample and differ only there.

Still out: **maps**, whose wrapping is two-sided — `OptionWrappedValueFieldPresence` rides on the
map while `OptionWrappedValue` rides on the value features, so the two scopes do not compose the way
they do for a collection, and it needs its own probe.

**Maps: probed but NOT built, 2026-08-22 — the evidence is here so the next attempt starts from it.**
Wrapping a map is a third arm rather than a variation, and the probe says so plainly:

| | bytes |
| --- | --- |
| `{1:2}` value-wrapped `int?` | `0A-06-08-01-12-02-08-02` |
| `{1:0}` value-wrapped `int?` | `0A-02-08-01` — **value side absent** |
| `{1:null}` value-wrapped `int?` | `0A-02-08-01` — **identical to the zero above** |
| `{1:""}` value-wrapped `string` | `0A-06-08-01-12-02-0A-00` — present |
| `{1:null}` value-wrapped `string` | `0A-02-08-01` |
| `{0:null}` | `0A-00` — both sides trivial, an empty entry |
| group value `{1:2}` | `0A-06-08-01-13-08-02-14` |
| collection-wrapped `null` / `{}` / `{1:2}` | *nothing* / `0A-00` / `0A-06-0A-04-08-01-10-02` |
| both, `{1:null}` | `0A-04-0A-02-08-01` |

**Wrapped maps — BUILT 2026-08-22, and the probe above is what made it cheap.** Both scopes, for
scalar and string values. The collection scope is a straight reuse of the collection rule (entries
renumbered to field 1, then length-prefixed, so null and empty differ); the value scope is the new
part, and it is *smaller* than the collection element form because the guard does not change: it
still asks `HasNonTrivialValue` of the **unwrapped** value, which is why a wrapped `int?` of 0 and
one of null are byte-identical. The measure mirrors that rather than wishing otherwise, and
`WrapMeasure.input.cs`'s `Ledger` pins it with a sample carrying both.

Excluded, matching the neighbouring decisions rather than by separate argument: an **enum** value
(written even when zero, which is the opposite of the guard the wrapper sits behind) and a
**message** value (out for maps generally until B43).

Two findings worth keeping:

- **a wrapped map value of zero and one of null are BYTE-IDENTICAL** (`0A-02-08-01` for both), which
  is the opposite of what wrapping is for. The entry side is still gated by
  `KeyValuePairSerializer.Write`'s `HasNonTrivialValue` on the *wrapped* value, and for `int?` that
  is `GetValueOrDefault() != 0` — so the wrapper never gets the chance to distinguish them. It is not
  a generator question at all; whether it is a protobuf-net bug is worth a separate look, and it is
  recorded here because a measure written from the docs would produce different bytes and look wrong;
- **collection-scope wrapping composes exactly as it does for a collection** — contents renumbered to
  field 1, then wrapped — so that half is a reuse. It is the *value* scope that is new.

What the build needs beyond the above is the **value scope** only. A first draft of this note claimed
a nullable value spelling (`Dictionary<int, int?>`) would also need work, because `MapSideBody` emits
`(ulong)(long)pair.Value`; that was **wrong**, and checking beat reasoning again. `(long)` on an
`int?` is a legal explicit conversion, and it is guarded by `MapSideGuard`'s `pair.Value != 0`, which
*lifts* and is `false` for null — so the cast never runs on one. `MapMeasure.input.cs` now carries a
`Dictionary<int, int?>` with a null, a zero and a real value, and agrees with ref-emit; the shape was
simply untested rather than broken.

#### Ranked, for "what next"

**As of 2026-08-22 there is one item on this list.** Everything else in the two tables above is
struck through, decided as a fallback, or blocked on a named prerequisite rather than on effort.

1. **inheritance** (B41) — the last real gap, and now the best-prepared one. The question of whether
   the exclusion was *necessary* is **settled: it was not.** A sub-type marker is a nested
   sub-message, optionally grouped and optionally present, and the engine frames it — so no slot is
   involved and the earlier "one slot per marker is not a fixed shape" objection is withdrawn.
   Prize measured two ways: **+179 contracts** (88.5% → 95.1% of the corpus), and **up to ~2.3×** on
   a deep prefixed hierarchy, whose per-layer cost is currently superlinear. A first implementation
   was **backed out** on an unexplained CLR fault in the corpus harness; the entry says where to
   restart. **No decision outstanding — this is ready to build.**

Held behind something else, not behind effort:

- **map MESSAGE values** — built, measured, and backed out: measuring them turns B43's latent
  null-map-value disagreement into a wrong length prefix (corpus 0 → 13). Blocked on **B43**;
- **unpacked repeated members with a non-default `DataFormat`** — the unary half landed; the
  element wire type is still derived from the kind alone, which is the piece to fix (B26/B30).

Settled rather than done, and not to be re-argued as absences: a **non-measuring** custom or
surrogate serializer is a *fallback* (Marc, 2026-08-22) — it takes the classic write-to-count path,
which is correct, and the remedy is the consumer's; the **cascade** row was never a gap of its own;
and **contract-level `IsGroup`** turned out to be backwards in the same way B35 was.

**None of these is a correctness problem.** Every one of them falls back to the classic
write-to-count path, which is what protobuf-net did before v4 and is still correct — the cost is
throughput, and the reason to care is that the write path is where v4's gains are (B38: 1.3×–2.3×,
and wide-512 overtaking Google.Protobuf).


### B43. ~~A null map value diverges~~ — **SETTLED 2026-08-21: null is not REPRESENTABLE in a map; the generator was right all along**

Found by the adversarial samples written for B6's fixture, then diagnosed wrongly twice from the
harness, then settled in twenty lines by running the thing directly. `RuntimeTypeModel` alone, no
generator anywhere near it:

```
write(null value)      -> 0A-02-08-07
read back              -> Map[7] is "" (length 0)      <-- the RUNTIME reader yields ""
write(round-tripped)   -> 0A-04-08-07-12-00
*** NOT ROUND-TRIP STABLE ***

write(empty string)    -> 0A-04-08-07-12-00            <-- identical to the re-write above
```

**The conclusion, and it is not a bug to fix.** `null` and `""` *are* distinguishable on the wire —
an omitted value field versus a present zero-length one — but they **collapse on read**, because the
reader has to produce *something* and produces `""`. So a null map value is **not representable**:
protobuf-net writes it losslessly-looking and reads it back as an empty string, and no change to the
generator can alter that, because the behaviour is entirely in the runtime path.

**Which settles "v3 core or v4 new bits" the other way from my second answer: neither.** It is not a
defect at all, it is what the map encoding can express. And the generated reader's `string v1 = "";`
— the generator's only such seed, everything else using `default` — is **exactly correct**: it
matches what the runtime reader yields. My "fix" to `default` would have made the generated reader
the odd one out, and was backed out.

**Two wrong calls, both from the same mistake**, kept because the reasoning looked sound each time:
first "the generated model writes different bytes" (line 62 compares serializations and *passes*),
then "the generated reader seeds `""` where the runtime gives `null`" (line 71 is the runtime model
reading its *own* bytes, and it fails). Both came from inferring behaviour from **which assertion
fired**. The twenty-line reproduction settled in one run what two rounds of harness archaeology got
backwards. Reach for it sooner.

**Marc's nullability idea survives, but the question it answers is sharper now.** For
`Dictionary<int, string>` the runtime's `""` is already right and already matches. The interesting
case is `Dictionary<int, string?>`, where the consumer has *declared* null expressible and the wire
cannot represent it — so the options are to preserve null in the generated reader (a deliberate,
harness-visible divergence from the runtime model, for a shape the wire cannot round-trip anyway),
or to say so at build time. That is a real design question, and a better one than "which literal
goes in the initialiser". A scope-bound AOT-only configuration attribute remains the escape hatch.

**The B6 fixture excludes the null sample** with a comment pointing here — not because the behaviour
is wrong, but because a sample neither engine can round-trip pins nothing.


## C. Schema front-end (`[ProtoSchema]`)

The design and the findings are in `notes/aot-schema-model.md`; the gap list is here, so there is
one to consult. (This used to say "lands on the **`aot-schema-model`** branch" — that branch is long
gone and the feature is on `v4`. It is the exact error the note at the top of this file warns about,
left in place by the very stack collapse it describes.)

**Already verified on bytes** against `RuntimeTypeModel` in both directions: every scalar width
including the `sint`/`fixed` spellings, `string` with protogen's proto3 `[DefaultValue("")]`
guard, `bytes`/`bool`/`float`/`double`, enums as members, nested messages and enums, `repeated` in
both protogen shapes, maps including the `bool`-key case, `import`, and the naming rules
(pluralisation, collision avoidance, package → namespace).

### C1. ~~Point the existing schema corpus at this path~~ — **done, 2026-08-14**

`SchemaSourcedCorpusProbeTests` runs all 268 schemas of `protobuf-net.Reflection.Test/Schemas`
through the front-end and tallies the verdicts. It is a **measurement, not a gate**: it asserts
only that a verdict is reached for every schema rather than thrown, so the numbers are reviewed
rather than defended.

```
schemas: 268   built: 241 (1,369 contracts)   refused: 27   unparseable: 0
     16  repeated enum          (the packed arm, B1)
      5  enum as a map value    (C4, same cause)
      6  proto2 `group`         (C6)
```

**It found a crash on its first run**, which is the whole argument for doing this before working
the list: an imported type reference (`.google.protobuf.Timestamp`) threw
`KeyNotFoundException` **out of the plan builder** — in a real build, an unhandled source-generator
crash taking the consumer's compilation with it. Two causes, both fixed: the type index skipped
files that were not `IncludeInOutput`, so imported types were never indexed; and the unary member
path indexed the dictionary directly instead of `TryGetValue`. Every lookup now refuses with a
diagnostic instead.

It also found a **spurious diagnostic**: 14 schemas were refused for "no messages", which is not a
failure — a schema of only enums, services or extensions legitimately contributes no contracts.
That was a warning telling the consumer off for something entirely valid.

**What it says about the remaining list**: 21 of the 27 refusals are the *single* parked item
(B1), so unblocking that recovers three quarters of them. The only genuinely missing *feature* in
268 real schemas is `group`. Everything else on the C list — extensions, well-known types, schema
options, cross-schema references — did not refuse a single schema, which is a much better basis
for ordering than the one I invented.

### C2. ~~`oneof`~~ — **done, 2026-08-14**

protogen emits it as **ordinary members with `ShouldSerialize{Name}()`**; the
`DiscriminatedUnion32Object` is a private field behind the property. The plan already models that
as `WriteCondition`, which emits `if (value.ShouldSerializeA())`. A couple of lines, not a feature.

### C3. ~~proto3 `optional`~~ — **done, 2026-08-14**

The same shape: a `ShouldSerialize{Name}()` over a private nullable backing field. Also just a
`WriteCondition`.

### C4. ~~Enum in a `repeated`, or as a map value~~ — **done 2026-08-14**

Both were refused, and neither refusal survived checking. The repeated-enum one claimed *"the
packed write arm disagrees with ref-emit on an empty collection"*; every clause of that failed (see
B1). The enum-map-value one was parked *"alongside the repeated enum, to keep the two moving
together"* — it had no reason of its own, and the enum map **key** was already supported.

Lifted, and held by the **byte gate** instead of by a refusal — `conformance.proto` gains
`repeated Grade grades` and `map<string, Grade> ranks`, with samples covering the **empty** case
specifically, since that was the shape the original disagreement was reported against. 1559
conformance cases pass, byte-identical to `RuntimeTypeModel`.

**Corpus: 241 → 261 of 268 schemas, 1369 → 1597 contracts, refusals 27 → 7.** The remaining 7 are
all `group` (C6), which is now the only genuinely missing schema feature.

### C5. ~~A map value that is itself a map~~ — **not a gap**

Withdrawn: proto forbids it. `map<string, map<string, int32>>` does not parse (*"expected
Symbol '>'"*), so the shape cannot occur; the refusal in the code is a defensive branch against
an unresolvable value type, not a feature gap. A map whose value is a **message that happens to
contain a map** is ordinary, and is supported.

Found by a scope test asserting the refusal and getting a plan instead — the third "gap" on this
list to evaporate on contact (with the enum map key, and the enum-proxy plumbing). Worth the
pattern: **a refusal nobody has tried to trigger may be describing an impossibility.**

### C6. proto2 — **`required` and defaults fixed 2026-08-14; `group` still deferred**

Not a deferral on inspection: `required` and `[default = x]` were **silently wrong on the wire**,
and the fix was two lines. `group` remains refused, which is safe.

The bug went both ways, which is why neither showed up as a missing feature:

| sample | ref-emit | us, before |
| --- | --- | --- |
| `new Required()` (all zero) | `08-00 12-00 18-00` | **`(empty)`** — every required member dropped |
| `new Defaulted()` (nothing set) | **`(empty)`** | a full payload — every declared default written |
| `Defaulted` with values equal to the declared defaults | writes them | omits the enum one |

The cause is that protogen presence-tracks proto2 differently from how the plan assumed:
`required` becomes `[ProtoMember(..., IsRequired = true)]`, which **drops** the write guard; and
**every** proto2 `optional` — with or without a declared default — is backed by a nullable field
and a `ShouldSerialize{Name}()`, so presence rather than value decides. We were comparing each
member against its type's zero, and the generated getters return the declared defaults.

So `[default = x]` needs **no handling of its own**: the condition REPLACES the value guard, so
the declared default never reaches a comparison. Two lines: set `IsRequired` from the label, and
extend `WriteCondition` to proto2 optionals.

`proto2`-ness has to come from the **file**, not the field: a proto3 singular field is also
`LabelOptional` in the descriptor, so the label alone cannot tell them apart and getting it wrong
would put a `ShouldSerialize` guard on every proto3 field in the corpus. Note `syntax` is *absent*
in most proto2 files, since it is the default.

**Why this was invisible:** the byte gate was proto3-only, and the corpus probe only asks whether
a plan BUILDS. `SchemaProto2ProbeTests` now reports the plan's view of each proto2 shape, and
`Schemas/legacy.proto` puts them on the byte gate — with samples chosen so the guard can fail: an
all-zero `required`, and values explicitly set EQUAL to their declared defaults.

Still deferred: **`group`** — 6 of the corpus's 268 schemas, and the only genuinely missing
schema feature. It is refused rather than mis-emitted.

### C7. ~~`extend` / extensions~~ — **already works, 2026-08-14**; well-known types and schema options deferred

Probed rather than assumed, and the extension half needed nothing: protogen emits extension
accessors as **static extension methods** (`Extensible.GetValue<T>(obj, 100)` /
`AppendValue<T>(obj, 100, value)`) rather than as members, so they are consumer API and never
reach the plan. The message carrying `extensions 100 to 199` is just an extensible contract, which
the AOT generator has supported throughout — `SchemaPlanBuilder` already marks every
schema-sourced contract `ProtoExtensibleKind.Untyped`, matching protogen's `: IExtensible` on
every message. An `extend` block adds no members and needs no plan.

Worth knowing: those accessors DO work under native AOT, but only for the generic overloads at
the default `DataFormat` — which is exactly what protogen emits. See `docs/aot.md`'s known issues.

Still deferred here: the **well-known types** (`Timestamp`, `Duration`, `Any`), where the
compatibility level starts to matter, and **schema-level options** that can change the contract.

### C8. ~~Cross-schema type references~~ — **covered, 2026-08-14**

The corpus run covers this: the type index is built across every file in the set including
imports, and 241 of 268 corpus schemas build — most of which import. It was the *absence* of
import indexing that threw `KeyNotFoundException` out of the plan builder on the first run, so
this is now tested by the sharpest possible route rather than untested.

### C9. The schema is parsed twice — deferred

`ProtoFileGenerator` parses each schema to emit DTOs; `AddSchemas` parses it again to build the
plan. They cannot share it, because sharing means one generator.

Two things make this less urgent than it sounds: the DTO generator is **not incremental** so it
re-parses on every compilation, while the model side re-parses only on change — meaning the *new*
parse is the cheaper one; and the real fix is B8. Worth knowing that the second parse was
initially **wrong** rather than merely redundant (no `IFileSystem`, so `import` failed), which is
the reason to distrust "just parse it again" as a general answer.

### C10. A precedence rule with no reachable scenario — open

`AddSchemas` resolves a name clash between a schema-derived and a symbol-derived contract by
letting the **symbol** win. Plausible — a consumer who wrote the DTO by hand meant it — but no
case has been found where the clash arises, and **a rule with no reachable scenario is a rule
nobody has tested**. It may want to be a diagnostic instead of a silent precedence.

### C11. `ProtoFileGenerator` keys schemas by leaf name — known limit

`Path.GetFileName` then `set.Add(name, …)`, so two same-named `.proto` files in different
directories do not both produce DTOs. Pre-existing and not the model path's, but it means the
ambiguity `PBN3021` reports is only reachable in a project whose DTO generation is already
incomplete. The diagnostic still earns its place: it names the problem where the alternative is a
silent pick.

### C12. Extension *properties* for `extend`, via C# 14 extension blocks — **tracked, opt-in when built**

Marc, 2026-08-14. protogen emits extension accessors as static methods (see C7):

``` c#
public static string GetNote(this Base obj) => Extensible.GetValue<string>(obj, 100);
public static void SetNote(this Base obj, string value) => Extensible.AppendValue<string>(obj, 100, value);
```

C# 14 **extension blocks** allow extension *properties*, so the same thing could read as an
ordinary member — `thing.Note = "x"` rather than `thing.SetNote("x")`:

``` c#
public static partial class Extensions
{
    extension(Base obj)
    {
        public string Note
        {
            get => Extensible.GetValue<string>(obj, 100);
            set => Extensible.AppendValue<string>(obj, 100, value);
        }
    }
}
```

Four things to settle before building it, in the order they bite:

- **TWO gates, and they are AND — not either** (Marc). It is API-breaking, so the primary gate is
  an explicit opt-in: another protogen option in the shape of `SubTypes`, honoured on all three
  routes, **off by default**. The language version is a *second* guard on top, never the enabling
  condition.

  **This distinction is the whole point**: nobody should get an API break as a side effect of a
  machine acquiring a newer SDK.

  **PREREQUISITE, found by Marc questioning the claim above.** The build-tools path *does* read
  the language version from the project — `context.ParseOptions.LanguageVersion` in
  `ProtoFileGenerator` — so it is not blind, as this note first said. But **the mapping stops at
  `CSharp9`**: everything newer falls to `_ => null`, and `ctx.Supports(null)` returns *true*
  ("default is highest"). So every modern project currently reports **no** language version, and a
  langver gate would be **inert** — the mechanism would emit C# 14 syntax into a C# 10 project.
  That switch has to be extended before the second gate means anything, and it is a live
  latent bug rather than a new requirement: it is simply unexercised because nothing yet emits
  syntax newer than C# 9.

  The **CLI** is genuinely ignorant unless `+langver=` is passed, so the opt-in has to carry the
  weight there regardless — which is a second reason it, not the version, is the primary gate.

  So: opt-in off → nothing ever changes. Opt-in on, language version too low → a **diagnostic and
  fall back to methods**, not a build break; that is the failure mode the `PBN2000` floor exists
  to avoid elsewhere, and the reason it is a fallback here rather than a hard floor is that the
  consumer asked for a nicety, not for a wall.
- **`repeated` extensions do not fit the shape.** Today they are `GetTags` (returning
  `IEnumerable<T>`) plus `AddTags` — and a property cannot express "append". So this is not a
  blanket swap: either repeated extensions keep their methods (a mixed API, which is ugly but
  honest) or the property returns something with an `Add`, which changes the semantics. **This is
  the part that needs a decision, not just work.**
- **No AOT implication whatsoever.** These are consumer API and never reach the plan — see C7 —
  so nothing in the AOT generator or the byte gate changes. It is purely a protogen codegen
  nicety, which is also why it is safe to defer indefinitely.

### C13. ~~`ProtoFileGenerator`'s language-version detection stops at C# 9~~ — **fixed 2026-08-14**

`ProtoFileGenerator` maps `context.ParseOptions.LanguageVersion` onto the string protogen's
`GeneratorContext` parses, and the switch ends at `LanguageVersion.CSharp9 => "9"`, with
`_ => null` for everything above. `CommonCodeGenerator.GeneratorContext.Supports(Version)` then
reads null as **"default is highest"** and returns true.

So today **every C# 10+ project reports no language version to the code generator**, and every
`Supports(...)` test passes unconditionally.

**Harmless right now, and not harmless in general.** Nothing protogen emits is newer than C# 9, so
no consumer can currently hit it — but the failure mode is emitting syntax a consumer's compiler
does not accept, i.e. a build break in a project they did not change. Any feature gated on
language version (C12 is the first) is inert until this is fixed, which makes it a prerequisite
rather than a tidy-up.

Found by Marc questioning a claim in C12 that the Roslyn path was version-blind. It is not blind —
it reads the real value — but it discarded everything above C# 9, which has the same effect and is
harder to see.

**Fixed by decoding arithmetically rather than by naming constants.** From C# 8 the enum is
`major*100 + minor` (`CSharp8 = 800`, `CSharp10 = 1000`, `CSharp12 = 1200`), so the mapping names
nothing — which it must not, since this assembly compiles against the Roslyn 4.3.1 baseline where
`LanguageVersion.CSharp12` does not exist. That is the same reason `ProtoModelGenerator` already
spells its AOT floor `(LanguageVersion)1200`, and following that precedent means **C# 15 needs no
change here either**.

Safe to switch on, checked rather than assumed: every existing `Supports(...)` gate in
`CSharpCodeGenerator` is C# 3, 6 or 7.1, so reporting 10+ where nothing was reported before
satisfies all of them and changes no output — 403 BuildTools, 556 Reflection (both TFMs) and 1431
conformance tests pass with no golden drift.

**A correction worth keeping**, since it is the exact failure this file exists to prevent: the
first cut assumed the values were 10, 11, 12 and range-checked `>= 10 and < 100`. They are 1000,
1100, 1200 — so it matched *nothing*, and was a silent no-op that a hand-written test expectation
would have confirmed happily. Marc's aside that "for AOT *we* demand C# 12" is what led to the
existing `(LanguageVersion)1200` constant and the real numbering. `LanguageVersionMappingTests`
therefore **derives** its expectations from the enum rather than restating them, so the same
mistake cannot pass twice.

### C14. ~~protobuf **editions**, and refreshing `descriptor.proto`~~ — **LANDED (#1287) and GA in 3.3.21, 2026-08-17.** The deferral below is stale; read it as background

Marc, 2026-08-14. Editions replace the proto2/proto3 split with per-feature settings, and the one
that matters here is **`features.message_encoding = DELIMITED`** — which *resurrects group
encoding*, deprecated in proto3 and now back as a first-class choice. Marc's note: this is
substantially what he recommended to the protobuf team 15+ years ago, and it is what protobuf-net
has implemented throughout as `DataFormat.Group`.

**Status, 2026-08-19.** Editions **shipped**: `ff6a6cf4 Implement "editions" (#1287)` is on `main`
and released **GA as 3.3.21** on 2026-08-17. `DELIMITED` is handled through the schema front-end
(`Parsers`, both code generators, and a refreshed `descriptor.proto`), so the "what is missing is the
schema half" paragraph below and the `descriptor.proto` prerequisite are both **done**. Everything
after this block is background, kept because the mapping table and the packed-by-default polarity
warning are still the reference for anyone touching it.

**Caveat RESOLVED 2026-08-19 — see B35.** "Unusually well placed" was, for a few days, true of the
wire form and false of the write performance: a repeated grouped member disqualified its whole
contract from measure-first, so delimited measured 5.7× slower than length-prefixed. Fixed; delimited
now runs **4.5× faster** than length-prefixed, because a fully-grouped tree needs no measure pass at
all. The claim below is now true in both senses. The paragraph that follows is kept as the record of
what was wrong, since the shape of the mistake is the reusable part.

**The caveat as it stood.** "Unusually well placed" is true of the wire form and
currently *false* of the write performance. This is no longer a "fix it before editions ships"
question, because editions has shipped: a consumer can opt into `message_encoding = DELIMITED`
**today, on 3.3.21**, where it is the *faster* framing (14% at depth 512). On v4 the same consumer
gets 81,270 ns against length-prefixed's 14,258 — so choosing the spec-blessed option would cost them
**5.7×**, and leave them 4% slower than the release they upgraded from. That is a regression for
users of a **GA feature**, materialising at the v4 upgrade rather than at some future release.

So we are unusually well placed: the wire form is already implemented on both paths, and the
`DataFormat.Group` plumbing is the same plumbing editions needs. What is missing is the *schema*
half — recognising an `edition = "2023"` file and mapping its feature set onto the options
protobuf-net already has.

**Two features map onto options we already have**, per
[the encoding guide](https://protobuf.dev/programming-guides/encoding/#packed) (read 2026-08-14,
because "things keep changing"):

| edition feature | protobuf-net equivalent |
| --- | --- |
| `message_encoding = DELIMITED` | `DataFormat.Group` |
| `repeated_field_encoding = PACKED` / `EXPANDED` | `IsPacked = true` / default |

Note **Edition 2023+ packs by default**, which inverts the proto2 posture — so an editions
front-end has to treat "packed" as the default and `EXPANDED` as the opt-out, rather than the
reverse. Worth knowing before the mapping is written, since getting the polarity wrong is silent.

**A prerequisite, and one we have already stubbed a toe on:** our `descriptor.proto` needs
refreshing. It is behind upstream — regenerating it during the sub-type work turned up a missing
`FieldOptions.unverified_lazy` that had been silently landing in extension data — and editions add
a good deal more (`Edition`, `FeatureSet`, `FeatureSetDefaults`, and the `features` fields on every
options message). That refresh is worth doing on its own, ahead of and independent of editions
support, since a stale descriptor mis-parses schemas rather than merely lacking features.

See also **B14** — and note this paragraph **predicted B35 five days early**: groups currently
*defeat* measure-first rather than benefiting from it, which would make an editions-delimited payload
slower rather than faster until it is fixed. B14 was marked done the same day this was written; B35
now measures exactly the slowness predicted here. That corroboration is why "B14 regressed, or its
fix never covered this shape" is the leading hypothesis rather than one of three equals. That is the
ordering constraint between these two items.

## D. Decisions owed by a human

| question | detail |
| --- | --- |
| **manual review of the write-emitted goldens** | **65 changed vs `v4`**, plus **4 new fixtures** (`PackedAll`, `BclMeasure`, `RepeatedBytes`, `GroupedRepeated`) — all four now carry a `.reference.cs`, so ref-emit's own output is available beside every one. Start with `PackedAll.output.cs`: it is the only file showing all six `WriteRawPacked*` variants, three of which appeared in no golden before it existed. **The bodies moved four times since this review began** — B16's local folding, B16a's drift calls, B35's grouped-repeated arm, and the `GroupedElements` contract moving onto measure-first — so anything read before `f69d4baf` is stale. Each diff is uniform and skims quickly. **The one item still open, and the only thing owed by a human in this branch** |
| ~~do the two external PRs land before or after #1277?~~ | **Answered by events, 2026-08-17: both landed first.** #1276 and #1275 are merged into `v4` and forward-merged here. #1282 (build-time gRPC proxies) then landed too, and merged into `v4` on 2026-08-20 — see **B34**, where the measured overlap held. Nothing is now waiting on an external PR |
| ~~the tag ladder: keep or revert?~~ | **Settled 2026-08-14: narrowed, not reverted.** Split by *dynamic population* rather than kept or dropped wholesale — the one- and two-byte arms and the bool fold stay, the folded 3/4/5-byte arms go back to the shipped encoder. Two follow-on micro-ideas (`&` for `&&`, hoisting `RemainingInCurrent`) were answered by inspection and need no measurement; the reasoning is in the comment block |
| ~~when to rewrite `docs/aot.md`'s "needs its own project" advice~~ | **Done**, pre-emptively on `aot-schema-model`, so it arrives with the merge |

### B44. ~~A stateful hand-back inside a GROUPED raw body corrupts the stream~~ — **FIXED 2026-08-22, same day it was found**

Found while building B15's fixture, not looked for: round-tripping a contract with a grouped
self-recursive member *and* a nullable-struct message member threw
`ProtoException: Sub-message not read entirely; expected -1, was 7`.

**The WRITE was always right.** The generated model and `RuntimeTypeModel` produce byte-identical
output for that shape (`18-05-23-12-04-0A-02-18-07-18-06-24`), and the runtime model reads its own
bytes back happily. Establishing that first is what turned a vague "grouped members are broken" into
a one-line fix — the differential reports a *read* failure and a *write* failure identically, as an
exception, so the direction has to be checked rather than assumed.

**The cause is two negative encodings colliding.** `StartSubItem` saves the enclosing `_scope` in
the returned `SubItemToken` and `EndSubItem` checks `value64 < position` — "did this sub-item overrun
the scope it suspended". Inside a raw **group** scope, `_scope` is not a position at all: the raw
reader encodes a group as `-fieldNumber` and deliberately leaves position unbounded
(`PushGroup`). So the saved value is negative, the comparison reads it as a position far behind the
cursor, and a perfectly good stream is rejected.

The fix biases the saved value clear of the group-token range so the two can be told apart; see the
correction below, which is where the interesting part is.

**Why it had not bitten:** it needs a grouped member *and* a stateful hand-back in the same body.
The raw reader's hand-back (`StashTag` + `ReadMessage`) is used for maps, repeated engines and BCL
kinds, and the raw group scope arrived with gap B35 — but no fixture had both at once until
`DepthBoundary.input.cs`, which now carries one deliberately.

#### Correction, same day: the first fix was too broad

The first fix relaxed the overrun check to `value64 >= 0 && value64 < position`, on the reasoning
that a negative saved scope is never a position. That is true but incomplete, because **a negative
`value64` has two meanings**, and the relaxation conflated them:

- `StartSubItem`'s **group** arm returns `-fieldNumber` and does *not* touch `_scope`. Reaching
  `EndSubItem`'s `default` branch with such a token means the end-group never arrived — and that
  used to throw only *because* a negative "expected" accidentally failed the overrun comparison;
- the **length** arm saves the enclosing `_scope`, which is `-fieldNumber` when a raw group scope is
  active. That is the valid case this gap is about.

Relaxing the comparison therefore stopped an unterminated group being reported: `Examples`'
`TestUnterminatedGroup` went from a clean `ProtoException` to an `EndOfStreamException` from further
down the stream. **The full traversal caught it; the AOT battery did not**, because the shape is a
hand-built corrupt payload in the legacy suite and nothing on the generated path produces one.

The real fix biases the *saved* value clear of the group-token range —
`RawGroupScopeBias = 1L << 40`, against field numbers that stop at 536,870,911 — so `EndSubItem`
can branch on which negative it is holding, and every existing path is left byte-identical. Two
weaker discriminators were tried and rejected first: the token alone cannot say (both are
`-fieldNumber`), and `_scope == position` does not separate them either, because a length-bounded
root leaves `_scope` equal to the position at the end of an unterminated group too.

### B45. ~~A missing MESSAGE value in a map reads back as `null` from the generated model~~ — **FIXED 2026-08-22**

Found 2026-08-22 while investigating B6's message-value question, and **independent of it**:
reproduced with message-value measurement disabled, so nothing about measure-first is involved.

A map entry carrying a key and **no value field** is legal and common — it is what protobuf-net
writes for a trivial value. Reading one back:

```
bytes            4A-02-08-03                 (entry: key 3, no value)
runtime model    Parts[3] = new Leaf()       <-- an EMPTY INSTANCE
generated model  Parts[3] = null
```

The runtime path is `KeyValuePairSerializer.Read`, which tests `ValueChecker.IsNull(value)` and then
calls `CreateDefault` — and that deliberately *reads an empty payload through the serializer* rather
than returning `default`, with the comment "useful in case the type is using a non-trivial
constructor or factory API". So the runtime never yields a null map value; ours does.

**This is the mirror of B43 and settles it the same way round.** There, a null *string* value read
back as `""` because the reader has to produce something. Here a null *message* value reads back as
an empty instance for exactly the same reason. The runtime is self-consistent — a map value is never
null coming out — and the generated reader is the odd one out.

**Only a READ can see it**: writing is byte-identical either way, which is why the corpus - which
compares bytes - never caught it, and why the repro needs a hand-built payload.

#### Fixed 2026-08-22 — and the cause was one level up from where this entry looked

This entry assumed the two paths differed inside `KeyValuePairSerializer`. They do not: **the
generated map read never reaches it.** For the native shape the generator inlines its own entry
loop, seeding `v = default` and assigning `map[k] = v` at `entryDone`, so `CreateDefault` was simply
never on our path. That is also why the fix is ours to write rather than a flag to set.

`ReadEmpty_<T>` mirrors `CreateDefault`: it creates a reader state over an **empty** buffer and calls
`RawRead_<T>` through it. Reading an empty payload is deliberately not the same as `new T()` - it
also fires the deserialize callbacks, which is exactly what the runtime does, and protobuf-net's own
comment for it is *"useful in case the type is using a non-trivial constructor or factory API"*.

Two things worth keeping:

- **the helper is scoped to types actually reached as a map value**, and by the *same* predicate the
  entry loop is gated on (`RawMemberFallbackReason(member, ...) is null`), not a broader one. A
  broader set names a `RawRead_` that does not exist - an **interface**-valued map is exactly that
  shape, since a hierarchy reads through `RawReadSub_`, and it broke the build on the first attempt.
  Scoping also matters for size: a helper beside every `RawRead_` would add a method per contract to
  a model that has thousands.
- **`MapMissingValueTests` asserts the reference first**, so a change in protobuf-net's own behaviour
  surfaces as the premise failing rather than as a mysterious failure of ours.

### B46. ~~Callbacks on a HIERARCHY layer never fire~~ — **CLOSED 2026-08-23: both directions, root-only**

**Found while building B41, and deliberately not fixed there.** `EmitSubTypeContract` has never
called `EmitCallback`: a hierarchy contract's `ISerializer<T>.Write` is a one-line delegation to the
root's `WriteSubType`, and `WriteSubType` walks markers and members with no callback anywhere. So
`[ProtoBeforeSerialization]`, `[ProtoAfterSerialization]` and the `[OnSerializing]`/`[OnSerialized]`
family are **silently dropped** for any type in a `[ProtoInclude]` hierarchy.

Confirmed by fixture rather than by reading: `Data/Diagnostics/HierarchyCallback.input.cs` declares
a base with both protobuf-net callbacks and a derived layer with `[OnSerializing]`, and the emitted
output contains no call to any of the three. It sits under `Diagnostics/` so it can be *inspected*
without being linked into `AotRefGen` or `AotConformanceTests` - not because it reports a
diagnostic, which it does not.

Three things worth stating before anyone picks this up:

- **B41 did not introduce it and does not widen it.** `MeasureSub_` mirrors the write deliberately,
  including the absence, so the measure and the write observe the same object and cannot disagree
  about a length. Firing in the measure alone would be strictly worse than firing in neither.
- **the deserialize side is fine.** `ReadSubType` is a different emitter and does fire its pair;
  this is the serialize half only.
- **the conformance suite WOULD catch a fix that got it wrong**, which is the cheap way in: it
  compares generated bytes against `RuntimeTypeModel`, and ref-emit's `TypeSerializer` does fire
  these - so a callback that *mutates* a serialized member is a byte-level difference today. That
  also means a fixture for it belongs in `Data/` proper once the fix lands, not in `Diagnostics/`.

#### The rule, probed — and the obvious guess is wrong

`RuntimeTypeModel`, three layers, a **distinct** callback on each:

| serialized as | fires |
| --- | --- |
| `Leaf` as `Base`, to a stream | `base.before`, `base.after` |
| `Leaf` as `Base`, to an `IBufferWriter` | `base.before`, `base.after` |
| `Holder{Leaf}` to a stream | `base.before`, `base.after` |
| `Holder{Leaf}` to an `IBufferWriter` | the same pair **twice** (the known backend rule) |
| `Leaf` as `Middle`, to a stream | `base.before`, `base.after` |

**Only the ROOT's callbacks ever fire**, whatever the runtime type and whatever declared type it is
serialized as. `Middle`'s and `Leaf`'s never run at all. That is worth stating loudly because
*members* work per layer - each layer writes its own - so a per-layer rule is what one expects, and
it is not what happens. (The first probe was inconclusive by accident: naming every layer's callback
`B4()` made each hide the last, so "only base ran" could have been C# method hiding rather than
protobuf-net. Re-probed with distinct names, same answer.)

**Fixed for serialize 2026-08-22.** Emitted in three places, all root-only: the classic
`WriteSubType`, `RawWriteSub_`, and `MeasureSub_`. The measure one is not optional - both passes must
observe the same object or the measured length will not match the bytes (B42's rule), and
`ProtoWriter.IsMeasuring` is how a consumer tells them apart. `CallbackHierarchyTests` pins the root
firing, the derived layer *not* firing, agreement with ref-emit on the **set** (not the count, which
is a property of the path), and the two passes staying symmetric rather than splitting 2/1 - all four
confirmed to fail with the emit reverted.

#### The DESERIALIZE half — CLOSED 2026-08-23, and the probe named the mechanism

`base.beforeDeser` fires with the instance **already constructed as `Leaf`** and the root's own field
still `0`; `base.afterDeser` with it populated. So the hook is positioned *lazily*, at the point the
instance first exists - which for a sub-typed payload is after the marker field has been read, since
the marker is written before the layer's own members.

That has no single place in our emit to match: `ReadSubType` hoists `value.Value` **per case**,
deliberately, because forcing it at the top would construct the ROOT type for a payload that names a
sub-type.

**The answer was already in protobuf-net, and reading `TypeSerializer` beat designing something.**
`SubTypeState<T>.OnBeforeDeserialize(Action<T, ISerializationContext>)` is public, and registers a
callback that runs *when the instance is constructed* - "if the item already exists, the callback is
executed immediately". That is exactly the lazy positioning the probe measured, and it is precisely
what ref-emit uses (`_subTypeOnBeforeDeserialize`, registered at the top of its own `ReadSubType`).
So the generated root registers the same hook, and the after-hook fires on `value.Value` at the end.

**Two things had to become root-only, and the second was a pre-existing divergence of its own:** the
new before-hook, and the *existing* after-deserialize emission, which was firing on **every layer**.
That surfaced only once the before-half worked - the test went from "base's never fire" to "derived's
fire too" - and it had to be gated in **both** read shapes, the raw `RawReadSub_` and the classic
`ISubTypeSerializer.ReadSubType`. Fixing one and not the other looks green on whichever path the
fixture happens to take.

**The whole family now reads: on a hierarchy, only the ROOT's callbacks fire, in both directions.**
Members are the opposite - each layer writes its own - and that asymmetry is the thing to remember.

**Priority: low on frequency, high on surprise.** A callback that silently never runs is the failure
mode this file exists to catch, but a hierarchy carrying one is rare enough that the corpus contains
none - the 3134-contract differential is byte-identical today, which is evidence that nothing in it
has this shape rather than evidence that the shape works.

### B47. ~~What does the NON-SEEDABLE slice of the corpus contain that nothing else covers?~~ — **surveyed and CLOSED 2026-08-23: two real holes, both now fixtured**

Marc asked it directly, and it is a fair question to be able to answer with data rather than a
shrug: the differential corpus skips **176** contracts as *not seedable* — 157 non-public, 19
open-generic — because a `typeof(...)` in another assembly cannot **name** them. That is a harness
limit, not a generator refusal, so "what would we gain by naming them" is worth knowing.

#### Method

`PBN_SHAPES=1` (new, in `Corpus.cs`) prints one line per contract: bucket, name, and a coarse
signature of every member — type plus any ProtoBuf/DataContract/Xml attribute. Diff the non-seedable
buckets' feature sets against the union of the seeded ones, then **probe `RuntimeTypeModel` on each
structurally distinct survivor**, because a shape protobuf-net itself refuses is a *parity match*
and not a hole.

**Most apparent novelty was an artefact of the signature vocabulary** and had to be discounted by
hand: a distinct user enum (`NegEnum`) or `base:SomeBase` is a *name* not seen before, not a
*shape*. 36 "novel" features reduced to nine structurally distinct ones.

#### Three are refusals — naming them would buy nothing

Probed, and now in the `AGENTS.md` parity table:

| shape | `RuntimeTypeModel` |
| --- | --- |
| `int[,]` (`Examples.MultiDim`) | throws *"Repeated data of type System.Int32[,] is not supported"* |
| `string[][]` (`Examples.ArrayArray`) | throws *"Nested or jagged lists, arrays and maps are not supported"* |
| `List<int>[]` (`Examples.ArrayList`) | throws, same |

Seeding these would move them into the *"both threw"* bucket, which is already non-zero and
deliberately not gated on.

#### The open generics are a non-question

19 contracts whose only novel feature is `member:T`. Open generics are **refused by design** — the
services type is one non-generic class, so there is nowhere to put the parameter. Naming them yields
19 `PBN3002` drops and no coverage.

#### Two were real holes, and are now fixtured

Both build and round-trip on `RuntimeTypeModel` (probed first), and appeared in **no** fixture, **no**
seeded contract and **not** `AotSmoke`:

- **`IReadOnlySet<T>`** — the standout, because it is not merely uncovered but a path written *on
  purpose and never run*: `ProtoModelGenerator.Parse.cs` probes for `CreateReadOnlySet` and falls
  back to the 3.x misspelling `CreateReadOnySet` when only an older Core is referenced. The only
  `IReadOnlySet` contract in the corpus is `Examples.ReadOnlySetSerializerTests.ReadOnlySetData<T>`,
  which is non-public **and** open-generic — so relocating it would not have helped, since making it
  public leaves it generic. New `ReadOnlySet.input.cs` instead, with scalar, string and **message**
  elements;
- **`LinkedList<T>`** — resolves to `CreateEnumerable` and round-trips; added to `Exotic.input.cs`,
  which needed no special treatment since `LinkedList` exists on every TFM.

`ReadOnlySet.input.cs` is treated exactly like `DateOnly.input.cs`, and confirmed rather than
assumed: its golden **is a drop** (the golden tests compile against the netstandard2.0 BuildTools
assembly, which has the language type but not the factory), and it is `<Compile Remove>`d from
`AotRefGen`, which is net472 and has no `IReadOnlySet` at all — so it has no `.reference.cs`,
deliberately. The net8.0 differential is where it is really exercised, and the emitted factory was
checked to be `CreateReadOnlySet` rather than anything else.

**Delta: conformance 1811 → 1840, all green; no bug found.** Adding coverage that finds nothing is
still worth having — it moves both shapes from *unmeasured* to *measured*, which is the standing
rule about `AotSmoke` applied to the fixture suite.

#### One residual, stated rather than glossed

**The `CreateReadOnySet` fallback branch is still unreachable by any gate.** It fires only when the
consumer references a Core old enough to lack `CreateReadOnlySet` but new enough to have the
misspelling — and the netstandard2.0 Core the goldens use has *neither*, which is why that golden is
a drop rather than a fallback. Testing it needs a harness referencing a 3.x package, which nothing
here does. The forwarder exists so previously-generated code keeps binding, so the risk is low, but
it is not zero and it is not covered.

### B48. Drive the native trim/AOT warnings to ZERO — **23 → 5 unique, −116,224 bytes; the last 5 are ALL design-level, and 5 is a defensible preview position**

**Progress, each step measured on a clean publish** (the publish is incremental, and a second run
reports *nothing at all*, which reads exactly like success):

| | unique | total | bytes |
| --- | ---: | ---: | ---: |
| baseline | 23 | 28 | 3,885,056 |
| step 1 — gate `DynamicStub.SlowGet` | 19 | 24 | 3,882,496 |
| step 2 — `TryResolveSerializer<T>` | 18 | 19 | 3,886,592 |
| step 3 — suppress the unreachable root demand | 14 | 15 | 3,886,592 |
| step 4 — gate `TryDeserializeList` | 13 | 14 | 3,848,704 |
| step 5 — gate the aux list branch | 8 | 8 | 3,839,488 |
| step 6 — gate aux auto-construction | 7 | 7 | 3,840,000 |
| step 7 — gate type-by-name resolution | 6 | 6 | 3,810,816 |
| step 8 — annotate `GetUninitializedObject` | **5** | **5** | 3,810,816 |
| step 9 — split `TypeHelperConstruct<T>` out | 5 | 5 | 3,800,576 |
| step 10 — separate the wrapper default from the factory | **5** | **5** | **3,768,832** |

**Step 1 pays back exactly what B40 (entry-point dispatch) borrowed**, and could not have been done
before it: `SlowGet` is entirely the reflective route to a stub, and it is only safe to delete under
AOT because registration now supplies one for every generated contract. Behaviourally inert —
`TryCreateConcrete` already caught and yielded `NilStub`. **Returning `NilStub` rather than throwing
is deliberate despite the licence to throw**: `Get(type)` legitimately answers `NilStub` in normal
control flow (`typeof(object)` is seeded to it, and `TrySerializeRoot` walks up base types expecting
misses), so a throw would break working code.

**Step 2** is the same gated split `ResolveSerializer<T>` already uses. Note the alternative —
annotating `ConcreteStub<T>`'s `T` — would have **satisfied** the warnings while *keeping* the
metadata, i.e. grown the binary rather than shrunk it.

**Step 3** suppresses where the demand is provably not ours: `SerializeRoot<T>`/`DeserializeRoot<T>`
annotate `T` for an **optional** serializer argument, and every call site there has already resolved
one and returned false if it could not.

**Bytes are flat throughout** (+1,536 from baseline) and deliberately do *not* return to the pre-B40
3,673,088 — the `ConcreteStub<T>` instantiations that make the non-generic API work are what
registration is *for*.

**The mechanism matters more than the gate, and cost a wasted publish to learn: throwing through a
void helper removed NOTHING.** ILC substitutes the condition with a constant, but only deletes the
rest of the method if it can see control does not continue — which a `void` throw-helper does not
tell it. `throw AuxiliaryListNotSupported(type)` **at the site** dropped 38 KB immediately. Any
future gating here must throw at the site or it is decoration.

**THE RULE, after two measured questions from Marc:** a gated arm that wants ILC to delete the rest
of the method must **terminate in IL**. Two forms do, identically; one does not.

| form | unique | total | bytes |
| --- | ---: | ---: | ---: |
| `throw Create…(x)` at the site | **8** | **8** | **3,839,488** |
| `ThrowHelper(x); return default;` | **8** | **8** | **3,839,488** |
| `ThrowHelper(x);` marked `[DoesNotReturn]`, no return | 12 | 13 | 3,887,104 |

**`[DoesNotReturn]` does not substitute for the `return`.** It is a **C# flow-analysis** annotation —
it makes the *compiler* treat following code as unreachable for definite-assignment and nullability
purposes, and it does not change the emitted IL. ILC's reachability is over IL, so the body below a
bare `call` survives and every demand in it survives with it: four warnings and 47,616 bytes worse.
(It is also not used anywhere in Core and has no netstandard2.0 polyfill, so adopting it would have
cost one for no gain.)

**The helper-plus-`return` form is what the codebase uses**, since it keeps the existing
`ThrowHelper` convention and measures the same. Noted at the helper itself so the next person does
not retry the bare call.

**Tried and reverted: annotating the four `IL2067` parameters.** It *relocated* rather than removed —
three cleared and three appeared (`ExtensibleUtil.GetExtendedValues`, `TrySerializeAuxiliaryType`,
`PrepareDeserialize`), taking the total from 8 to 10. Two specifics worth keeping: **`ref Type`
erases what the caller knew**, so `DeserializeRootFallback`'s own annotation was discarded the moment
it passed through `PrepareDeserialize`; and annotating `CreateNonTrivialDefault` merely moved its
warning onto `TypeHelper<T>`'s cctor as `IL2087`, where fixing it would mean a class-wide demand on
every `T`. This entry already said the cluster needs restructuring rather than annotation — that is
now evidence rather than expectation.

**Not gated, and the reason is a correction:** the aux path is **not** wholesale broken under AOT.
`AotSmoke` asserts `Extensible.AppendValue` round-trips and it passes natively, so the **scalar** aux
path works; only the list/construction half needs dynamic code. **The `AGENTS.md` note saying
`AppendValue` "does not work under AOT, and fails silently" is stale** and should be re-checked when
that section is next touched. A blanket gate would have broken a working path and the smoke test
would have caught it — which is the argument for having the check at all.

**Step 6 applies Marc's "nightclub rules" — *if your name's not down, you're not coming in*.** The
aux path's `Activator.CreateInstance(type, nonPublic: true)` constructs an arbitrary **unregistered**
type by reflection, which is precisely what a name-on-the-list model excludes, and ILC keeps no
constructor for a type nothing named. Gated to throw.

**It did NOT remove the need for aux, and that is the useful finding.** `AotSmoke` asserts
`Extensible.AppendValue`/`GetValue` round-trip and still passes: the **scalar** aux path needs no
reflection at all — `DynamicStub.CanSerialize` finds an inbuilt serializer and the read/write go
through it. So aux splits cleanly in two, and only one half is nightclub-excluded:

| half | under AOT |
| --- | --- |
| **scalar** aux (`Extensible` values, bare primitives) | works, and is still needed |
| **list / construction** aux (bare `List<T>` roots, `Activator` on an arbitrary type) | gated, throws |

**Step 7** gates `Type.GetType(string)` — the one demand nothing can annotate, since the trimmer
sees a string. Note what is *not* gated: the `DynamicTypeFormatting` handler above it is
consumer-supplied and needs no reflection, so anyone who wires one up keeps working; only the
reflective fallback throws. Worth 29,696 bytes on its own, because that fallback drags type-name
resolution in with it.

**Step 8 is the counter-example to "annotation only relocates"**, and the difference is the useful
part. `GetUninitializedObject` is **on the generated path** (`SkipConstructor` emits a call), so
there was never a gate available — but its callers pass `typeof(T)` **concretely**, so the demand is
satisfied at the site instead of propagating. Nothing new appeared and the bytes did not move. The
flags matter: `DynamicAccess.Activated` is *not* the right constant, it lacks `PublicConstructors`,
and using it left the warning in place with a shorter message — which is how the earlier batch
attempt hid the fact that this one was fixable at all.

**So the rule refines to: annotate where the callers already name the type concretely; gate where
they cannot.**

**Remaining: 5**, which are really **three** problems:

| id | member | cause |
| --- | --- | --- |
| `IL2091` | `KeyValuePairSerializer.CreateDefault<T>` | **`TypeModel.CreateInstance<T>`** |
| `IL2091` | `TypeHelper<T>` cctor lambda | **`TypeModel.CreateInstance<T>`** — same call |
| `IL2067` | `CreateNonTrivialDefault` | same `TypeHelper<T>` cctor; relocates onto it if annotated |
| `IL2067` | `DeserializeRootFallback` | blocked by `ref Type` erasing the annotation |
| `IL2091` | `SubTypeState<T>.Cast`'s `Merge` | needs the annotation on every consumer |

1. **`TypeModel.CreateInstance<T>` — three of the five. ATTEMPTED 2026-08-23, and the prediction
   FAILED.** It cleared none of them, and the reason is worth more than the attempt was.

   The demand is **not** in `CreateInstance<T>`. Narrowing it is still right and was kept — its
   `ContractType` came from the `TryGetSerializer<T>` fallback, which now routes through the gated
   `TryResolveSerializer<T>`, leaving only `ActivatorCreate`'s `Activated`, which is load-bearing
   under AOT. But warning-neutral and +512 bytes, i.e. noise.

   The demand is in the **callers' own unannotated `T`**, and satisfying it there means going up to
   *class* level, which is where it explodes:

   | attempt | result |
   | --- | --- |
   | annotate `TypeHelper<T>`'s class `T` with the **narrowest** useful demand (`Activated`) | **5 → 25 unique, 40 total** |
   | annotate `KeyValuePairSerializer.CreateDefault<T>` | 5/5 → 5/6 — moved to `Read`/`Write`, which would need it on the class |

   `TypeHelper<T>` is consumed by nearly every generic path, so a class-level demand propagates to
   all of them — a fivefold increase from the *narrowest* annotation available. Both were reverted;
   the reasons are recorded at both sites so neither is retried.

   **What this says about the remaining five:** they are not three problems after all, they are
   **five instances of one problem** — a generic utility whose `T` is unannotated calling something
   that demands. Annotation propagates it to a class, gating cannot remove it (these paths are
   genuinely reachable under AOT), so the only route left is **restructuring** so the demanding call
   is not on the generic path at all. That is a real piece of design work, not a tidy-up.

#### Which of the five a RAW emit path actually reaches (Marc asked; traced from the emitted code)

| warning | reachable on the raw path? |
| --- | --- |
| `TypeHelper.CreateNonTrivialDefault` | **yes, unavoidably** |
| the `TypeHelper<T>` cctor lambda (`Factory`) | **yes, unavoidably** |
| `SubTypeState<T>.Cast`'s `Merge` | **yes** |
| `KeyValuePairSerializer.CreateDefault<T>` | **no**, for a native map |
| `DeserializeRootFallback` | yes, but it is not emit at all |

**Assuming raw retires exactly one**, which is the useful answer: the rest live in the shared library
machinery that raw and classic both use, so `ClassicEmit` being doomed would not help.

- the two `TypeHelper<T>` ones are **static field initialisers**, and that cctor is triggered by
  `ValueChecker` (9 sites), `CanBeNull` (9) and `IsReferenceType` (6) — i.e. for essentially every
  `T`, whatever the emit mode. They were never reached "via the wrapped read" as first assumed;
- `SubTypeState<T>` is on the raw path — confirmed in `Inherit.output.cs`, which has
  `SubTypeState<Animal>.Create` ×4 and `ReadSubType<Dog>`/`<Cat>`/`<Puppy>`;
- the map one is genuinely retired by B45's inlined entry loop, and is reached only when a map falls
  back to `MapSerializer` (the non-native shapes in the member census).

#### Step 9: split `TypeHelperConstruct<T>` out — **no warnings, −10,752 bytes**

Marc offered two shapes; the other (short-circuiting the cctor on `IsDynamicCodeSupported`) is
**unsafe for `Factory`**, which feeds `SubTypeState<T>` on the raw hierarchy read — gating it to
null would break B41.

`NonTrivialDefault` and `Factory` moved to their own class, so the demanding initialisers no longer
ride in the cctor every generic path triggers. **The warning count did not move** (they follow the
code) but the binary lost **10,752 bytes**, which is the honest reason to keep it.

**Annotating the new class was tried and reverted**: `Activated` on `TypeHelperConstruct<T>` pushes
the demand onto its three consumers (`ReadWrapped<T>`, `SubTypeState<T>.Create`,
`SubTypeState<T>.Cast`) and the count goes **5 → 7**. Same lesson as `TypeHelper<T>` itself, one
level down.

#### Step 10: the wrapper default is not the factory's business — **−31,744 bytes**

Marc: *"something that forces that path not to trigger for inheritance chains, which seems unrelated
to what it is doing"*. Exactly right, and it was worth 31,744 bytes.

`NonTrivialDefault` and `Factory` shared a static constructor, so
`SubTypeState<T>.Create` — reached by **every** hierarchy read, see the trace above — was
constructing a *wrapper default* for every contract in every hierarchy, which it has no interest in.
Separated into `TypeHelperWrappedDefault<T>`, so only the null-wrapped read pays.

**The warning count did not move, and cannot by this route** — worth stating because it is the third
time today a promising split has not touched the count. `IL2067` is reported against
`CreateNonTrivialDefault`'s **own body** (a non-generic method taking `Type`), so it is emitted
wherever that method is compiled, whoever calls it. Only making the *method* non-reflective, or
unreachable, removes it.

**Worth knowing for whoever finishes this:** `CreateNonTrivialDefault`'s reflection is reached
**only for `Nullable<TStruct>`** — a non-nullable value type never gets there (its `Default` is
already non-null), `string` and `byte[]` are constants, and any other reference type returns `null`.
That is the same residue `TypeHelper<T>.ValueChecker` was left with, and it suggests the fix is the
same shape: a generic construction that does not go through `typeof(T)` at all.
2. **`DeserializeRootFallback` — one.** Needs `PrepareDeserialize` restructured rather than
   annotated, since `ref Type` erases what the caller knew. **Looked at properly 2026-08-25 and it
   is worse than "annotate the ref"**: that method *reassigns* `type` from **three** unannotated
   sources — `value.GetType()`, `Nullable.GetUnderlyingType(type)`, and
   `DynamicStub.GetEffectiveType(type)` — so annotating the parameter demands all three satisfy it,
   and the only way through is a chain of suppressions, none of which is individually provable.
   `value.GetType()` is the weakest: having an instance says the type is loaded, not that its
   members survived trimming. **Do not silence this one with suppressions**; it needs the type to
   stop being passed by `ref`, which is a signature change through six call sites.
3. **`SubTypeState<T>.Cast` — one.** Needs the annotation on the class's `T`, i.e. on every consumer
   including the generated path; `AGENTS.md` records it as deliberately left.

Marc: *"I'm concerned it is growing rather than shrinking; ideally we want to achieve zero."*

**The concern is fair and the growth is attributable.** The arc had been shrinking hard - 200 → 33
when `DynamicAccess.ContractType` came off the serializer interfaces, then 34 → 20 (the transport
type parameters, and −808 KB), 39 → 25 (the element annotations, −385 KB), 25 → 19
(`ThrowUnexpectedSubtype`, −277 KB). B40 then put **9 back** (19 → 28), and every one of them is the
same new cause. So the trend is not drifting: it took one deliberate step backwards for a
correctness fix, and that step is the first thing to pay off below.

#### The inventory, `AotSmoke` win-x64, 23 unique / 28 total

| id | n | what it means |
| --- | ---: | --- |
| `IL2091` | 8 | a generic argument does not satisfy the target's annotation |
| `IL2067` | 6 | a parameter's value cannot be statically guaranteed |
| `IL3050` | 4 | `RequiresDynamicCode` - `MakeGenericType`/`MakeArrayType` |
| `IL2070` | 3 | `this` argument to a reflection API |
| `IL2057` | 1 | `Type.GetType(string)` |
| `IL2055` | 1 | `MakeGenericType` |

Grouped by **cause**, which is how they have to be attacked - the id says what the analyser noticed,
not what to change:

- **A. `DynamicStub.SlowGet` — 4** (`TryCreateConcrete` ×3 as IL2055/IL2067/IL3050, `ResolveProxies`
  as IL2070). The reflective route to `ConcreteStub<T>`;
- **B. `ConcreteStub<T>`'s five members — 5** (all `IL2091`). **These are the ones B40 added**:
  the class declares no annotation on `T` while its members call `TypeModel.TryGetSerializer<T>`,
  which demands `ContractType`;
- **C. the auxiliary / list / construction cluster — 9** (`CreateListInstance`, `TryDeserializeList`,
  `TryDeserializeAuxiliaryType`, `ResolveUniqueEnumerableT`, `GetConstructor`,
  `CreateNonTrivialDefault`, `GetUninitializedObject`, `DeserializeRootFallback`). The legacy
  auxiliary paths a generated model never takes;
- **D. the residue — 5** (`SubTypeState<T>.Cast`'s `Merge`, `TypeHelper<T>`'s cctor lambda,
  `KeyValuePairSerializer.CreateDefault<T>`, `TypeModel.DeserializeType`, and one more IL2067).

#### The ladder, in the order worth taking it

1. **Gate `DynamicStub.SlowGet`'s reflective creation on `RuntimeFeature.IsDynamicCodeSupported`.**
   Highest value, lowest risk, and it **closes the loop on B40**: registration now supplies the stub
   for every generated contract, so the reflective route exists only for the *runtime* model. ILC
   substitutes the gate as a constant and eliminates the arm **before trim analysis**, so the demand
   disappears rather than relocating - the technique AGENTS.md already records for
   `TypeModel.ResolveSerializer<T>`. **Behaviourally inert under AOT**: an unregistered type already
   gets a `NilStub` today, because `TryCreateConcrete` catches. Expect cluster A (−4), and watch for
   cluster B going with it, since an eliminated arm may take `ConcreteStub<T>`'s demands too.
2. **Cluster B on its own, if step 1 does not carry it.** Two routes, and they are not equivalent:
   annotating `ConcreteStub<T>`'s `T` **satisfies** the warning while *keeping* the metadata (it
   would likely grow the 212 KB, not shrink it); gating the fallback inside `TryGetSerializer<T>`
   **removes** the demand. Prefer the second and measure bytes, per the standing rule that the count
   and the size do not move together.
3. **Cluster C — restructuring, not annotation**, and AGENTS.md already says so: *"the generic path
   must not reference the fallback at all"*. The largest piece of work here and the one to scope
   separately.
4. **Cluster D — assume irreducible until proven otherwise.** `SubTypeState<T>.Cast` needs the
   annotation on the **class**'s `T`, i.e. on every consumer including the generated path;
   `DeserializeType` is `Type.GetType(string)`, which is what `[ProtoInclude(tag, "name")]` needs and
   the generator refuses outright. These may need an API change or a feature switch rather than an
   annotation.

#### Two rules for whoever does it

- **Measure bytes as well as the count.** They do not move together: removing the transport
  annotations was −14 warnings and −808 KB; removing `MapSerializer`'s was −8 warnings and
  **exactly zero bytes**. A warning with a `file:line` is a reflective call in our source; one
  attributed to a bare type name is metadata kept alive by a demand, which is a size problem wearing
  a warning's clothes.
- **Clean `obj`/`bin` before each publish** - it is incremental, and a second run reports nothing at
  all - and **re-measure the baseline whenever a fixture changes**, since the count tracks fixtures.
  `AotSmoke` grew a non-generic check and two collection members this session.

### B49. A `.proto` `extend` of MESSAGE type cannot work with a generated model — **DONE (2026-08-25); and it was never an AOT-only problem**

Marc asked what `.proto` emits for extension values and which `TypeModel` it uses. Read off the
codegen and then measured, because the answer turned out to be worse than "the reflective one".

#### What protogen emits, and what it cannot say

For an `extend` block, `CSharpCodeGenerator` emits **static accessors**, not members:

```csharp
public static int GetFoo(this SomeMessage obj)
    => obj == null ? default : global::ProtoBuf.Extensible.GetValue<int>(obj, 42);
public static void SetFoo(this SomeMessage obj, int value)
    => global::ProtoBuf.Extensible.AppendValue<int>(obj, 42, value);
```

**There is no model parameter and no optional argument for one** — the signature is
`Get{name}(this Extendee obj)` and `Set{name}(this Extendee obj, T value)`, full stop. So the
model-less `Extensible` overloads are used, and `ExtensibleUtil` resolves those as
`model ??= TypeModel.DefaultModel`.

Model-taking overloads **do** exist (`AppendValue<TValue>(TypeModel model, IExtensible, int, TValue,
DataFormat)`), so this is a codegen shape rather than a missing API.

#### The failure, and the part that is genuinely surprising

`TypeModel.DefaultModel` is a **`NullModel`** until something touches `RuntimeTypeModel.Default` —
and an app built around a generated model never does. So:

| extension value | no model | with a model |
| --- | --- | --- |
| `int32`, `string`, `bytes`, `repeated int32` | **works** — `ExtensibleUtil`'s typed path finds an inbuilt `ISerializer<T>` and never consults a model at all | works |
| **enum** | **throws** | **works**, provided the enum is seeded into the model |
| **message** | **throws**, *"Unable to append a value of type X: no serializer could be resolved for it"* | **works** |

**The enum row was nearly recorded wrongly**, and the correction is worth keeping: a first probe had
it failing *with* a model too, which would have made enums a separate and worse problem. The model
simply had not been seeded with the enum type — extensions are invisible to the generator, so
nothing pulls the enum in. Seeded, it behaves exactly like a message. **So the rule is "message or
enum needs a model", not "message".**

**Measured identically on JIT and on a native publish**, which is the finding that matters: this is
**not** an AOT problem wearing an AOT error message. The message says *"This API resolves serializers
by reflection, so it does not work under native AOT or aggressive trimming"* — true, but it fires on
an ordinary JIT run too, and the reason is the null default model rather than trimming.

**Proven rather than inferred:** inserting a bare `_ = RuntimeTypeModel.Default;` before the call
makes the JIT run pass. That single line is the whole difference, and it is exactly what a
generated-model app has no reason to write. Under AOT it would not help either, since the reflective
model cannot build a serializer there.

`AotSmoke` now **pins the throw**, so the day this starts working the smoke test fails and says so.

#### Design, from Marc — recorded, not decided

> I wonder whether "interceptors" are our answer here, but *that* precludes two models sharing a
> type. maybe we enforce that the caller pass in the model as a diagnostic?

Three routes, with what is known about each:

1. **Add an optional model argument to the generated accessors** (`GetFoo(this X obj, TypeModel
   model = null)`) and have a diagnostic demand it where AOT is asked for. It is a codegen change
   plus an analyzer, both of which this repo already does; `Utils.AsksForAot` is the existing test
   for "this project wants AOT". The awkwardness Marc names is real — the calling code often cannot
   see the model — but it is *visible* awkwardness, which a silent wrong answer is not.
2. **Interceptors.** Rewriting the call site avoids touching the signature, and the machinery exists
   (`GrpcProxyGenerator` already intercepts `CreateGrpcService<T>`). Two limits, and the second is
   the one that decides it: it **precludes two models sharing a type** (an interceptor picks one
   model statically), and — worse — an interceptor may only rewrite call sites *in the compilation
   that declares it*, so calls made **inside the DTO assembly** are out of reach. `.proto` DTOs are
   routinely a separate assembly from the `[ProtoModel]`.
3. **Make the extension path model-aware without a parameter** — e.g. resolve through the extensible
   instance's own model. Not investigated; noted because it is the only route that needs neither a
   signature change nor a call-site rewrite.

**What is NOT in doubt** is that a message-typed extension silently has no working configuration
under a generated model today, and that the error blames AOT for something that also happens on JIT.
Correcting that message is worth doing whatever route is taken.

#### Pencilled in (Marc, 2026-08-23) — a migration that breaks neither binary nor build compat

> remove the `this` from the old generated extension API, add an overload with the `this` that
> optionally takes the type-model; this moves new compiled code to the new route without breaking
> binary or build compat

*"Just an idea at this stage"*, recorded as such — but the mechanism was **probed and it works**:

```csharp
public static int GetFoo(Msg obj) { ... }                              // was `this Msg obj`
public static int GetFoo(this Msg obj, TypeModel model = null) { ... } // new
```

| call form | binds to | |
| --- | --- | --- |
| `obj.GetFoo()` — extension syntax | **new** | extension invocation only considers `this` methods |
| `obj.GetFoo(model)` | **new** | |
| `Ext.GetFoo(obj)` — static syntax | **old** | a method applicable without optional arguments wins |

So **recompiling moves extension-syntax callers to the model-aware route silently and for free**,
which is the whole point of the shape. Binary compat holds because the old method still exists with
the same signature — `[Extension]` affects *source* binding only, so an already-compiled
`call Ext::GetFoo(Msg)` still resolves. Build compat holds because `obj.GetFoo()` still compiles,
now against the new overload.

**The one caveat, from the same probe:** an explicit **static** call keeps the old route, because
overload resolution prefers the candidate that needs no optional argument. That is the minority form
(protogen emits `this` precisely so people use extension syntax), but a diagnostic aimed at AOT would
need to recognise it, or those call sites would migrate silently *nowhere*.

Two open questions this does not answer, both worth settling before building it: whether `model = null`
keeps today's semantics exactly (it should — `null` is what the model-less overloads already pass),
and what the diagnostic demands when the calling code genuinely cannot see the model, which is the
awkwardness Marc already named.

#### Built (2026-08-25) — the overload pair, and `PBN3014` to move the rest

Both halves landed, in that order, and each is worth reading as a shape rather than as a fix.

**Phase 1 — the codegen** (`CSharpCodeGenerator.WriteExtension`). Exactly the pencilled design: the
existing accessor **loses its `this`** and keeps its signature; a new overload takes the `this` and a
trailing `TypeModel model = null`. The old one now forwards (`GetFooExt(obj) => GetFooExt(obj, null)`)
rather than duplicating the body, so there is one implementation to be wrong.

Two things the probe did not predict:

- **an ENUM extension needs a model exactly as a message does**, and a first probe said otherwise.
  That probe was wrong because the test model had never been seeded with the enum — a good reminder
  that a negative result from a hand-built model is only as good as the model. So the predicate
  everywhere below is *message **or** enum*, not "message".
- **a scalar, string, bytes or repeated-scalar extension is fine with no model at all**, which is
  why "just always demand a model" would be noise. `ExtensibleUtil` tries a typed path first, which
  finds an inbuilt serializer and never consults a model. This is what makes the diagnostic
  narrow enough to be an error under AOT rather than a blanket nag.

**Phase 2 — `PBN3014`** on `AotMigrationAnalyzer`, with `PassModelToExtensionCodeFixProvider`.

- **it matches by SHAPE, not by name**, and it has to: protogen lets the class be renamed
  (`ExtensionTypeName`) and the accessor names come from the field names, so there is nothing stable
  to match. The signal is a static method on a static class that either takes a `TypeModel` or has a
  same-named sibling that does — i.e. the overload pair phase 1 emits *is* the recognition key.
- **warning by default, error where the project asks for AOT** (`Utils.AsksForAot()`, shared with
  `PBN4016`). The failure is not AOT-specific — it throws on JIT too, whenever nothing has touched
  `RuntimeTypeModel.Default`, which is precisely a generated-model app — but a project that asked
  for AOT has no working configuration at all, so there it is a defect rather than a risk.
- **the fixer appends an argument rather than replacing the trailing one**, and that distinction is
  the only bug it could plausibly have had: a setter's last argument is the *value*, so
  `obj.SetFooExt(null)` is an ordinary call and overwriting it would silently discard it. The model
  parameter is located **by symbol** and only an argument genuinely bound to it is replaced;
  `DoesNotMistakeANullValueForTheModel` and `ReplacesAnExplicitNullModel` are the same source shape
  (`…(null)`) resolving opposite ways, which is why both tests exist.
- **the generated file would have warned about its own body.** The legacy overload forwards with a
  literal `null`, which is exactly the reported shape — so without a carve-out every protogen output
  reports `PBN3014` at a line the consumer cannot fix by regenerating. Suppressed narrowly: a
  same-named sibling call inside the same static class. Caught by the fixer tests rather than by
  review, because the preamble they stub is the generated shape.
- `Compile Remove`d from `protobuf-net.BuildTools.Legacy`, as `CodeFixes/**` is a glob there — the
  trap `AGENTS.md` records against `UseAotModelCodeFixProvider`, hit again for the same reason.

**What remains open is only the awkward call site**, and it is a documentation matter rather than a
gap: where the calling code genuinely cannot see a model, the answer is to pass one down or to reach
`Model.Instance`, which is what the fixer offers. And an explicit **static** call
(`Ext.GetFooExt(obj)`) still binds to the legacy overload, as the probe predicted — `PBN3014` reports
it, since recognition is by shape and the legacy method is half of the pair.

### B50. ~~A hierarchy where TWO layers declare `[ProtoBeforeDeserialization]` throws on the REFERENCE model~~ — **FIXED 2026-08-25**

**Found by the gate, not by review, and it had been red since B46 landed** — `Callbacks` indexes 11
and 12 (`HookedDerived`, `HookedHolder`) failed in `AotConformanceTests` with
*"Only one pending OnBeforeDeserialize callback is supported"*. The whole stack is ref-emit; no
generated code is involved, so it is a **protobuf-net limitation** rather than a generator gap.

`SubTypeState<T>` has **one** slot for a callback pending until the instance materialises, and every
layer of a hierarchy registers into it: `ReadSubType` hands the root's down through the sub-state's
constructor, and the derived layer's `InheritanceTypeSerializer.ReadSubType` then registers its own
on top. Two layers with a before-deserialize callback is therefore all it takes.

The fix is to **chain instead of refusing**. Two details:

- **a wrap, not `+=`.** The inherited callback arrived through a *contravariant* conversion, so its
  runtime delegate type is `Action<TBase, …>` while the new one is `Action<TThisLayer, …>`, and
  `Delegate.Combine` refuses to multicast across two delegate types — *"Delegates must be of the
  same type"*, which is what the first attempt produced. The closure costs an allocation only in the
  multi-layer case.
- **it changes no behaviour beyond removing the throw**, which is the half worth pinning rather than
  assuming. Both models still fire `base-bd;base-ad;` and nothing else, so **B46's root-only rule
  survives intact** — verified by comparing the two traces directly
  (`TheGeneratedModelAgreesWithRefEmitOnDESERIALIZECallbacksToo`), because the byte differential
  cannot see this at all: `Trace` is not a serialized member, so a divergence in *which* callbacks
  run is invisible to 3134 matching contracts.

**The process lesson is the more useful one.** The `HookedDerived` deserialize callbacks were added
as fixture decoration — "these must never fire" — on the strength of a probe that had only exercised
the *write*. The fixture then sat red through a full session because the conformance suite was run
with `--no-build` against a stale binary more than once. `--no-build` after editing anything the
generator or the library compiles is not a shortcut, it is a different test.

### B51. The shipping libraries are not NRT-enabled — **agreed for the next major (Marc, 2026-08-25). ServiceModel and Reflection DONE (PR #1332) and protogen now EMITS annotations; `protobuf-net.Core` DONE (PR #1360, 573 -> 0, 2026-12-15); `protobuf-net` and BuildTools remain**

**Marc:** *"I believe the libraries are not currently NRT enabled. we should fix that, mostly by just
turning it on and dealing with any build warnings. as a follow-up step after, we should fix the
generated code, but libraries first."*

Correct: every shipping library except `protobuf-net.HybridCache` has no `<Nullable>` at all, and
there is none in `src/Directory.Build.props` either, so they all compile oblivious.

#### Sized before starting, because "just turn it on" understates it about twofold

Measured by building each project with `-p:Nullable=enable` and deduping by file/line/column/code.
Note that switch is a **global** property and flows into project references, so a naive per-project
count double-counts Core; these are attributed to the file's own project:

| project | unique sites |
| --- | ---: |
| `protobuf-net.Core` | 1952 |
| `protobuf-net` | 1876 |
| `protobuf-net.BuildTools` | 717 |
| `protobuf-net.Reflection` | 493 |
| ServiceModel / Protogen / protogen / AspNetCore / NodaTime | 8–32 each |
| **total** | **5125** |

Top codes: `CS8625` (1438), `CS8603` (809), `CS8604` (792), `CS8600` (580), `CS8618` (512).

**Plus the public-API baselines, which are invisible in that number.** They are oblivious today — 10
annotated entries across the whole repo — so `RS0037` fires (692 times) saying *"PublicAPI.txt is
missing '#nullable enable', so the nullability annotations of API isn't recorded"*. Core (881+137),
`protobuf-net` (935+95) and Reflection (1065+5) all need re-recording. Suppressing `RS0037` would
build, and would silently stop tracking nullability on the public surface — which is most of the
point.

#### The pilot (ServiceModel, 2026-08-25) — and the finding that makes this tractable

Done end-to-end as the smallest shipping library: 7 real code sites, `#nullable enable` in both
baselines, clean.

**`RS0036` emits the exact annotated signature it wants**, e.g. *"Symbol 'static
…TryCreate(TypeModel! model, System.Type! type) -> …XmlProtoSerializer?' is missing nullability
annotations"*. So the baseline rewrite is **driven by the analyzer's own output rather than by hand**:
strip the `!`/`?` back off to find the un-annotated entry, and replace it. That turns ~3,000 lines of
baseline from manual work into a transform. The script used is in the session scratchpad; **it is
worth committing to the repo before stage 2**, since Core and `protobuf-net` are where it pays.

Every annotation in the pilot was a real contract, not an appeasement — which is the standard to
hold, per Marc's standing rule that `!` is a reading cost and the compiler should be convinced
instead. There is **no `!` in the pilot**:

- `TryCreate` → `XmlProtoSerializer?`: its doc comment already said *"null otherwise"*;
- `WriteStartObject`/`WriteObjectContent`/`ReadObject` → `object?`: `XmlObjectSerializer` declares
  them nullable, and `CS8765`/`CS8603` were the base disagreeing;
- `ArraySegment<byte>.Array` is `byte[]?`, so `segment.Array ?? Array.Empty<byte>()` — provably
  equivalent, because a segment with a null array carries `Offset`/`Count` of 0.

#### The ApiCompat question is RESOLVED (2026-08-26): annotations are invisible to it, and the gate works

The plan was to check whether nullability metadata trips package validation against the 3.4.0
baseline. It produced no `CP000x` diagnostics - and the first reading of that was that it proved
nothing, because the gate appeared not to run at all. **That was wrong on both counts**; see gap
B52, which was split out for it and is now closed. The gate runs, it fails the build on a removed
type, and the fully-annotated ServiceModel validates clean against its oblivious 3.4.0 baseline.

So annotating several thousand public entries across Core, `protobuf-net` and Reflection is a
no-op for package validation, and a genuine break landing in the same diff will still be caught.

#### The generated-code half - settled by measurement, and it is NOT what it looked like

Marc: *"the thing about reflection is that it has code-generated models, so either we need to
exclude those or fix the codegen."* Neither, as it turns out. Probed with a four-file experiment
(identical code, differing only in header/directive) reading the **emitted metadata**, not just the
warnings:

| file state | NRT warnings | emitted annotations |
| --- | --- | --- |
| no header, no directive | reported | non-nullable (the project setting) |
| `// <auto-generated>` header only | **suppressed** | **oblivious** (no `NullableContextAttribute`) |
| header + `#nullable disable` | suppressed | oblivious |
| header + `#nullable enable` | **reported** | annotated as written |

So a generated file is **outside the nullable context entirely** - it neither warns *nor annotates*,
whatever the project says - and an explicit directive overrides that in either direction. Three
consequences, two of which corrected a wrong conclusion of mine reached an hour earlier:

- **Reflection can be NRT-enabled with zero codegen work.** `Descriptor.cs` and `CustomOptions.cs`
  stay oblivious exactly as today, so nothing false is recorded into its 1065-line baseline. I had
  claimed enabling it would bake non-nullable annotations onto optional message members; that was
  wrong, and only checking the metadata rather than the warnings showed it.
- **Emitting `#nullable disable` from protogen would be a no-op**, since the header already does it.
- **Nothing a CONSUMER configures can annotate protogen output.** Today every protogen user with NRT
  on gets oblivious DTOs, and setting `<Nullable>enable</Nullable>` in their own project changes
  nothing. Only protogen emitting `#nullable enable` will. That is what makes the codegen item worth
  doing on its own merits rather than as NRT-rollout housekeeping.

It is also **self-checking once opted in** - a deliberately wrong annotation in an opted-in generated
file does warn - which cuts both ways: our fixtures would catch mistakes, and a wrong emission puts
warnings in the *consumer* build. The bar is "get it right in the generator".

#### What the codegen change actually has to do

**`ShouldSerializeFoo()` does NOT universally mean "Foo is non-null"**, so a blanket
`MemberNotNullWhen` would be wrong. `CSharpCodeGenerator` has four member shapes and the answer
differs per shape:

| shape | property | what `ShouldSerialize` means | annotation |
| --- | --- | --- | --- |
| **`oneof`** | `T?`; getter is `union.Is(n) ? (T)union.Object : default` | exactly "non-null" | **`[MemberNotNullWhen(true, nameof(X))]`** |
| **`trackPresence`, no default, string/bytes** | `string?`; getter returns the field | `__pbn__X != null` | **`[MemberNotNullWhen(true, nameof(X))]`** |
| **`trackPresence` with a default** (`get => __pbn__Name ?? ""`) | already non-null | "was explicitly SET" | **none** - nothing to narrow, and it would assert something the method does not mean |
| **plain `{ get; set; }`** (message members, e.g. `FileOptions Options`) | needs `?` | no `ShouldSerialize` is emitted | just the `?` |

Note the third row is most of `Descriptor.cs`. It is the same trap the AOT side already records for
`Specified`: the condition *replaces* the trivial-value guard rather than describing null.
`Reset{Name}()` has no counterpart - there is no "member is null on return" post-condition attribute.

Also note **`IsNullableType` is about `Nullable<T>` on VALUE types only**, gated on the existing
`nullablevaluetype` option. Reference nullability is a new axis and must not be conflated with it.

**Two gates and a documented assumption** (Marc, 2026-08-26). The emission decision is:

1. **language version >= C# 8** - and this one is a *veto*, because `#nullable` is itself a C# 8
   directive. Below it, emit **no directive at all**, not even `#nullable disable`: that would be a
   compile error in the consumer build, where today the down-level output is fine precisely because
   the `<auto-generated>` header needs no language support. `CSharpCodeGenerator` declares
   `CSharp6/7/7_1` "only mentioning features we use", so `CSharp8` has to be added, and the check is
   the existing `ctx.Supports(...)`;
2. **NRT on/off** - taken from the **compilation** where there is one (`ProtoFileGenerator` sees it,
   the same way `ProtoModelGenerator` probes for `UnsafeAccessorAttribute` and `CollectionsMarshal`),
   and **defaulted to true** from the CLI and the website, where there is no compilation to ask;
3. ~~**`MemberNotNullWhenAttribute` availability**~~ - **not a gate. DECIDED (Marc, 2026-08-26): emit
   assuming the attributes are there, and let callers polyfill.**

   > *"IMO we emit assuming they are there, and callers can add polyfills if needed; I think that is
   > the only sensible route; at best we would add a comment near the top."*

   I had proposed probing for it and degrading to a plain `?`. Overruled, and the simpler rule is
   better: one output shape rather than two, no framework probe in a generator that may have no
   compilation to probe, and the compiler matches these attributes **by name**, so a consumer
   polyfill genuinely works.

   **What it costs, measured rather than assumed**, because the decision should be on the record with
   its price:

   | attribute | net472 | netstandard2.0 | netstandard2.1 | net8.0 |
   | --- | :-: | :-: | :-: | :-: |
   | `NotNullWhen` | no | no | **yes** | yes |
   | `MemberNotNullWhen` | no | no | **no** | yes |

   `MemberNotNullWhen` is **.NET 5+ only - not even netstandard2.1**, which is wider than "old
   frameworks". Combined with gate 1 vetoing below C# 8, the exposed population is exactly
   {langver >= 8} INTERSECT {framework < net5.0}: net4x with a modern `LangVersion`, netstandard2.0,
   and netstandard2.1. A regenerate there is `CS0246` until they add the polyfill.

   **The real mitigation is gate 2, not the polyfill**: a down-level consumer turns NRT emission off
   and gets exactly today output. So the polyfill is only for someone who wants annotations *and* is
   pre-.NET 5 - narrow, and self-selecting. The comment Marc mentions should say that, and name both
   attributes, so the fix is obvious from the file rather than requiring a search.

Separately, and independent of codegen: the library own `TryGet`-shaped APIs want
`[NotNullWhen(true)]` on their `out` parameters when Core goes NRT. Real quality win, easy to miss.

#### Stage 4 (`protobuf-net.Core`) — re-sized (2026-08-26); DONE, merged as #1360 on 2026-12-15

**The sizing in this entry was ~4x too high, and that matters for planning.** Measured properly —
`<Nullable>enable</Nullable>` on the project, one full traversal build, deduped by
file/line/column/code across every TFM:

| project | recorded above | measured |
| --- | ---: | ---: |
| `protobuf-net.Core` | 1952 | **573** |
| `protobuf-net` | 1876 | **622** (measured with Core already annotated) |
| cascade into `protobuf-net.Reflection` (already NRT) | — | **50** |
| cascade into `protobuf-net.ServiceModel` (already NRT) | — | **5** |

The old figures were almost certainly counted once per *consuming project's* build without deduping
across those builds; the ratio matches the number of consumers. The whole remaining rollout is about
the size of the Reflection stage, not four times it.

**Gates on `nrt-core` as it stands** (2026-08-26): `dotnet build Build.csproj -c Debug` 0 errors;
`protobuf-net.Test` 1584/1583; `protobuf-net.Reflection.Test` 616/616; `BuildToolsUnitTests` 659;
`AotConformanceTests` 1842; `AotDifferential` **3134 compared, 100% match**, exit 0. So the branch is
safe to build on - it is unfinished, not broken. `AotSmoke`'s native publish has NOT been re-run
since `nrt-reflection`; do that before merging, because gap B48's measured throw-helper shape is
exactly what this work is tempted to rewrite.

**What is done on the branch** (573 -> 369, solution green):

- Core has its **own** copy of the polyfills - it cannot share Reflection's, see above - so
  BuildTools and BuildTools.Legacy each `Compile Remove` the Reflection copy or they see `CS0101`;
- `where TKey : notnull` on the MapSerializer family, **as a declared break**; see below;
- the `object userState` family; `X name = null` parameter defaults; `T value = default` on the
  generic entry points; the Deserialize `object value` / `Type type` / `TypeResolver` families; and
  the internal aux/`DynamicStub` plumbing they call into.

**What is left: 369 sites**, and the sweepable phase is over - `CS8604` is now the largest code and
is spread over **101 distinct callee/parameter pairs**. It concentrates in `Meta/TypeModel.cs` (64),
`ProtoReader.State.ReadMethods.cs` (34), `ProtoWriter.Stream.cs` (30), `Internal/DynamicStub.cs`
(25), `ProtoWriter.cs` (23) and `Internal/PrimaryTypeProvider.Primitives.cs` (21). Most of what
remains is one question asked many times - *is this reader/writer state active here?* - which is
semantic, not mechanical, and wants a fresh head rather than a bigger regex.

**Position-driven sweeps are the fast route while they last.** The compiler already knows every
site, so drive the edit from the warning coordinates rather than reading files: local declarations
(28), uninitialised fields and properties (55) and return types (55) each went in a single pass.
Two guards that a return-type sweep needs and mine lacked: **skip value types** (`IsDefined` briefly
became `bool?`) and **skip interface-bound returns** (`KeyValuePairSerializer.Read` cannot be
`KeyValuePair<,>?` and still implement `ISerializer<T>`). Both were caught by the build.

**The one it got wrong that the build could NOT catch, and the rule that comes out of it:** a method
whose only null-return sits *after a throw helper* never returns null, so making it nullable is a
false annotation that propagates to every consumer. `ProtoReader.State.ReadString` became `string?`
on exactly that basis. Fourteen members were restored, with the unreachable return asserted in
place - and that shape must NOT be "fixed" with `[DoesNotReturn]`: the note on gap B48 in
`TypeModel.cs` records that a void helper plus an explicit return **terminates in IL**, which is
what lets ILC drop the rest of the method, while `[DoesNotReturn]` is flow analysis only and
measured **12 warnings / 3.89 MB against 8 / 3.84 MB**. A `#pragma` is IL-neutral; changing the
shape is not.

The same "the impossible case should throw" reasoning covers two other assertions, both documented
where they sit: the `ISerializable` constructors in `DiscriminatedUnion.Serializable.cs` (a null
`SerializationInfo` entry means a corrupt payload) and the nullable-scalar `Write` overloads in
`PrimaryTypeProvider` (only reached when the value is present; `GetValueOrDefault()` would silently
write a zero instead).

**Three things about running this stage, each of which cost time:**

- **the warning count goes UP before it goes down, and that is correct.** Annotating a declaration
  honestly moves the work into the bodies that use it: the Deserialize parameter pass took Core from
  477 to 497. Do not read the count as progress until the declaration layers are settled;
- **an incremental build reports nothing for a project that did not recompile**, which looks exactly
  like a clean project. Measure with `--no-incremental`. This produced a "Core = 0" reading twice;
- **build the whole traversal, not just the project.** `dotnet build` on Core alone misses ApiCompat
  (it fires from `GeneratePackageOnBuild`, in Debug as well as Release) and misses the cascade into
  Reflection/ServiceModel. A narrower loop declared success while the solution had 82 errors.

**The map-key break, decided with evidence (Marc, 2026-08-26).** `where TKey : notnull` is the only
way to clear the 44 `CS8714`s in that family, and ApiCompat rejects it as **`CP0021`** (72 errors
across the TFMs). What a null map key does *today*, probed rather than assumed:

- reading can never produce one - `TypeHelper<T>.Default` is `""` for string and `0` for integrals,
  so an entry whose key field is absent deserializes to `""`;
- `Dictionary<,>` refuses one outright (`ArgumentNullException` from `Add`);
- a custom `IDictionary` that *does* hold one is accepted and written as an **absent key field**
  (`0A-02-10-07`, byte-identical to "no key"), which reads back as `""`.

So a null key is neither rejected nor preserved: it is **silently coerced**. The constraint therefore
replaces a silent data change with a compile error, for the one shape that could reach it. Taken -
*"I don't think anyone will be bitten by this"* - and recorded in
`src/protobuf-net.Core/CompatibilitySuppressions.xml`, which explains itself and warns against
regenerating it wholesale to make a build pass.

#### Stage 4, continued (2026-09-11): 372 -> 182, and what the remainder is made of

Picked up after merging current `v4` in (the branch predates the main merge, xunit/MTP, the .NET 11
SDK and B53; that merge cost **3** sites). Five techniques did most of the work, and the first three
generalise to stages 5 and 6:

- **a null guard the compiler believes.** `if (x is null) ThrowHelper.ThrowArgumentNullException(...)`
  does not establish non-nullness, it **destroys** it: testing a value for null widens it to
  maybe-null for the rest of the method, so the guard whose purpose is to prove the value is there is
  exactly what makes the compiler doubt it. `[DoesNotReturn]` is the usual answer and is closed to us
  (B48 measured it as 4 warnings and 47 KB worse), but **`[NotNull]` as a post-condition costs
  nothing** - it is flow analysis only and emits no IL. `ThrowHelper.ThrowIfNull<T>([NotNull] T?,
  string)` now carries it, with one CS8777 suppression inside that single method standing in for the
  warning at every call site. 24 guards swept across 11 files. The same tool works on a `ref`:
  `PrepareDeserialize(object?, [NotNull] ref Type?)` retired the repeat check in four Deserialize
  overloads;
- **a pooled field is not nullable, it has a null WINDOW.** `StreamProtoWriter.dest`/`ioBuffer` were
  `?` to describe the gap between `Cleanup` and the next rent, which put a null test on ~30 uses for
  a state none of them can be in. Declared non-nullable with one `null!` at the clearing site - the
  convention `ProtoReader.State.Raw.cs` already set for its leased `_buffer`. **30 sites for two
  declarations**, the best ratio found;
- **a loop that walks a chain must not walk the parameter.** `type = type.BaseType` inside three
  `DynamicStub` loops is what made each method's own argument maybe-null. The walk gets a local;
  the parameter keeps meaning what it says;
- **check whether the `?` was ever true.** `SlowGet` was declared `DynamicStub?` and returns a stub on
  every path, which was also why `Get` could not promise one. One wrong `?` cost two warnings and
  made a hot path look fallible;
- **`!` to assert an invariant the compiler cannot see is not the same as `!` to hide one it can.**
  The `ISerializer<T?>` forwarders call `.Value` deliberately - the writer only reaches them when the
  value is present, and `GetValueOrDefault()` would silently write a zero. That decision was already
  written in `PrimaryTypeProvider.Primitives.cs`; its suppression simply closed in the wrong place,
  at `char?`, leaving the identical shape warning in eleven other files.

**A real bug fell out**, in `TypeModel.Formatter`: the guard on `type` reported `nameof(model)`. It
survived the sweep precisely because the sweep only rewrote guards whose tested variable and `nameof`
agreed - a mismatch was the one thing it would not touch.

##### The blocker: `T?` on an unconstrained type parameter cannot be used yet — **cause UNKNOWN**

**`protobuf-net.BuildTools` fails CS0453 on it** - "the type 'T' must be a non-nullable value type",
i.e. `T?` is being read as `Nullable<T>` there - while `protobuf-net.Core` compiles the identical
source. It is an *error*, so it breaks that build rather than adding noise. Found by trying it on
`TypeModel.InputOutput.cs`'s three `IProtoInput<T>.Deserialize` implementations; reverted twice.

**The obvious explanation is wrong and was tested.** It is not the nullable context: BuildTools is now
`<Nullable>annotations</Nullable>` and `enable` was tried as the decisive experiment - CS0453 persists
under both. Ruled out by measurement rather than by reasoning:

| | BuildTools | Core |
| --- | --- | --- |
| csc `/nullable:` | `enable` | `enable` |
| csc `/langversion:` | `latest` | `latest` |
| `#nullable` directive in either file | none | none |
| definitions of `IProtoInput<TInput>` visible | 1 | 1 |
| `IProtoInputT.cs` excluded? | no | no |
| result | **CS0453** | compiles |

**There is a minimal repro, and it involves none of our types.** Drop this in a file and build it in
each project; it compiles in `protobuf-net.Core` and is three errors in `protobuf-net.BuildTools`:

```csharp
internal interface INrtProbe<TIn> { T Go<T>(TIn source, T? value = default); }
internal sealed class NrtProbe : INrtProbe<string>
{
    T INrtProbe<string>.Go<T>(string source, T? value) => value!;   // CS0453 + CS0539 (+CS0535)
}
```

Narrowed to this much: **`T?` on an unconstrained `T` is fine in BuildTools on an ordinary method** -
`static T? Echo<T>(T? value) => value;` compiles there - so the compilation supports the feature. It
is the **explicit interface implementation** that fails, and only in that project.

**Read errors by owning project when testing this.** Building Core builds BuildTools first (it is
Core's analyzer), so Core's build reports BuildTools' errors and looks broken when it is not; filter
on the `[...csproj]` suffix. That cost two wrong readings, including an earlier claim - now retracted
- that the nullable context was the mechanism.

That is not a detail, it is the shape of what is left. **49 of the remaining 225 sites are the
unconstrained-generic families** - `RepeatedSerializer` (+`.Immutable`), `MapSerializer`,
`TypeHelperT`, `KeyValuePairSerializer` - and they all want the same tool. **Stage 6 (BuildTools)
therefore has to come before the end of stage 4**, which inverts the sequencing below; the
`CS8632` `NoWarn` those projects carry is the same knot.

##### Two questions that are design calls, not annotations - owed to a human

- **`ISerializer<T>.Read(ref State state, T value)`.** `value` is the merge seed and is routinely
  `default`/null, so `T?` is the truthful annotation - and it is the single most common callee in
  what remains. The cost is that every implementor that declares `T value` gets **CS8767**, and the
  implementors include **every generated model**, so the warning would land in consumers' builds
  until the generator emits the matching annotation. The sequencing already defers the generator
  ("a separate later tranche, also Marc's call"), so this belongs with it rather than here;
- **`ISerializationContext.Model` is declared `TypeModel` and the implementations store a
  `TypeModel?`.** Null is genuinely reachable - the constructors take `TypeModel? model`, the null
  writer is built from one, and `ResolveSerializer` handles a null model - so either the interface
  should say `TypeModel?`, or the implementations should coalesce to `DefaultModel`, which is a
  **runtime behaviour change** rather than an annotation. Left alone deliberately; annotating the
  backing fields alone just moves the warning to the property.

##### Three more tools, added as the grind went on

- **`[return: NotNullIfNotNull(nameof(x))]`** for null-in-null-out, which is checkable and travels
  with the method instead of with one of its callers. `Intern` and `DynamicStub.GetEffectiveType`
  both had a `?` return whose only null path was unreachable for a non-null argument; the attribute
  retired a `!` at the call site *and*, for `GetEffectiveType`, the CS8777 that
  `PrepareDeserialize`'s own `[NotNull]` was failing;
- **`[NotNullWhen(true)] out T?`** for the `TryGet` shape - `ResolveUniqueEnumerableT` assigns its out
  parameter only on success, and saying so retires the re-test in every caller. The rest of Core's
  `Try*`/`Can*` methods hand back value types, where there is nothing to annotate;
- **check whether the `?` was ever true**, which keeps paying: `Singleton` was `ref T?` over `T[]`
  storage (12 sites for one line), `SlowGet` never returned null, and `GetWireType` dereferenced its
  `Type?` on the first line with no guard.

##### Where the rest sits

`Meta/TypeModel.cs` (35), `ProtoReader.State.ReadMethods.cs` (23), `Internal/DynamicStub.cs` (13),
`MapSerializer` (12), then a tail. Of the 182, **21 are the two deferred widens** and **7 are the
`Model` question**; the other ~154 are one question at a time, which is what the 2026-08-26 note
predicted.

**The CS0453 blocker turned out to be far narrower than first feared** - it hits only *explicit
interface implementations*, not `T?` generally - so the collection families were never blocked by it
at all, and most of them are now done.

**BuildTools and Legacy are in a nullable ANNOTATION context now** (`<Nullable>annotations</Nullable>`),
which retired the `CS8632` `NoWarn` both carried and revealed four latent mismatches, all fixed:
`IFileSystem.OpenText` was declared non-nullable over two implementations that return null, and
`DiagnosticPropertiesBuilder` built an `ImmutableDictionary<string, string>` where Roslyn wants
`<string, string?>`. It did **not** unblock the generic families - see above.

**One measuring trap worth adding to the list**: the traversal reports ~1,340 warnings on
`--no-incremental` and ~275 incrementally, because a project that does not recompile reports nothing.
The low number is the artefact, and it is reassuring in exactly the wrong direction.

Gates at 182: traversal 0 errors; `dotnet test Build.csproj` **5504 / 0 failed**; `AotDifferential`
3137 compared, 100% match; `AotGrpcMetadataDiff` 0 failing; `AotSmoke`, `AotNodaTimeSmoke` and
`AotGrpcSmoke` all passed; Release packing build with package validation clean.

#### Stage 4, continued (2026-12-07): 182 -> 59, and every remaining site is waiting on a decision

Picked up after merging `v4` (the 3.4.51 line, #1398), which cost **zero** sites - measured by
building Core clean on both sides of the merge. Two commits, `182 -> 104` and `104 -> 59`; the
commit messages list the shapes. Gates at 59: traversal 0 errors; `dotnet test Build.csproj` **8511
total, 0 failed** (Windows, so the net472 legs are in that number); `AotDifferential` **3141
compared, 100% match**. `AotSmoke`'s win-x64 native publish was re-run against `v4` on the same
machine before any of this: **6 IL warnings, identical text on both branches, +512 bytes** - so the
throw-helper shape B48 measured is intact.

**Measuring: count by owning project.** A Core build reports BuildTools' warnings too (BuildTools is
Core's analyzer, and compiles Reflection's sources in), so a flat count of `CS86xx` lines read 227
where Core's own was 182. Dedupe by file/line/column/code and split on the `[...csproj]` suffix.

**What the remaining sites are, by the decision each waits on** (59 when this was written; **57** once
the `IExtensible` fix below went in, which took its own 2 and added none):

| group | sites | what decides it |
| --- | ---: | --- |
| merge seeds: a `T?` seed handed to `ISerializer<T>.Read`, or to the public `ReadMessage`/`ReadWrapped`/`ReadAsRoot`/`ReadRepeated`/`WriteAny`, which forward it | 25 | the `ISerializer<T>.Read` widen above |
| `Model`: the reader declares `_model`/`Model` non-null and every `State.Create` stores a `TypeModel?`; likewise `MeasureState`, `StateContext`, the writer's `Model` getter | 20 | the `ISerializationContext.Model` question above - it is ~3x what was recorded |
| `GetSerializer<T>()` and the two members whose usual caller is a hand-written override of it (`GetSerializer<TProvider, T>()`, `SerializerCache.Get`) | 4 | the `GetSerializer<T>()` widen above |
| `Initialize(TCollection values, ...)`: called with `default` to create the collection, so its parameter is nullable in practice - but it is a protected virtual with 26 overrides, value-type ones among them | 3 | widen an extensibility point, or not |
| `TypeModel.InputOutput.cs`: the CS0453 blocker (explicit interface implementations only) | 3 | unexplained; repro above |
| `SerializeType` can answer null (`AssemblyQualifiedName` is null for a generic parameter) and `WriteString`/`GetByteCount` take a non-null string | 2 | coalesce, throw, or annotate through |

**Two of those decided the same day (Marc), and done: 57 -> 15.** The table above is kept as it was,
because it is the record of what each decision was worth; it over-counted both.

- **Merge seeds: `T?`, and "we don't care about implementors".** `ISerializer<T>.Read`'s `value` is
  the existing instance to merge into and is routinely `default`; a message serializer creates the
  instance when it is null, which is why zero bytes still materialise an object. So the *input* is
  `T?` and the *return* stays `T`. Carried through every layer that forwards the seed - `ReadMessage`,
  `ReadWrapped`, `ReadAsRoot`, `FillBuffer`, `IRepeatedSerializer.ReadRepeated`, `ReadMap`,
  `SubTypeState.Create`, `IValueChecker.IsNull`, `AppendBytes`/`AppendRawBytes`, and
  `IMemoryConverter`'s `NonNull`/`GetLength`/`Expand` (the last as `[NotNull] ref TStorage?`). The
  `Initialize` row went with it rather than separately: it is the same seed one call further down.
  A hand-written serializer declaring `T value` now sees a nullability-mismatch warning, which is
  the annotation being right. **Where a null really does come back, it is a scoped `CS8603` with
  the reason** - a null-wrapped value whose wrapper says null (`ReadWrapped`, the KVP serializer),
  `ReadFieldOne`'s `Nullable<T>` with nothing read, the base `Initialize` (a no-op; every concrete
  serializer overrides it), and the null-wrapped collection read's `needInit` branch. `Uri`'s
  empty-string-reads-as-null predates all of this and was already one.
- **`Model`: `TypeModel?`.** Asked as a question first - *don't we default it on the way in?* - and
  the answer was no: `ProtoReader.State.Create`/`ProtoWriter.State.Create` are public and store what
  they are given, and everything downstream treats null as a supported state (inbuilt serializers
  only, default `MaxDepth`/`BufferSize`/options, and its own "no model" errors). Only the three
  `ExtensibleUtil` entry points coalesce, to `DefaultModel`. Coalescing at the reader/writer instead
  would have been a behaviour change, not an annotation: to `DefaultModel`, a no-model read starts
  resolving contracts reflectively once anything has touched `RuntimeTypeModel.Default`; to
  `NullModel.Singleton`, the explicit "no model" throws stop firing. The dereferences keep their
  exceptions exactly - `InvalidOperationException` guards move the test onto the value, and the
  paths that would NRE (root fallbacks, sub-type merge) now do it through `ThrowIfNullReference`.

**What the 15 wait on:**

| group | sites | what decides it |
| --- | ---: | --- |
| a null **root value** handed to the writer (`DynamicStub` x3, `TypeModel.SerializeImpl`) | 4 | the write side's own `T value` |
| `TypeModel.InputOutput.cs`: the CS0453 blocker | 3 | unexplained; repro above |
| `SerializeType` answering null into `WriteString`/`GetByteCount` | 2 | coalesce, throw, or annotate through |
| `(T)DeserializeRootFallback(...)`: the untyped fallback answers `object?` | 2 | what a typed root read returns for "nothing" |

**`GetSerializer<T>()` taken next: 15 -> 11.** The protected virtual, its `TProvider` sibling,
`SerializerCache.Get` and the internal `GetSerializerCore` all return `ISerializer<T>?`, which is
what they always did - `this as ISerializer<T>`, `NullModel`'s `=> null`, and a provider cache whose
`InstanceField` is null for a type the provider does not serialize. Every internal caller already
coalesced (`?? NoSerializer`). Generated overrides are in `#nullable disable` output and unaffected.

**A miss worth recording: count every NRT-enabled project, not only the one being worked on.**
Making `IExtensible.GetExtensionObject` return `IExtension?` left two `CS8602`s in
protobuf-net.Reflection (`Parsers.cs`, both `GetExtensionObject(true)`), and they went unseen for two
commits because the measuring loop built Core alone. The full traversal build shows them; grep its
`CS86` lines by project after any change to a public annotation.

**A regression this branch introduced, found by reading the BuildTools count rather than skipping
it - FIXED the same day:** protogen emits, under `#nullable enable`,
`global::ProtoBuf.IExtension global::ProtoBuf.IExtensible.GetExtensionObject(bool createIfMissing) =>
global::ProtoBuf.Extensible.GetExtensionObject(ref __pbn__extensionData, createIfMissing);` - and stage
4 made that static honestly `IExtension?`. So **every protogen-generated extensible message reports
CS8603 in the consumer's build**: all 34 of `Descriptor.cs`'s warnings and 8 of `CustomOptions.cs`'s.
Neither is released (protogen's NRT emission is on `v4` only). The interface's own doc says it
returns null when there is no extension object, so the fix is in three places at once:
`IExtensible`/`ITypedExtensible.GetExtensionObject` -> `IExtension?` (implementers returning non-null
stay warning-free), the C# emitter writing `IExtension?`, and regenerating the checked-in output.

Done in exactly those three places. `Descriptor.cs` was regenerated by the `google/README.md` procedure
and its diff is the 34 method lines and nothing else; `CustomOptions.cs` is hand-maintained (its own
header says so), and the four expectations compared verbatim by their tests - `Issue647`, the two
`Issue855` files, and the template in `WrappersProto.ProtoToCode.cs` - took the same one-token edit;
those tests passing is what proves the edit matches the generator (the wrappers one failed 26 times
until it did). BuildTools' count went 45 -> 3 (the 3 are `ProtoModelGenerator`'s own and
predate this). Core's four callers already null-checked, or in one case threw
`NullReferenceException` from the dereference, which `ThrowIfNullReference` keeps.

**Why nothing caught it, and what does now:** no test compiled protogen output with warnings
visible - the schema tests compile through CodeDom, and the expectation tests compare text.
`ProtoGeneratorTests.ExtensibleOutputHasNoNullableWarnings` compiles a generated extensible message
in a nullable-enabled project (the build-time generator annotates only for one) and asserts no
`CS86xx`. Proven able to fail: with the emitter's `?` removed it reports exactly `CS8603`.

VB is untouched - no NRT, and the emitter's VB half says `As Global.ProtoBuf.IExtension`, which an
annotated interface does not disturb.

**Two things found in passing, deliberately not fixed here:**

- `BufferExtension.EndAppend` builds `new ArraySegment<byte>(existing, _buffer.Offset, oldEnd +
  segment.Count)`, and `oldEnd` already includes `_buffer.Offset` - so the count is too large whenever
  the offset is non-zero. Harmless while `TryGetBuffer` hands back origin-0 buffers; pre-existing;
- `AotRefGen` output depends on the **configuration** it is run in. `GetInbuiltSerializer` has a
  `#if DEBUG` signature with no optional parameters, so a Debug run (the default for `dotnet run`)
  decompiles call sites with `DataFormat.Default` spelled out, where the checked-in references were
  generated against Release. Re-running it today rewrites 71 references on `v4` exactly as on this
  branch; this explains one of the three diff shapes, not all of them.

**Tools that kept paying, beyond the five recorded on 2026-09-11:**

- **move the test onto the thing being dereferenced.** `ArraySegment.Array` is null exactly when the
  segment is empty, so `Count != 0 && Array is { } a` says what `Count != 0` meant, in a form the
  compiler follows - no `!`, no pragma, no behaviour change;
- **"every caller passes `this`" is a declaration, not a coincidence** - `TryDeepClone`,
  `DoCheckLists`, `DeserializeItemsIterator`: annotate the parameter non-null and the doubt goes away
  everywhere inside;
- **follow a nullable serializer to the bottom of its chain.** The item/key/value serializers through
  the null-wrapped helpers and `WriteMessage` were declared non-null at every intermediate layer and
  resolved with `??=` only at the last; one `?` per layer is the truth;
- **a null-guarded dead branch is a finding.** `TryDeserializeList` built a list instance mid-loop on
  a condition that could never hold; picking the target once, before the loop, removed both the
  branch and the warning.

#### Stage 4, finished (2026-12-15): 11 -> 0

Picked up after merging current `v4` (the GHSA-89pw-vwfh-4v8r schema-parser fix, from `main`), which
cost **zero** sites. The last four groups, each decided by Marc the same day:

- **A null root value into the writer: the write side takes `T?` too.** `SerializeRoot`,
  `WriteAsRoot` and `WriteAny` take `T? value`, and so do `WriteWrapped` and `WriteMessage(int, ...)`,
  which receive the same value - all five already skip a null with
  `TypeHelper<T>.CanBeNull && ValueChecker.IsNull(value)`. That test is a JIT constant on the hot
  path, so it is **not** reshaped: a scoped `CS8604` sits under each one instead, saying the test
  above is what excludes null. `TypeModel.SerializeImpl` gets the same. Widening a public parameter
  costs callers nothing.
- **`SerializeType` returns `string`, and throws where it used to answer null.** Null comes only from
  `Type.AssemblyQualifiedName`, i.e. a generic parameter or something constructed over one - not from
  a `DynamicTypeFormatting` handler, whose null or empty answer falls through to the default. Before,
  the two paths disagreed: writing passed the null to `WriteString`, which wrote `""` silently (and
  `""` cannot be resolved on the way back in), while measuring threw `ArgumentNullException` from
  `GetByteCount`. Both now throw `InvalidOperationException` naming the type. This is a behaviour
  change, deliberately; `TypeSerializedHow` pins both paths. `string.IsNullOrEmpty` in the same method
  became `is { Length: > 0 }`, since the old TFMs' BCL carries no `[NotNullWhen]` on it.
- **`(T)DeserializeRootFallback(...)`: a documented pragma.** Probed rather than assumed: with
  `RuntimeTypeModel` and an empty payload, the only root types that reach the untyped fallback *and*
  come back null are `Nullable<contract struct>` - where null is the right answer and the cast is
  fine. A reference `T` could get null only from a hand-written `TypeModel` breaking its own
  contract, and whether a reference `T` is nullable is compile-time only, so there is nothing to test.
  Returning `T?` from the public `Deserialize<T>` instead would warn at every caller.
- **The CS0453 "blocker" was a missed signature, and is not a mystery any more.** The three explicit
  `IProtoInput<Stream / ArraySegment<byte> / byte[]>.Deserialize<T>` implementations still declared
  `T value` after the interface became `T? value`. In an explicit implementation (or override) of an
  unconstrained generic, `T?` means `Nullable<T>` unless the method says `where T : default` - that
  is the C# 9 rule, and it is the CS0453. With `where T : default` it compiles in Core *and* in
  BuildTools (which compiles Core's sources in), on every TFM.

**Gates at 0** (Windows, so the net472 legs are in the numbers): traversal 0 errors, and `CS86` by
project is Core 0, protobuf-net 0, Reflection 0 - the remaining lines are the pre-existing harness
and `ProtoModelGenerator` ones. `protobuf-net.BuildTools.Legacy` builds. `dotnet test Build.csproj`
**8544 total, 0 failed, 26 skipped**. `AotDifferential` **3141 compared, 100% match**.

#### Sequencing

1. ~~pilot on a small library~~ — **done**, ServiceModel;
2. ~~commit the `RS0036`-driven baseline transform into the repo~~ — **done**, `tools/annotate-public-api.py`;
3. ~~`protobuf-net.Reflection`~~ — **done 2026-08-26**, together with 5 and 6 for this library, since
   the three turned out to be one job rather than three (see below);
4. `protobuf-net.Core` (1952) — note `protobuf-net.BuildTools` **compiles Core's sources in**, so it
   moves at the same time whether or not that is wanted. It also already carries a `NoWarn` for
   `CS8632` to tolerate Reflection's annotations; that `NoWarn` is what stage 4 removes;
5. `protobuf-net` (1876);
6. ~~then the generated code~~ — **done for the C# generator**, which is what Reflection needed. VB is
   deliberately excluded: **VB has no NRT**, so `VBCodeGenerator`'s own C# source is annotated but it
   emits nothing (Marc, 2026-08-26). The AOT/`TypeModel` generator is a separate later tranche, also
   Marc's call.

Each stage lands green and reviewable; a single 5,000-site diff would not be.

#### The Reflection stage, and why it could not be done in the order above (2026-08-26)

**"Reflection can be NRT-enabled with zero codegen work" is true of the CODE and false of the
BASELINE**, and only measuring showed it. The hand-written half is 236 sites and settles cleanly with
the generated files left oblivious — but `PublicAPI.Shipped.txt` is dominated by generated descriptor
members, so adding `#nullable enable` to it produced **406 `RS0036` + 848 `RS0041`**, and **212 of the
406 could not be annotated at all**: they name members of `Descriptor.cs`, which is oblivious by
virtue of its `<auto-generated>` header. Recording those as oblivious (`~` prefix) and rewriting them
later would have been two passes over ~1,000 lines to reach the same place.

So the order for a library that *contains* protogen output is: hand-written code, then teach the
generator, then regenerate, then record the baseline. Done that way, `RS0041` goes to **zero** and
`tools/annotate-public-api.py` settles the remaining 326 signatures in **one pass**.

**Three things the bootstrap forced that the design above did not predict:**

- **`[AllowNull]` is required, and was not in the plan.** The table further up has a row saying a
  `trackPresence`-with-default member needs *no* attribute, because `ShouldSerializeX()` there means
  "was explicitly SET" rather than "non-null". That is right about `MemberNotNullWhen` and incomplete
  about the property: `get => __pbn__X ?? ""` cannot return null, but assigning null is exactly how
  the member is UNSET, so the accessors genuinely disagree and a property has one type for both.
  `[AllowNull]` is the only way to say it. Without it, nine sites in `Parsers.cs` alone warn — and
  every consumer clearing such a member would warn too, which would read as our bug;
- **a polyfill must live in the assembly that USES it.** The attributes were first put in
  protobuf-net.Core and shared by `[InternalsVisibleTo]`. That compiles, and the Reflection project's
  own tests pass — and it **fails at runtime**: Reflection has no net8.0 target, so a net8.0 app loads
  its *netstandard2.0* build against Core's *net8.0* build, where the polyfill is compiled out. Every
  attribute usage baked into Reflection then names a type that does not exist, and the first thing to
  reflect over those members throws `TypeLoadException: Could not load type
  'System.Diagnostics.CodeAnalysis.MemberNotNullWhenAttribute' from assembly 'protobuf-net.Core'` —
  from `RuntimeTypeModel.FindOrAddAuto`, i.e. a consumer's first serialize. They live in
  `protobuf-net.Reflection/Internal/NullableAttributes.cs` now, and the file says why at length.
  **This is a trap for stage 4 as well**: Core will want its own copy, and BuildTools/Legacy compile
  both projects' sources, so one of the two must be `Compile Remove`d there or it is `CS0101`;
- **the compiler does not verify `[MemberNotNullWhen]` on the shape we emit.** Probed both ways: a
  literal `return true;` gets `CS8775`, an expression body returning a computed bool gets nothing. So
  `=> __pbn__pick.Is(11)` is silent in a consumer's build. That is what makes the attribute worth
  emitting rather than noisy — and it also means the claim has to be true **by construction**, since
  nothing will catch it if it is not. It was not, in one case: see the `DiscriminatedUnionObject`
  entry below.

**Related Core fix, found by asking whether the annotation was honest.**
`DiscriminatedUnion32Object`/`64Object`/`128Object` all construct as
`: this(value is not null ? discriminator : 0)`, so assigning null to a `oneof` member deselects it.
**`DiscriminatedUnionObject` — the one the generator picks when every member of the oneof is a
reference type — did not**, so `X = null` left `ShouldSerializeX()` answering true with `X` null, and
the emitted `[MemberNotNullWhen]` would have been a lie for exactly those oneofs. Aligned with its
three siblings; `DiscriminatedUnionNullTests` pins all four and was verified to fail without the fix.

**Also settled here:** the CodeDom-based codegen tests, the wrappers expectations and the
`Issue647`/`Issue855` expectation files all move with the emission; they are the only in-repo
consumers of protogen output that assert on its text.

**One option named and NOT recommended as a destination:** `<Nullable>annotations</Nullable>` gets
consumers the annotations without flow analysis, for a fraction of the work — but nothing then checks
the annotations are correct, so wrong ones ship silently. Acceptable as a per-project staging post.

### B52. The ApiCompat / package-validation gate may not actually run - **CLOSED 2026-08-26: it runs, and it fails the build. The earlier negative was a measurement artefact**

Found while checking something else (whether NRT annotations trip package validation, gap B51), and
split out because it is not an NRT question and nobody looking for "is our public-API gate working"
would find it filed under one.

`src/Directory.Build.props` describes the gate plainly:

> ApiCompat, as built into the SDK: at pack time it downloads this version of the package from
> nuget.org and diffs the surface, so a removed member or a narrowed signature fails the build
> (CP0001/CP0002/CP0003) instead of shipping.

**It does.** Re-run on 2026-08-26 the way this file insists on - by making the gate fail, not by
observing it pass. `ProtoBuf.ServiceModel.ProtoEndpointBehavior` made `internal`, then
`dotnet build src/protobuf-net.ServiceModel -c Release`:

```
error CP0001: Type 'ProtoBuf.ServiceModel.ProtoEndpointBehavior' exists on
  [Baseline] lib/net462/protobuf-net.ServiceModel.dll but not on lib/net462/protobuf-net.ServiceModel.dll
error CP0001: ... the same for lib/net8.0 ...
error : API breaking changes found. If those are intentional, the APICompat suppression file can be
  updated by rebuilding with '/p:ApiCompatGenerateSuppressionFile=true'
    5 Error(s)
```

Reverted, rebuilt, `0 Warning(s) 0 Error(s)` - **and the validation task confirmed to have run on
that clean build**, not merely to have been silent (`-v:d`, one
`Using "Microsoft.DotNet.ApiCompat.Task.ValidatePackageTask" task`). A green gate that did not run
is exactly the thing this entry existed to catch, so it is checked in both directions.

#### The two reasons the first attempt saw nothing, because both will catch the next person

**1. `dotnet pack` never reaches the gate on this repo.** `RunPackageValidation` is
`AfterTargets="Pack"`, and `notes/aot/findings.md` already records that `dotnet pack` here *skips
the build entirely* and dies with **NU5026** (an interaction with `GeneratePackageOnBuild=True`).
So Pack fails before the hook fires, and no `CP` diagnostic can appear however broken the surface
is. **`dotnet build -c Release` is the command** - it builds, packs as a side effect, and validates.
Not `dotnet pack`, and the traversal/`Packing=true` shape was a red herring: nothing about the gate
is traversal-specific.

**2. `NuGetPackageRoot` on this machine is `C:\Code\NugetPackageCache`, not `~/.nuget/packages`.**
The earlier check looked in the default location, found no `protobuf-net.servicemodel`, and read
that as "the baseline was never fetched". All ten 3.4.0 baselines are in the real cache -
`protobuf-net`, `.core`, `.reflection`, `.servicemodel`, `.nodatime`, `.aspnetcore`, `.hybridcache`,
`.fsharp`, `protogen`. Ask MSBuild rather than assuming the path:
`dotnet msbuild <proj> -getProperty:NuGetPackageRoot`.

For the record, the wiring is worth knowing since neither half is guessable from the props file:
the baseline arrives as a **`PackageDownload`** item that `Microsoft.NET.ApiCompat.targets` adds at
*evaluation* time (so `dotnet restore` fetches it), and `RunPackageValidation` then looks for the
`.nupkg` at a computed path under `NuGetPackageRoot` - there is no download inside the target.
Confirm both with `-getItem:PackageDownload`.

**A third trap that did not bite here but will:** the target is incremental against
`obj/<config>/Microsoft.NET.ApiCompat.ValidatePackage.semaphore`, with the built dll as its input.
So a build that recompiles nothing validates nothing, silently. That is the same shape as the
`--no-build` trap in the handover, and the same answer: touch a source file if you need the gate to
speak.

#### What this settles for B51

**Nullability annotations do NOT trip ApiCompat.** `protobuf-net.ServiceModel` is fully NRT-annotated
since the pilot and its 3.4.0 baseline is oblivious; the clean run above validated that pair and
reported nothing. That was the question B51 could not answer while the gate's own status was unknown,
and it is the reassuring answer: the several thousand annotations coming to Core, `protobuf-net` and
Reflection are invisible to package validation, so a real break in the same diff will not be lost in
noise.


### B53. ~~Seven `SchemaSourcedModelEndToEndTests` fail on Linux~~ — **FIXED 2026-09-11, in the generator**

**Found 2026-09-11**, while re-running the battery after merging `main` into `v4`. Confirmed
**pre-existing on a clean `origin/v4`** in a separate worktree *before* concluding anything, because
a red gate arriving alongside a merge reads as merge damage and this one is not.

```
Failed SchemaSourcedModelEndToEndTests.APathSelectsTheIntendedSchema  (x4)
Failed SchemaSourcedModelEndToEndTests.NoArgumentMeansEverySchema
Failed SchemaSourcedModelEndToEndTests.NoArgumentSkipsSchemasExcludedFromOutput
Failed SchemaSourcedModelEndToEndTests.OneProjectSchemaDtosAndModelAllCompile
```

**The cause is one line of platform assumption, and both halves of it are ours.** The fixture hard-codes
Windows paths — deliberately, and the comment says why:

```csharp
// additional files carry FULL paths in a real build, which is exactly why a bare leaf can
// be ambiguous; using relative paths here would let the leaf match one of them exactly and
// quietly test the wrong thing
private const string ShopPath = @"C:\proj\shop.proto";
```

`ProtoFileGenerator` takes the leaf with `Path.GetFileName`, which on Linux does **not** treat `\` as
a separator — so the whole string survives as the "file name" and reaches `AddSource` as a hintName
containing a `:`:

```
warning CS8785: Generator 'ProtoFileGenerator' failed to generate source. Exception was of type
'ArgumentException' with message 'The hintName 'C:\proj\shop.generated.cs' contains an invalid
character ':' at position 1.'
```

The generator then reports `PBN3022` ("the schema could not be added") for the same reason, so the two
visible symptoms are one cause.

**Fixed in the generator, with the fixture left alone** — and what settled it was finding that this
codebase had *already* decided the question one layer over. `SchemaTextFileSystem.Normalize` folds
`\` to `/` before matching one path against another, and `SchemaFileMatcher` does the same and says
why in its own remarks: *"`/` and `\` are the same separator and must not be [distinguishable]"*. So
treating the two as equivalent is the existing policy; the leaf/directory split was simply the one
place that still deferred to `System.IO.Path` and therefore to the host.

`SchemaFileMatcher.GetFileName`/`GetDirectoryName` split on both separators regardless of platform,
and the two call sites use them: `ProtoFileGenerator` (which is where the hint name is derived) and
`ProtoModelGenerator.Schemas.TryParse`. Both carry a comment saying *not* `System.IO.Path` and why,
because the next person's instinct will be to "tidy" it back.

**The fixture is right and stays as it is.** Its comment explains that additional files carry full
paths in a real build, which is exactly what makes a bare leaf ambiguous; relative paths would let
the leaf match exactly and quietly test the wrong thing. A generator that produces an invalid hint
name from a path a consumer legitimately wrote is our defect, whichever separator it used.

Result: `BuildToolsUnitTests` reads **662/662** on Linux, and the whole traversal is **5504 tests, 0
failed** — the first fully green `dotnet test` on this machine.

**It was invisible until now because the battery is normally run on Windows.** That is the wider
point worth keeping: this repo's gates are Windows-shaped (`AotRefGen` is net472, CI is
windows-latest), and most of the actual work now happens on Linux. A gate that cannot be read on the
machine doing the work is a gate that stops being run — which is the real reason this was worth
fixing rather than tolerating.


### B54. ~~xunit.v3 4.0 is a *migration*, not a bump~~ — **DONE 2026-09-11 (#1348), on the .NET 11 SDK**

**Done 2026-09-11**, as #1348 on `main` and merged here. Kept in full rather than trimmed to a
one-liner, because the route taken was chosen against two alternatives and the reasons are the part
worth having. What shipped: xunit.v3 4.0, the `global.json` runner opt-in, the move to the .NET 11
SDK, `<OutputType>Exe</OutputType>` on three projects, and the removal of three VSTest-era packages.
The CI test command did **not** change.

Two tails worth knowing. `release.yml` has its own `setup-dotnet` and was missed (#1349) — it runs
`dotnet test` and would have failed at *publish* time, the worst moment to find out. And the first
CI run surfaced `Issue713`, a test that had been PEVerify-ing the dll a *different* test writes and
so silently depended on execution order; the migration did not break it, it stopped hiding it.

**What blocks a straight bump.** `xunit.v3` 4.0.0 brings Microsoft.Testing.Platform 2.x, and MTP 2.x
**drops the VSTest bridge on the .NET 10 SDK**. Every `dotnet test` fails identically, before running
anything:

```
Microsoft.Testing.Platform.MSBuild.targets(320,5): error : Testing with VSTest target is no longer
supported by Microsoft.Testing.Platform on .NET 10 SDK and later.
```

That is the whole of the difficulty, and it is a host-integration change rather than an API break —
**not one test source file needs touching.**

**The opt-in is in `global.json`, not `dotnet.config`** — which cost a wrong turn, since the error's
own link points at the `dotnet.config` form. Read the condition in the targets file (it computes
`_SupportsGlobalJsonTestRunner` from `NETCoreSdkVersion`) rather than the docs:

```json
{ "sdk": { ... }, "test": { "runner": "Microsoft.Testing.Platform" } }
```

With that in place **the whole solution passes**: 5573 tests, 5542 passed, 24 skipped, and the only
failures are B53's seven. Every test project moved without a source change, `protobuf-net.FSharp.Test`
included.

**This is a known SDK gap with a known fix, and that reframes the whole decision** —
**[dotnet/sdk#51316](https://github.com/dotnet/sdk/issues/51316)**, *"`dotnet test` support for
traversal projects in .NET 10"*, opened 2025-10-16 and **closed completed 2026-07-22** by
[dotnet/sdk#55297](https://github.com/dotnet/sdk/pull/55297), which special-cases the `IsTraversal`
property and expands a traversal project into its `ProjectReference`s. Read the issue before doing
anything here; two things in it matter to us:

- **the fix is milestoned `11.0-rc1`** and was backported only to `release/11.0.1xx-preview7`. There
  is **no .NET 10 backport**, and CI is on the 10.0.3xx band. So on that SDK the gap is permanent;
- the root cause is structural rather than an oversight, which is why no Traversal-side fix exists:
  MTP test apps are launched as child processes with no MSBuild target driving them, while a
  traversal project works *only* by forwarding known targets to its references. The thread records
  an attempt to fix it in `Microsoft.Build.Traversal` and why it cannot be — the only universally
  available target is `VSTest`, which MTP projects do not define.

#### The fix DOES work — but only once `IsTraversal` is set, and ours never was

Verified against **SDK 11.0.100-rc.1** in a throwaway worktree (Marc had it installed; `global.json`
pins 10.x with `allowPrerelease: false`, which is why `dotnet --version` reads 10.0.302 despite it).

The first run on SDK 11 **still said "No test projects were found"** — identical to SDK 10, which
reads exactly like the fix never shipped. It had; the trap is one line in the Traversal SDK:

```xml
<!-- Microsoft.Build.Traversal 2.0.19, Sdk.props -->
<TraversalProjectNames Condition=" '$(TraversalProjectNames)' == '' ">dirs.proj</TraversalProjectNames>
<IsTraversal Condition=" '$(IsTraversal)' == '' And $(TraversalProjectNames.IndexOf($(MSBuildProjectFile), ...)) >= 0 ">true</IsTraversal>
```

`IsTraversal` is set **only for a file literally named `dirs.proj`**, and ours is `Build.csproj` — so
the property is empty, and the SDK-11 fix, which keys on it, never fires. **The symptom of "not
arranged for" and "not fixed" is the same message**, which is the thing to remember here.

`<IsTraversal>true</IsTraversal>` is now in `Build.csproj` with a comment saying why. It is **inert on
SDK 10** — nothing in Traversal 2.0.19 reads the property back, and a full Debug build is
byte-for-byte the same 275 warnings / 0 errors — so it costs nothing today and the whole problem
disappears when CI's SDK moves to 11. With it set, on SDK 11:

```
$ dotnet test Build.csproj --no-build --framework net8.0
  total: 5504   failed: 7 (B53)   succeeded: 5473   skipped: 24
```

— the **unchanged CI command**, discovering exactly the traversal's set: eight test projects, with
`BuildToolsSmokeTests` and `VBTest` correctly absent, which is the semantics the container-swap
options could not preserve. (`--framework net8.0` is a Linux necessity, not part of the answer: SDK 11
removed the mono launch target, so a net472 leg is `NETSDK1243` off Windows.)

**So there are two routes, and which one applies is decided by the SDK, not by us:**

| | |
| --- | --- |
| **SDK 10** (CI today) | `dotnet build Build.csproj -t:Test -p:SkipNonexistentTargets=True` |
| **SDK 11** | `dotnet test Build.csproj --no-build` — unchanged, now that `IsTraversal` is set |

#### The SDK 10 route: `-t:Test`

Probed
rather than taken from the thread:

```sh
dotnet build Build.csproj -t:Test --no-restore -p:SkipNonexistentTargets=True
```

MTP's own targets define a `Test` target (`Microsoft.Testing.Platform.MSBuild.CustomTestTarget.targets`),
the traversal forwards it like any other, and `SkipNonexistentTargets` absorbs the ~22 non-test
projects that have no such target — without it they are 44 `MSB4057`s. It **fails the build when
tests fail**, which is the property the gate needs. Measured on Linux: 4 errors, of which 3 are the
net472 legs failing *"Full path tool calculation failed. Runner 'mono'"* — a platform artefact that
cannot arise on windows-latest — and the fourth is B53's genuine failure. So on CI this is expected
to be clean.

Two things to check when it is actually done, neither blocking: whether `-t:Test` honours the
already-built state the way `dotnet test --no-build` does (the step order in the workflow assumes
it), and that the output is readable — it reports a failure as an error line pointing at a
`TestResults/*.log` rather than as `dotnet test`'s summary table.

**A second `.slnx` in place of `Build.csproj` was considered and does not work** (Marc asked; probed
2026-09-11). SLNX has no wildcard support — a `<Project Path="src/*/*.csproj" />` does not expand, it
takes MSBuild down with an `MSB4014` and a stack trace out of `SolutionProjectGenerator`. So the
replacement would be a hand-maintained list of ~40 projects, and it would cost two properties the
traversal is relied on for:

- **auto-globbing.** `AGENTS.md` states the value explicitly: a new project under `src/` is picked up
  by CI for free. A solution has to be edited, and the failure mode is silent — a new project simply
  never gets built or tested;
- **the `Packing=true` subset.** `Build.csproj`'s second `ItemGroup` is conditional, so the same file
  serves both "everything" and "just the shipping projects"; CI's pack step depends on it. Two
  solutions would be needed, and they would drift.

Worth knowing anyway: the existing `protobuf-net.slnx` is **already** out of step with the traversal
in both directions — it is missing the ten `Aot*`/bench projects, and it carries `VBTest.vbproj` and
`BuildToolsSmokeTests`, which the traversal excludes. That is a live argument for the globbing rather
than against it.

**Two pieces of hygiene that fall out either way**, worth doing with it rather than after: under MTP,
`xunit.runner.visualstudio` (the VSTest adapter), `Microsoft.NET.Test.Sdk` and `coverlet.collector`
(a VSTest data collector) are all dead weight — nine projects reference the first two. Coverage under
MTP is `Microsoft.Testing.Extensions.CodeCoverage`; nothing in CI collects coverage today, so that is
a removal rather than a replacement.

**One trap met on the way, and it will be met again.** `dotnet restore Build.csproj` does not restore
`BuildToolsSmokeTests` (the traversal excludes it), so its `project.assets.json` goes stale and
`IsTestingPlatformApplication` evaluates **empty** — which the new `dotnet test` reports as *"the
following test projects are using VSTest test runner"*, i.e. a message about the wrong thing entirely.
A per-project `dotnet restore` fixed it. Suspect a stale restore before believing any MTP
runner-mismatch message.


### B55. `protobuf-net.FSharp.Test` and `VBTest` are not in CI — **won't do** (Marc, 2026-09-11)

`Build.csproj` globs **`src\*\*.csproj`**, so an `.fsproj` or a `.vbproj` is invisible to it. Two
projects sit outside every gate as a result, and always have:

| | |
| --- | --- |
| `src/protobuf-net.FSharp.Test/protobuf-net.FSharp.Test.fsproj` | 6 tests. They **pass** — run directly, 6/6, measured 2026-09-11 — but nothing runs them |
| `src/VBTest/VBTest.vbproj` | `IsTestProject=false`: a **compile-only** smoke over generated VB (`Descriptor.vb`, `Everything.vb`), so what is unchecked is whether protogen's VB output still compiles |

Found while reconciling the run list during the xunit migration (B54), which is worth noting in
itself: the count of test *projects* in the output is a thing nobody reads, so this survived every
CI change until a migration forced someone to enumerate them.

**Accepted rather than fixed**, and the mitigating fact is that the *shipped* F# artefact is covered:
`protobuf-net.FSharp.csproj` is named explicitly in `Build.csproj`'s first `ItemGroup`, so it is
built, packed and package-validated on every run. What is missing is its test project, not the
library. `VBTest` ships nothing at all.

The change would be one line — glob `*.fsproj`/`*.vbproj` too — but it newly admits two projects to
every CI run, which is a different thing from a one-line diff: `VBTest` is `netstandard2.0` at
`LangVersion 14` and has never been built by anything automated, so "add it and see" is a fair
description of the risk. If it is ever done, do the two separately.


### B56. Two dependabot asks closed themselves undecided — **won't do** (Marc, 2026-09-11)

When #1347 merged, dependabot closed **#1342** and **#1343** on its own with *"Looks like X is no
longer updatable, so this is no longer needed"* — an inference from the manifest having changed
under it, not from either ask being satisfied. Neither was overtaken. Recorded here because a PR
that closes itself leaves nothing behind, and dependabot will raise both again.

Both are major bumps arriving awkwardly, which is the reason for declining them:

- **#1343 — `System.ServiceModel.Primitives` `[8.1.2]` → `[10.0.652802]`.** Not an API question. WCF
  Client majors track .NET **LTS majors** rather than semver, so v8 *is* the net8.0 package and v10
  *is* the net10.0 one; each ships only its own TFM's asset plus a netstandard2.0 stub with no usable
  surface. Point net8.0 at v10 and it restores happily, then fails to compile against
  `System.ServiceModel.Description`/`.Dispatcher` — which reads as "the types were deleted" and is
  really "you were handed the stub". v4 answers it by **multi-targeting** (#1341,
  `net462;net8.0;net10.0`, with net8.0 held at `[8.1.2]` by `VersionOverride`), which is a design
  change rather than a bump. `main` stays on 8.1.2.
- **#1342 — `System.Collections.Immutable` 6.0.0 → 10.0.11 in `protobuf-net.BuildTools`.** The 6.0.0
  is **transitive**, not declared: verified from `project.assets.json`, it is
  `Microsoft.CodeAnalysis.Common/4.3.1` that asks for it — i.e. it is a property of the Roslyn
  baseline this file elsewhere forbids revving speculatively. Dependabot's proposed fix is to *add*
  an explicit `PackageReference` to force it up, and that is the awkward part: this is an
  **analyzer**, loaded into the compiler's own load context alongside whatever
  `System.Collections.Immutable` the host already has. Forcing a newer one there is the class of
  change that works locally and breaks in someone's IDE, and it buys nothing — nothing in BuildTools
  needs an API added after 6.0.0.

The general rule these two illustrate, worth more than either: **a transitive version is usually a
fact about a pinned dependency, not a thing to override.** The lever is the pin, and here the pin is
deliberate.
