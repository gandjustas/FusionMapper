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

CI runs the standalone test and the [EF Core NativeAOT test](projections.md#nativeaot-with-ef-core)
on Windows x64, Linux x64 and Linux ARM64. For cross-publishing from Ubuntu x64 to Linux
ARM64 install the ARM64 compiler, binutils and target development libraries and pass
`-r linux-arm64 -p:ObjCopyName=aarch64-linux-gnu-objcopy`. Run the resulting executable
on ARM64 or under ARM64 emulation.

## Benchmarks

`benchmarks/FusionMapper.Benchmarks` (BenchmarkDotNet, `[MemoryDiagnoser]`) compares against
AutoMapper, Mapster, and Mapperly. In the cross-library comparisons the Ratio column
uses a hand-written mapping as its baseline. The mutation scenarios measure individual
operations independently.

- `SimpleMappingBenchmark` — flat creation, including a `TryMap` row.
- `CollectionMappingBenchmark` — 1000-element collection with element conversion.
- `NestedMappingBenchmark` — deep flattening.
- `UpdateInPlaceBenchmark` — mapping into an existing object (0 B expected).
- `MutationBenchmark` — updating list and dictionary members, enumerating a deferred source,
  and flattening a nullable intermediate. Setup checks the mapped values before measurement.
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

BenchmarkDotNet 0.15.8 cannot resolve the .NET 11 runtime moniker for an external build.
The net11.0 runner selects `--inProcess` automatically. Use the same toolchain explicitly
on other runtimes when comparing results. It also avoids ambiguous project discovery
when another worktree exists under the solution directory.

### 1.3.0 measurements

Selected means from a 55-case run on Windows 11 x64, Core i9-9900KF, .NET 10.0.16
Release. To reproduce, append `--inProcess --iterationCount 7 --warmupCount 5 --iterationTime 250`
to the command above.

| Operation | FusionMapper | Manual | Mapperly | Mapster | AutoMapper |
|---|---:|---:|---:|---:|---:|
| Flat object (ns) | 7.03 | 6.45 | 7.89 | 15.04 | 63.97 |
| Nested object (ns) | 9.53 | 10.09 | 9.04 | 20.15 | 65.49 |
| 1,000 elements (µs) | 9.79 | 9.88 | 9.78 | 12.03 | 13.31 |
| In-memory projection of 1,000 rows (µs) | 704.1 | 701.5 | 708.3 | 691.5 | 698.5 |

The flat and nested mappings allocated 48 B each. Updating a pre-sized list of 1,000
integers took 41.6 ns with no measured allocation after warm-up. Updating from a
deferred filter took 3.29 µs and allocated 96 B. The projection benchmark includes
LINQ-to-Objects execution. Its timing intervals overlap across all five implementations.
Use the [relational tests](projections.md) to check SQL translation separately.

## Runtime fallback

On .NET 8 (or with `EnableFusionMapperInterceptor=false`) generated mappers are pre-registered at
startup; only mappings the generator could not produce fall back to a runtime expression builder.
The fallback compiles expression trees and is not AOT-friendly — it exists for compatibility, not for
the hot path.
