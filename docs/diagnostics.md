# Diagnostics

FusionMapper validates mappings at compile time. Generation-failure codes are **errors** when the
interceptor path owns the call (.NET 9+ with interceptors enabled) and **warnings** in runtime-fallback
mode (.NET 8 or `EnableFusionMapperInterceptor=false`); in fallback mode the call compiles and fails
fast at runtime with `MappingException`.

| Code | Severity | Meaning |
| :--- | :--- | :--- |
| FMAP001 | Error / Warning | Cannot generate mapping: incompatible types. |
| FMAP002 | Error / Warning | Unsupported call inside an expression tree. |
| FMAP003 | Warning | Anonymous source/target type. |
| FMAP004 | Warning | Cannot resolve backing field for the `UnsafeAccessor` fast path. |
| FMAP005 | Warning | Target members have no matching source members. |
| FMAP006 | Error / Warning | None of the source members could be matched to the target. |
| FMAP007 | Error / Warning | Recursive/cyclic mapping detected. |
| FMAP008 | Error / Warning | Target collection cannot be materialized. |
| FMAP009 | Error / Warning | No suitable constructor, or `required`/`init` members cannot be filled. |
| FMAP010 | Error / Warning | Mapping into an existing instance is not supported. |
| FMAP011 | Error / Warning | `[FusionMapperProperty]` source path cannot be resolved. |

## FMAP001 — incompatible types

```csharp
var n = "42".Map().To<int>();   // FMAP001: string → int has no supported conversion
```

