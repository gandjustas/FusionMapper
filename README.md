# FusionMapper
<!-- Begin exclude from NuGet readme. -->
<p align="center">
<a href="https://www.nuget.org/packages/FusionMapper"><img src="https://img.shields.io/nuget/v/FusionMapper.svg?label=NuGet&color=informational" alt="NuGet"></a>
<img src="https://img.shields.io/badge/.NET-8%20%7C%209%20%7C%2010%20%7C%2011-512BD4" alt=".NET">
<img src="https://img.shields.io/badge/C%23-12%20%7C%2013%20%7C%2014%20%7C%2015-239120" alt="C#">
</p>
<!-- End exclude from NuGet readme. -->

Zero-configuration, high-performance object mapper for .NET. Convention-based like AutoMapper, with compile-time code generation via Source Generators and C# Interceptors — no runtime reflection on the interceptor path.

**New in 1.3** — use `db.Orders.Project().To<Receipt>().ToList()` directly in an
EF Core 11 NativeAOT application. Enable `FusionMapperPrecompileQueries` in the application
project and configure EF query precompilation as shown in the
[NativeAOT guide](docs/projections.md#nativeaot-with-ef-core). Normal JIT applications
need no extra build settings.

## Installation

```bash
dotnet add package FusionMapper
```

Requires **.NET 8+** and **C# 12+**. On .NET 9+ calls are rewritten by interceptors; on .NET 8 (or when interceptors are disabled) generated mappers are pre-registered at startup, and only mappings the generator could not produce fall back to a runtime expression builder.

## Usage

```csharp
// Map to a new object
var dto = source.Map().To<UserDto>();

// Map to an existing object (collections are mutated in-place, preserving references)
source.Map().To(existingDto);

// Project IQueryable (EF Core) — translated to SQL via expression trees
var dtos = dbContext.Users.Project().To<UserDto>().ToList();
```

## Fallible mapping

`TryMap` returns a `MappingResult<T>` instead of throwing — useful when target constructors validate input (value objects) or conversions can fail at runtime:

```csharp
MappingResult<User> result = request.TryMap().To<User>();
if (!result.IsSuccess)
{
    // result.Error.Code:         "mapping.rejected" — FusionMapper rejected the value or pair
    //                            "mapping.failed"   — user code threw (e.g. constructor validation)
    // result.Error.PropertyPath: full path, e.g. "Customer.Address.City", "Items[3].Color",
    //                            "Items[bad].City" — or "(root)" if the destination ctor threw
    // result.Error.Exception:    the original exception
    logger.LogWarning(result.Error.Exception, "Mapping failed at {Path}", result.Error.PropertyPath);
}
```

`TryMap` follows the same conventions as `Map` and allocates only the destination on the success path —
full path attribution adds no per-call allocations. Paths are identical in the interceptor path and the
.NET 8 / interceptors-off runtime fallback. It is not supported inside expression trees — use
`Project().To<T>()` for queries.

## What is mapped

- **Properties & fields** — by name: exact, case-insensitive, or ignoring leading underscores.
- **Flattening** — nested paths by concatenated names: `Customer.Address.City` → `CustomerAddressCity`.
- **Nullability** — NRT annotations are analyzed at compile time; safe null checks are generated for nullable intermediates, and nullable → non-nullable assignments fail fast instead of silently producing `null`.
- **Constructors** — the best constructor is selected automatically; `required` and `init` members are supported.
- **Conversions** — implicit/explicit casts, enum ↔ string/int, `Nullable<T>` wrapping/unwrapping.
- **Collections** — arrays, `List<T>`, `IEnumerable<T>`/`IList<T>`/`IReadOnlyList<T>`/`ICollection<T>`, and custom collections (via `IEnumerable<T>` constructor, `AddRange`, or `Add`). The generator picks the cheapest materialization at compile time (collection expressions, `ToArray`/`ToList`, constructor injection). Mapping into an existing object clears and refills the collection instead of replacing the reference.
- **Dictionaries** — `Dictionary<K,V>`, `IDictionary<K,V>`, `IReadOnlyDictionary<K,V>` and custom dictionaries with a parameterless constructor and `Add(key, value)`. Keys and values are mapped with the same conventions; existing dictionaries are cleared and refilled in place.
- **Aggregates** — by target naming convention: `Count`, `Any`, `All`, `Sum`, `Average`, `Max`, `Min`, `First`, `Last`, `FirstOrDefault`, `LastOrDefault`.

## Escape hatches

Conventions cover most pairs; two opt-in attributes handle the rest — no fluent configuration, everything stays compile-time:

```csharp
public class UserDto
{
    [FusionMapperProperty("Customer.Address.City")]   // explicit source path (rename / nested path)
    public string? City { get; set; }
}

public static class Conversions
{
    [FusionMapperConversion]                          // user-defined conversion for decimal → Money
    public static Money Map(decimal amount) => new Money(amount);
}
```

`[FusionMapperProperty]` also applies to constructor parameters (positional records); an unresolvable
path is a compile-time error (FMAP011). `[FusionMapperConversion]` methods are called as-is wherever
the pair appears — members, collection elements, dictionary keys/values — and break recursive cycles.

```csharp
public class OrderDto
{
    public int LinesCount { get; set; }                  // Lines.Count()
    public bool LinesIsActiveAny { get; set; }           // Lines.Any(x => x.IsActive)
    public decimal LinesAmountSum { get; set; }          // Lines.Sum(x => x.Amount)
    public string? LinesNameFirstOrDefault { get; set; } // Lines.Select(x => x.Name).FirstOrDefault()
}
```

**Not supported (by design):** fluent runtime configuration (profiles, `CreateMap`), cyclic/recursive graphs without a `[FusionMapperConversion]` to break the cycle, runtime polymorphism, anonymous types.

## Diagnostics

Mappings are validated at compile time:

| Code | Severity | Meaning |
| :--- | :--- | :--- |
| **FMAP001** | Error¹ / Warning¹ | Cannot generate mapping: incompatible types. |
| **FMAP002** | Error¹ / Warning¹ | Unsupported call inside an expression tree: `Map().To(existing)` or `TryMap().To<T>()`. |
| **FMAP003** | Warning | Anonymous source/target type. |
| **FMAP004** | Warning | Cannot resolve backing field for the `UnsafeAccessor` fast path; a fallback is used. |
| **FMAP005** | Warning | Target members have no matching source members and will keep their default values. |
| **FMAP006** | Error¹ / Warning¹ | None of the source members could be matched to the target. |
| **FMAP007** | Error¹ / Warning¹ | Recursive/cyclic mapping detected. |
| **FMAP008** | Error¹ / Warning¹ | Target collection cannot be materialized (no suitable constructor, `Add` or `AddRange`). |
| **FMAP009** | Error¹ / Warning¹ | No suitable constructor, or `required`/`init` members cannot be filled. |
| **FMAP010** | Error¹ / Warning¹ | Mapping into an existing instance is not supported (no writable members). |
| **FMAP011** | Error¹ / Warning¹ | `[FusionMapperProperty]` source path cannot be resolved. |
| **FMAP012** | Warning | `[FusionMapperConversion]` method is ignored: invalid signature. |
| **FMAP013** | Warning | Duplicate `[FusionMapperConversion]` methods for the same pair. |

Messages are actionable: FMAP011 names the failing path segment and suggests the closest member,
FMAP005 names the closest source member per unmapped target member, FMAP007 prints the cycle.

The package also ships IDE code fixes: map unmapped members via `[FusionMapperProperty]` with
type-checked suggested paths or mark them with `[FusionMapperIgnore]` (FMAP005), correct a mistyped
`[FusionMapperProperty]` path (FMAP011), scaffold a `[FusionMapperConversion]` method for pairs
the conventions cannot handle (FMAP001/006/007, and FMAP011 when the path resolves but the types do
not map), and repair an invalid conversion signature (FMAP012: make the method `static`/`internal`).

For CI audit, `<FusionMapperEmitMappingReport>true</FusionMapperEmitMappingReport>` emits a manifest
of every generated pair with a per-member mapping table and every type with unmapped members.
`<FusionMapperMappingReportFormat>` picks the format: `comment` (default, comment-only generated
file), `json` or `markdown` (a real file in the build output, diffable between commits).

See [docs/diagnostics.md](docs/diagnostics.md) for fix-it examples per code.

¹ **Error** when the interceptor path owns the call (.NET 9+); **warning** with the runtime fallback (.NET 8 or `EnableFusionMapperInterceptor=false`) — the call compiles and fails fast at runtime with `MappingException`.

FMAP005 is resolved by renaming members, marking intentionally unmapped members with `[FusionMapperIgnore]`, or suppressed per project:

```xml
<PropertyGroup>
  <FusionMapperSuppressUnmappedWarnings>true</FusionMapperSuppressUnmappedWarnings>
</PropertyGroup>
```

The opposite switch, `<FusionMapperTreatUnmappedAsError>true</FusionMapperTreatUnmappedAsError>`,
escalates FMAP005 to an error for codebases where unmapped members must fail the build.

## Generated code

For `source.Map().To<UserDto>()` the generator emits a static, aggressively inlined mapper and — on .NET 9+ — an interceptor that rewrites the call site:

```csharp
public static UserDto Map__User__To__UserDto(User source)
{
    if (source == null) return default;
    return new UserDto { Name = source.Name, Age = source.Age };
}
```

For `IQueryable` projections an expression-tree mapper is registered at startup via `ModuleInitializer` (with `UnsafeAccessor` on .NET 9+). To disable interceptors explicitly:

```xml
<PropertyGroup>
  <EnableFusionMapperInterceptor>false</EnableFusionMapperInterceptor>
</PropertyGroup>
```

In runtime-fallback mode, `<FusionMapperValidateAtStartup>true</FusionMapperValidateAtStartup>`
compiles every pair the generator could not produce at startup and fails with one aggregated error
instead of on the first call in production.

## Migrating from AutoMapper

[FusionMapper.Migration](https://www.nuget.org/packages/FusionMapper.Migration) is a .NET tool that migrates AutoMapper 13+ codebases: it resolves the fluent API by symbol (version-independent), extracts mapping pairs, generates `[FusionMapperConversion]` methods and rewrites call sites — dry-run unified diff by default, optional build verification, opt-in EF projection migration:

```bash
dotnet tool install -g FusionMapper.Migration
fusion-migrate analyze MySolution.slnx
fusion-migrate migrate --diff            # dry-run
fusion-migrate migrate --apply --verify
```

See the [tool documentation](https://github.com/gandjustas/FusionMapper/blob/main/tools/FusionMapper.Migration/README.md).

## Examples

[CleanArchitecture](https://github.com/gandjustas/FusionMapper/tree/main/examples/CleanArchitecture) — AutoMapper 16 → FusionMapper migration of Jason Taylor's Clean Architecture template: DI registration and 3 profiles deleted, EF `ProjectTo` → `Project().To<>()`.

## Documentation

- [Mapping conventions](docs/mapping.md) — member matching, flattening, nullability, constructors, collections, aggregates.
- [Fallible mapping (TryMap)](docs/trymap.md) — `MappingResult<T>` and structured `MappingError`.
- [Queryable projections](docs/projections.md) — EF Core `Project().To<T>()`.
- [Diagnostics](docs/diagnostics.md) — every FMAP code with fix-it examples.
- [Performance](docs/performance.md) — allocation budgets, NativeAOT smoke, benchmarks.
- [Testing](docs/testing.md) — unit-testing mappings, allocation gates and coverage checks ([FusionMapper.Testing](https://www.nuget.org/packages/FusionMapper.Testing)).
- [Cookbook](docs/cookbook.md) — CQRS, EF Core, tracked-entity updates, batch pipelines.

## License

[MIT](LICENSE.txt)
