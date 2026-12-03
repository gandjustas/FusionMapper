# Queryable projections

`Project().To<T>()` maps an `IQueryable<T>` at the expression-tree level, so EF Core translates the
mapping to SQL — only the mapped columns are selected.

```csharp
var dtos = dbContext.Users
    .Project().To<UserDto>()
    .Where(d => d.IsActive)
    .ToList();
```

## How it works

- The generator emits an `Expression<Func<TSource, TTarget>>` per projected pair and registers it at
  startup via `ModuleInitializer` (with `UnsafeAccessor` on .NET 9+).
- Inside query expressions, `x.Map().To<T>()` is rewritten to the same projection expression.
- No runtime reflection on the interceptor path; the expression is interpreted by the query provider.

## Rules

- Only creation mapping translates to SQL. `Map().To(existing)` and `TryMap().To<T>()` inside an
  expression tree produce [FMAP002](diagnostics.md#fmap002--unsupported-call-inside-an-expression-tree).
- Flattening, nullability guards, and aggregates work in projections as in object mapping.
- Recursive graphs are rejected at compile time ([FMAP007](diagnostics.md#fmap007--recursive-mapping)).
- [User-defined conversions](mapping.md#user-defined-conversions) and
  [dictionaries](mapping.md#dictionaries) cannot be translated to SQL and are rejected at compile
  time ([FMAP001](diagnostics.md#fmap001--incompatible-types)).

## EF Core notes

- The projection is a plain `Select` expression — compatible with EF Core 8+ and providers that
  translate member-init expressions.
- Collection projections follow the same conventions; navigation collections are translated by the
  provider.
