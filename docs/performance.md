# Performance

FusionMapper's interceptor path emits static, aggressively inlined mappers — no runtime reflection,
no delegate dispatch, no intermediate buffers.

## Allocation budgets (CI gate)

`tests/FusionMapper.Tests/AllocationBudgetTests.cs` measures per-call allocations with
`GC.GetAllocatedBytesForCurrentThread()` and compares against a **hand-written mapping baseline
measured in the same process** — self-calibrating across TFMs and architectures, no headroom:

- Flat / nested / flattened / record creation → exactly the destination object(s).
- Flat update-in-place → **0 B**.
- Collection mapping with element conversion → exactly elements + destination collection
  (pre-sized loops, no LINQ iterators, no enumerator boxing).
- Collection update-in-place → materialize-and-refill cost, preserving the target reference.

Results are stored in a static sink so JIT/ILC escape analysis cannot eliminate the measured
allocations. Any regression fails the build.

## NativeAOT smoke

`samples/FusionMapper.AotSmoke` publishes with `PublishAot` and trim/AOT warnings as errors, then runs
the same allocation budgets **inside the native binary**. CI runs it on every push and before every
release. This proves the interceptor-owned path is AOT-clean; the runtime expression fallback is
trimmed away when unused.

## Benchmarks

`benchmarks/FusionMapper.Benchmarks` (BenchmarkDotNet, `[MemoryDiagnoser]`) compares against
AutoMapper, Mapster, and Mapperly. Every class has a **hand-written baseline** (`Baseline = true`) —
the optimal manual mapping (pre-sized loops, no LINQ iterators), so the Ratio column shows overhead
relative to hand-written code, not just to other libraries:

- `SimpleMappingBenchmark` — flat creation, including a `TryMap` row.
- `CollectionMappingBenchmark` — 1000-element collection with element conversion.
- `NestedMappingBenchmark` — deep flattening.
- `UpdateInPlaceBenchmark` — mapping into an existing object (0 B expected).
- `ProjectionBenchmark` — `IQueryable` projection vs manual `Select`.
- `UnknownSizeCollectionBenchmark` — materialization strategies for sources without a known size.
- `TryMapPathBenchmark` — `Map` vs `TryMap` on the same pairs: the cost of full `PropertyPath`
  attribution. Measured on net10 (1000 elements): allocations are **identical** (flat/nested 48 B,
  collection 56112 B, dictionary 79120 B; unknown-size 56144 B → 56136 B), time cost is ~1.5 ns flat,
  ~4 ns nested, +21–33% on collections/dictionaries. The `Map` path is not affected by the feature.

```bash
dotnet run -c Release --project benchmarks/FusionMapper.Benchmarks -f net10.0 -- --filter "*"
```

The project multi-targets `net8.0`/`net10.0`/`net11.0` — pick the TFM with `-f` to compare runtime
behavior.

## Runtime fallback

On .NET 8 (or with `EnableFusionMapperInterceptor=false`) generated mappers are pre-registered at
startup; only mappings the generator could not produce fall back to a runtime expression builder.
The fallback compiles expression trees and is not AOT-friendly — it exists for compatibility, not for
the hot path.