**Fix:** map between compatible types, convert explicitly before mapping, or provide a
[user-defined conversion](mapping.md#user-defined-conversions). Built-in conversions:
implicit/explicit casts, enum ↔ string/int, `Nullable<T>` wrapping/unwrapping.

## FMAP002 — unsupported call inside an expression tree

```csharp
// FMAP002: mutation cannot translate to SQL
query.Select(x => x.Map().To(existing));

// FMAP002: TryMap cannot translate to SQL
query.Select(x => x.TryMap().To<Dto>().Value);
```

**Fix:** use `Project().To<T>()` for queries, or `Map().To<T>()` (creation) inside the expression:

```csharp
query.Project().To<Dto>();
```

## FMAP003 — anonymous type

```csharp
var anon = new { Id = 1 };
var dto = anon.Map().To<Dto>();   // FMAP003
```

**Fix:** use a named type (record, class, struct). Anonymous types have no stable compile-time identity
for the generator.

## FMAP004 — backing field not resolved

The `UnsafeAccessor` fast path could not resolve the backing field of `FusionSource<T>` /
`FusionProjection<T>` / `FusionTrySource<T>`; a fallback field name is used. This is informational —
mapping still works. If it appears after upgrading FusionMapper, report it.

## FMAP005 — unmapped target members

```csharp
public class UserDto
{
    public string Name { get; set; }
    public string Nickname { get; set; }   // FMAP005: no matching source member
}
```

The message names the closest source member when one is near (`Nickname (closest: Nicknam)`), so a
typo is visible without opening the source type. Long lists are capped at 10 entries with
`… and N more`; the fix still covers every member.

**Fix (pick one):**

```csharp
// 1. Rename the member to match the source (exact, case-insensitive, or flattened path).
// 2. Mark it intentionally unmapped:
[FusionMapperIgnore]
public string Nickname { get; set; }
```

The IDE offers **"Mark unmapped members with [FusionMapperIgnore]"** (with Fix All), which applies
option 2 to every listed member. It is purely additive — those members already kept their defaults.

```xml
<!-- 3. Suppress project-wide: -->
<PropertyGroup>
  <FusionMapperSuppressUnmappedWarnings>true</FusionMapperSuppressUnmappedWarnings>
</PropertyGroup>
```

## FMAP006 — no source members match

```csharp
public class Order { public int Id { get; set; } }
public class OrderDto { public string Reference { get; set; } }

var dto = order.Map().To<OrderDto>();   // FMAP006: nothing matches
```

**Fix:** align member names (conventions: exact, case-insensitive, leading-underscore, flattened
concatenation), point the target member at an explicit source path with
[`[FusionMapperProperty]`](mapping.md#explicit-source-paths), or accept the IDE fix that scaffolds a
[user-defined conversion](mapping.md#user-defined-conversions) for the pair.

## FMAP007 — recursive mapping

```csharp
public class Node { public Node Child { get; set; } }
public class NodeDto { public NodeDto Child { get; set; } }

var dto = node.Map().To<NodeDto>();   // FMAP007
```

The message prints the cycle (`Cycle: Node->NodeDto -> Node->NodeDto -> Node`) and points at the
conversion escape hatch.

**Fix:** break the cycle in the DTO (flatten the child to an id or a depth-limited projection), or
provide a [user-defined conversion](mapping.md#user-defined-conversions) for one of the pairs in the
cycle — the generator calls the method as-is and does not recurse into its body. The IDE offers a
fix that scaffolds exactly such a method.

## FMAP008 — collection cannot be materialized

```csharp
public sealed class Bag : IEnumerable<int>
{
    // no IEnumerable<int> constructor, no Add, no AddRange
}

var bag = list.Map().To<Bag>();   // FMAP008
```

**Fix:** give the target collection an `IEnumerable<T>` constructor, `Add`, or `AddRange`; or map to
`List<T>`/`T[]`/a collection interface instead. For dictionaries: the target needs a public
parameterless constructor and a public `Add(key, value)` (or map to `Dictionary<K,V>` /
`IDictionary<K,V>` / `IReadOnlyDictionary<K,V>`).

## FMAP009 — no suitable constructor / required members

```csharp
public class UserDto
{
    public UserDto(string name, int missing) { ... }   // 'missing' has no source match
    public string Name { get; }
}

var dto = user.Map().To<UserDto>();   // FMAP009
```

**Fix:** add a constructor whose parameters match source members, make unmatched parameters nullable,
or add settable/`required` members the mapper can fill. `required` and `init` members must be fillable
from the source.

## FMAP010 — existing target has no writable members

```csharp
public class UserDto { public string Name { get; } }   // get-only, no matching constructor

source.Map().To(existingDto);   // FMAP010
```

**Fix:** use creation mapping (`Map().To<UserDto>()`), or expose settable members on the target.

## FMAP011 — explicit source path cannot be resolved

```csharp
public class UserDto
{
    [FusionMapperProperty("Customer.Adress.City")]   // FMAP011: typo, no such path on the source
    public string? City { get; set; }
}
```

The message names the failing segment, the prefix that did resolve, and the closest available
members: `segment 'Adress' not found after 'Customer'. Did you mean: 'Address'?`. If the path resolves
but its type cannot be mapped to the member type, the message says so and points at
`[FusionMapperConversion]` instead.

**Fix:** correct the path (segments are matched exact, then case-insensitive), or remove the attribute
to fall back to name conventions. If the member is intentionally unmapped, add `[FusionMapperIgnore]`
alongside the attribute — the error is suppressed and the member keeps its default value.

The IDE offers one fix per suggested segment (`Use 'Address' instead of 'Adress'`), keeping the
resolved prefix and the tail of the path, plus `Remove [FusionMapperProperty]`.

## Code fixes

The package ships `FusionMapper.CodeFixes.dll` alongside the generator, so the IDE lightbulb offers:

| Diagnostic | Fix |
| :--- | :--- |
| FMAP005 | Mark the listed members with `[FusionMapperIgnore]` (Fix All supported) |
| FMAP011 | Replace the failing path segment with a suggested member; or remove the attribute |
| FMAP011 (path resolves, type does not map) | Scaffold a `[FusionMapperConversion]` method |
| FMAP001 / FMAP006 / FMAP007 | Scaffold a `[FusionMapperConversion]` method for the pair |

Notes and limits:

- Fixes read structured diagnostic properties, not message text, so they stay stable if wording changes.
- The target type must be declared in source. For a type from metadata there is nothing to edit and
  no fix is offered. The declaration may live in another document — the fix edits that document.
- FMAP005 covers properties and fields, including properties declared in a record body. An unmapped
  **positional record parameter** is a constructor problem and reports FMAP009, which has no fix yet.
- FMAP011 fixes work on positional record parameters too (`[property: FusionMapperProperty(...)]`).
- The conversion scaffold is a `throw new NotImplementedException()` stub in an `internal static`
  `{Target}Conversions` class next to the call site (or appended to that class if it already exists).
  It is a starting point, not a working mapping — fill in the body.
- Code fixes live in a separate assembly from the generator so the compiler never loads Workspaces
  just to run the generator. CI verifies that both assemblies are present in the packed `.nupkg`.

## Mapping report

Opt-in inventory of what the generator produced, for CI audit:

```xml
<PropertyGroup>
  <FusionMapperEmitMappingReport>true</FusionMapperEmitMappingReport>
</PropertyGroup>
```

Emits `FusionMapper.MappingReport.g.cs` next to the other generated files — a comment-only manifest
(no API surface, no runtime cost) listing every generated pair with its call kind, plus the types
that have unmapped target members:

```text
// Generated pairs: 1
//   SourceTo: global::MyApp.Order -> global::MyApp.OrderDto
//
// Types with unmapped target members (FMAP005): 1
//   global::MyApp.OrderDto: Nickname
```

Archive it as a build artifact to diff mapping coverage between commits.
