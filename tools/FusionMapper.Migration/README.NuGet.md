# FusionMapper.Migration

Generalized **AutoMapper → FusionMapper** migration tool. Works on any project using
AutoMapper **13+** (13/14/15/16/17): the fluent API is resolved **by symbol from the assembly
the project references**, not by hardcoded names, so it adapts to the version in use.
Repository-specific knowledge is supplied via a JSON config (extension plugins) or inferred
by analyzing extension method bodies.

Requires the **.NET 11 runtime**. The projects being migrated can target any supported .NET
version and AutoMapper 13+.

## Install

```bash
dotnet tool install -g FusionMapper.Migration
```

## Commands

```bash
fusion-migrate analyze [solution] [-c config.json] [-o out]
fusion-migrate plan    [solution] [-c config.json] [-o out]
fusion-migrate migrate [scopeDir] [-s solution] [-c config.json] [-o out] [--apply] [--diff] [--verify]
```

- `analyze` — reports pair counts, detected AutoMapper versions and a flag histogram; writes
  `out/pairs.json`. Auto-detects the solution from the current directory when no path is given.
- `plan` — produces the migration plan: generated conversions and the projects that need the
  FusionMapper package.
- `migrate` — dry-run by default (writes a unified `.diff`); `--apply` writes the changes,
  `--verify` then builds the solution and surfaces FMAP diagnostics, `--diff` forces diff output.

After applying, add the [FusionMapper](https://www.nuget.org/packages/FusionMapper) package to the
projects listed under "Projects needing FusionMapper package", then build and test the scope.

## Configuration

```jsonc
{
  "solution": null,                       // optional; else CLI arg / auto-detect
  "scope": null,                          // optional project/dir filter for migrate
  "output": "out",
  "generatedNamespace": "FusionMapper.Migration.Generated",
  "generatedClassName": "FusionConversions",
  "conversionFileName": "FusionConversions.g.cs",
  "fusionMapperPackageVersion": "1.2.0",
  "suppressUnmappedWarnings": true,
  "extensions": [                         // repo-specific AutoMapper extension methods
    { "method": "ForAllOtherMembers", "effect": "Whitelist" },
    { "method": "IgnoreBaseFields", "effect": "IgnoreMembers",
      "members": ["Id", "CreatedBy", "CreatedDate"] }
  ]
}
```

`extensions[].method` matches a fully-qualified method name (`Namespace.Type.Method`) or a bare
method name. `effect` is one of `Flag`, `IgnoreMembers`, `Whitelist`, `NullSkipAll`, `NoOp`.
When no handler matches, the tool tries to infer the effect by analyzing the extension method
body (`ForMember…Ignore` / `ForAllOtherMembers` patterns).

`MigrateProjections` (config, default `false`) opts into rewriting convention-based mapping calls
inside expression trees (EF projections) to `Map().To<T>()`; conversion-based projections stay on
AutoMapper. Validate against the real query provider before enabling.

## Links

- [FusionMapper](https://github.com/gandjustas/FusionMapper) — the target mapper: zero-configuration,
  compile-time code generation, no runtime reflection on the interceptor path.
- [Tool documentation](https://github.com/gandjustas/FusionMapper/blob/main/tools/FusionMapper.Migration/README.md)
- [Diagnostics](https://github.com/gandjustas/FusionMapper/blob/main/docs/diagnostics.md) — every FMAP
  code with fix-it examples.

## License

[MIT](https://github.com/gandjustas/FusionMapper/blob/main/LICENSE.txt)
