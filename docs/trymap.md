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
| `Code` | `mapping.rejected` — FusionMapper rejected the value or pair (e.g. invalid enum string, unsupported mapping). `mapping.failed` — user code threw (e.g. constructor validation). |
| `PropertyPath` | `(root)` for object-level failures, or a collection element index such as `[3]` when an element mapping failed. |
| `Exception` | The original exception, preserved for logging. |

```csharp
logger.LogWarning(result.Error.Exception,
    "Mapping failed at {Path} ({Code})", result.Error.PropertyPath, result.Error.Code);
```

## Semantics

- Same conventions and null handling as `Map` — a `null` source yields `Success(default)`.
- The success path allocates only the destination (verified by allocation gates and the AOT smoke).
- Collection element failures are wrapped with an indexed path; the original exception is the
  `InnerException`.
- Not supported inside expression trees ([FMAP002](diagnostics.md#fmap002--unsupported-call-inside-an-expression-tree)) —
  use `Project().To<T>()` for queries.

## When to prefer TryMap over Map

- Mapping API requests into domain objects whose constructors enforce invariants.
- Batch pipelines where one bad element should not abort the run (inspect `Error.PropertyPath`).
- Anywhere you would otherwise wrap `Map` in `try/catch`.
