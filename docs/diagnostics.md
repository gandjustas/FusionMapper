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

## FMAP001 — incompatible types

```csharp
var n = "42".Map().To<int>();   // FMAP001: string → int has no supported conversion
```

**Fix:** map between compatible types, or convert explicitly before mapping. Supported conversions:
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

**Fix (pick one):**

```csharp
// 1. Rename the member to match the source (exact, case-insensitive, or flattened path).
// 2. Mark it intentionally unmapped:
[FusionMapperIgnore]
public string Nickname { get; set; }
```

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
concatenation). FusionMapper does not support manual `MapFrom` configuration by design.

## FMAP007 — recursive mapping

```csharp
public class Node { public Node Child { get; set; } }
public class NodeDto { public NodeDto Child { get; set; } }

var dto = node.Map().To<NodeDto>();   // FMAP007
```

**Fix:** cyclic/recursive graphs are not supported by design. Break the cycle in the DTO (flatten the
child to an id or a depth-limited projection), or map the graph manually.

## FMAP008 — collection cannot be materialized

```csharp
public sealed class Bag : IEnumerable<int>
{
    // no IEnumerable<int> constructor, no Add, no AddRange
}

var bag = list.Map().To<Bag>();   // FMAP008
```

**Fix:** give the target collection an `IEnumerable<T>` constructor, `Add`, or `AddRange`; or map to
`List<T>`/`T[]`/a collection interface instead.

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
