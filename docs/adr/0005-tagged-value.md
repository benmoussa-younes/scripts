# ADR 0005 — tagged value representation

Status: **accepted** (2026-12-07, owner decision)
Scope: `Scripts.Runtime` value representation; touches `Values.cs`, the
interpreter, the standard library, JSON and records.
Related: `PERF-0.6.0-INTERPRETER.md` §3–§4, cards P2 and P3.

## Context

`Value` is an abstract class. Every integer outside the small cache
(`-128..255`) is a fresh heap object: a 16-byte object header plus an 8-byte
payload, reached through an 8-byte pointer. A 100k-iteration loop allocates
200,000 `IntegerValue` objects (Callgrind count).

The measured cost on that loop:

| cost | share |
|---|---:|
| `memset` zeroing each new object | 5–16% |
| write barrier `RhpAssignRefESI` | 3–7% |
| allocation `RhpNewFast` | 3.3% |
| `IntegerValue.From` | 4.8% |
| GC (mark/relocate/plan) in collection workloads | up to 15% |
| virtual dispatch `RhpInterfaceDispatch1` | 4–11% |

Perl is also a tree-walker and is 2.8× faster on compute; it keeps scalars
unboxed on its op stack. The P3 spike showed that moving the operator switch
does not help (the 66% indirect-mispredict figure was a Valgrind artifact), so
the remaining win is the value representation itself.

## Decision (proposed)

Replace the abstract class with a **24-byte `readonly struct Value`**:

```csharp
public readonly struct Value
{
    private readonly object? reference; // string, bytes, list, map, result, record, path, json
    private readonly long number;       // integer, float bits, boolean, unit
    private readonly ValueKind kind;    // byte tag; default(Value) is Invalid
}
```

- Primitives (`Integer`, `Float`, `Boolean`, `Unit`) carry `number` and a null
  `reference`; no allocation.
- Heap kinds carry `reference` and a `kind`; the existing payload classes
  (`StringValue`, `ListValue`, `MapValue`, `ResultValue`, `RecordValue`,
  `PathValue`, `BytesValue`, `JsonValue`, …) stay as the payload.
- `Value` keeps structural `Equals`/`GetHashCode`; containers delegate to the
  payload, primitives compare `number`.
- `DeepCopy` returns `this` for primitives and delegates for references.
- `default(Value)` is `ValueKind.Invalid`; no path may construct or consume it.

### Why 24 bytes and not 16

A 16-byte layout needs the tag to share a word with the payload. A `long`
uses all 64 bits, and pointer tagging is invisible to the GC, so the honest
inline-tag layout is 24 bytes (8 reference + 8 payload + 1 tag, padded).
The cost is ABI: a 24-byte struct is passed in memory on x64, so `Evaluate`
returns through a hidden buffer. The prototype gate below decides whether the
allocation win outweighs that. If it does not, the fallback is a 16-byte
tag-singleton layout (every primitive holds a reference to a static tag
object), measured in the same prototype.

### What does **not** disappear

`Value` contains a GC reference, so `Binding.Value = value` still emits a write
barrier even for an integer. The win is allocation, indirection and memory
footprint, not the barrier. The ADR does not claim the barrier goes away.

Memory: a `list<integer>` element becomes 24 bytes inline instead of an 8-byte
pointer plus a 24-byte object (32 bytes effective), so ~25% less and one less
indirection. Lists of larger payloads are unchanged (24 bytes + the object).

## Consequences

- `IntegerValue.From` and its cache are retired; all integers are inline.
- `StringValue` keeps its append buffer behind the reference; `?`, `match`,
  `ok`/`error` and records keep their payload classes.
- Public surface: `Value` is `public` today; its shape changes. Scripts is an
  application, not a consumed library, so this is internal churn, but tests
  that construct `Value` subclasses must move to factory methods.
- Hot evaluator signatures should take `in Value` where the profiler shows a
  copy; the prototype measures this rather than assuming it.
- The AOT size may grow (struct copies, more code paths); keep it within 5%.

## Prototype gate (before the full migration)

A throwaway branch converts the interpreter and the standard library to the
struct and runs the 17-workload matrix on 4 CPUs:

- **Accept** if `while_sum`, `fibonacci`, `list_append` and `string_map` are
  ≥ 15% faster and no workload regresses by more than 2%.
- **Accept the 16-byte tag-singleton alternative** only if it beats the
  24-byte layout on the same matrix.
- **Reject** and archive the ADR if the gain is below 10%; keep P1/P4 and stop
  chasing the value model.
- Corpus, value-semantics, JSON, crypto and process suites must stay green;
  `scripts describe` output byte-identical.

The prototype is one signed commit on `work/tagged-value`, reviewed at its
head; it does not merge unless the gate passes.

## Alternatives considered

- **Extend the integer cache** to `-4096..4095`: cheap, but counters exceed it
  immediately; no measurable win on the benchmarks.
- **Pool `IntegerValue`**: lifetime and aliasing complexity for no memory win.
- **NaN-boxing**: cannot represent the full 64-bit integer range.
- **Keep classes, rewrite dispatch** (P3): spiked, neutral to worse.
- **16-byte tag-singleton**: passes in registers, but every primitive carries
  a reference and the kind needs a dereference; prototype only if the 24-byte
  ABI cost dominates.

## Migration outline (if accepted)

1. Add `ValueKind` and the struct; move the payload classes under it.
2. Convert `Values.cs`; replace `is IntegerValue` patterns with `kind` checks.
3. Convert the interpreter hot paths (`Evaluate`, `ArithmeticOperations`,
   `ValueComparison`, `Binding`, `Scope`).
4. Convert the standard library and JSON/records; run the corpus after each
   step, not at the end.
5. Re-run the matrix, the heavy suite and the gate; update
   `PERF-0.6.0-INTERPRETER.md` with the final numbers.
