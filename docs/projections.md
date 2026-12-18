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

## Relational regression tests

Run `dotnet test --project tests/FusionMapper.EFCore.Tests -c Release` with the .NET 11 SDK.
The suite uses SQLite in memory by default. Set `FUSIONMAPPER_TEST_POSTGRES` to a PostgreSQL
test database connection string to exercise Npgsql. Each PostgreSQL test creates a unique
schema inside a transaction that rolls back on disposal. The test user needs permission to create
schemas. Run with `--output Detailed` to inspect the SQL sent to the database.

The suite checks server-side filtering and ordering on positional records, optional navigations,
aggregates, nested lists and inline mappings. It also checks that unused columns stay out of
the result and that each projection executes in one command.

## NativeAOT with EF Core

Starting with FusionMapper 1.3, the [SQLite example](../samples/FusionMapper.EFCore.AotSmoke/Program.cs)
uses the same query syntax as a JIT application. EF Core query precompilation is
[experimental](https://learn.microsoft.com/en-us/ef/core/performance/nativeaot-and-precompiled-queries).
The tested combination uses the .NET 11 SDK, EF Core 11.0.1 and SQLite.

```csharp
using var db = new Store();
var rows = db.Orders.Project().To<Receipt>().Where(x => x.Amount > 3).ToList();
var payments = db.Orders.Where(x => x.Id == 2).Project().To<Payment>().ToList();
```

Reference FusionMapper directly in the application. Install the provider and matching
`Microsoft.EntityFrameworkCore.Design` and `Microsoft.EntityFrameworkCore.Tasks` packages.
Enable the following settings in the [application project](../samples/FusionMapper.EFCore.AotSmoke/FusionMapper.EFCore.AotSmoke.csproj).

```xml
<PropertyGroup>
  <PublishAot>true</PublishAot>
  <FusionMapperPrecompileQueries>true</FusionMapperPrecompileQueries>
  <InterceptorsNamespaces>$(InterceptorsNamespaces);Microsoft.EntityFrameworkCore.GeneratedInterceptors</InterceptorsNamespaces>
</PropertyGroup>
```

The opt-in build step replaces direct FusionMapper projection chains with inline LINQ
`Select` expressions in copies under `obj/FusionMapperQueries`. EF Tasks and the compiler
read the same copies. Original files stay untouched. The setting applies to the whole
project, so keep `System.Linq` in scope. Use concrete source and result types, keep the
query in one expression and avoid runtime composition. EF still needs to discover the
context and translate the resulting expression. For member initializers, preserve the
properties used by expression metadata as shown in the sample.

Publish for the host RID and run the native executable. Use `win-x64` and the `.exe`
suffix on Windows or `linux-arm64` on ARM64 Linux.

```sh
dotnet publish samples/FusionMapper.EFCore.AotSmoke -c Release -r linux-x64 -o artifacts/ef-native
./artifacts/ef-native/FusionMapper.EFCore.AotSmoke
```

The native test uses a table missing an unused entity column. Loading the entire
entity would fail. It checks a member initializer, a positional record and a subsequent
`TryMap`. The sample allows EF package warnings IL2104 and IL3053 and the optional
SQLite extension loader warning IL3002. Other native compiler warnings remain fatal.
