# Fallible mapping (TryMap)

`TryMap` returns a `MappingResult<T>` instead of throwing. Use it when the target constructor validates
input (value objects, smart constructors) or a conversion can fail at runtime.

```csharp
MappingResult<User> result = request.TryMap().To<User>();

if (result.IsSuccess)
{
    Use(result.Value);
}
else
{
    MappingError error = result.Error;
    // error.Code, error.PropertyPath, error.Exception
}
```

## MappingError

| Property | Meaning |
| :--- | :--- |
| `Code` | `mapping.rejected` — FusionMapper rejected the value or pair (e.g. invalid enum string, unsupported mapping). `mapping.failed` — user code threw (e.g. constructor validation, null-guard rejection). Determined by the original cause, at any depth. |
| `PropertyPath` | Full path to the failure: `Customer.Address.City`, `Items[3].Color`, `Items[bad].City`, `[0][1].City`. `(root)` when the failure is in the destination's own constructor. |
| `Exception` | The original exception, preserved for logging (path annotations are unwrapped). |

```csharp
logger.LogWarning(result.Error.Exception,
    "Mapping failed at {Path} ({Code})", result.Error.PropertyPath, result.Error.Code);
```

## PropertyPath composition

Paths are composed across the whole mapping graph — nested objects, collection elements, dictionary
keys/values, constructor parameters and `init`/`required` members:

| Failure | Path |
| :--- | :--- |
| Nested member chain | `Customer.Address.City` |
| Collection element member | `Items[3].Color` |
| Dictionary value member | `Items[bad].City` |
| Nested collections | `[0][1].City` |
| Positional record parameter | `City` |
| Destination's own constructor threw | `(root)` |

An index/key segment is appended without a separator (`Items` + `[3]` → `Items[3]`); other segments
are dot-joined. Values are hoisted before construction, so a failing constructor argument or
`init` member is attributed to its own name rather than to the parent object.

Best-effort cases: a failure inside an aggregate (`Sum`, `FirstOrDefault`, …) is attributed to the
aggregate member, not to the individual element.

## Semantics

- Same conventions and null handling as `Map` — a `null` source yields `Success(default)`.
- The success path allocates only the destination: path attribution adds no per-call allocations
  (verified by allocation gates comparing `TryMap` against `Map` for the same pair).
- `Code` and `Exception` reflect the original cause; path annotations are unwrapped. A null-guard
  rejection stays `mapping.failed` / `InvalidOperationException` at any depth.
- Exceptions thrown by [user-defined conversions](mapping.md#user-defined-conversions) surface as
  `mapping.failed`.
- The `Map` path is unchanged: it keeps the measured-fast materialization and throws the original
  exception without path annotations.
- Identical paths in both execution modes — the interceptor path and the .NET 8 / interceptors-off
  runtime fallback share the same composition rules and are covered by the same tests.
- Not supported inside expression trees ([FMAP002](diagnostics.md#fmap002--unsupported-call-inside-an-expression-tree)) —
  use `Project().To<T>()` for queries. Projections never carry path wrappers, so they stay
  translatable by EF Core.

## When to prefer TryMap over Map

- Mapping API requests into domain objects whose constructors enforce invariants.
- Batch pipelines where one bad element should not abort the run (inspect `Error.PropertyPath`).
- Anywhere you would otherwise wrap `Map` in `try/catch`.
