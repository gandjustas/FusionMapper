# FusionMapper.Migration

Generalized AutoMapper → FusionMapper migration tool. Works on **any** project using
AutoMapper **13+** (13/14/15/16/17): the fluent API is resolved **by symbol from the
assembly the project references**, not by hardcoded names, so it adapts to the version
in use. No repository-specific knowledge lives in the engine — it is supplied via a
JSON config (extension plugins) or inferred by analyzing extension bodies.

Ships as a .NET tool on NuGet ([FusionMapper.Migration](https://www.nuget.org/packages/FusionMapper.Migration)):

```bash
dotnet tool install -g FusionMapper.Migration
```

## Stack

- .NET 11 / C# latest, Roslyn 5.12 (`Microsoft.CodeAnalysis.CSharp.Workspaces` + `Workspaces.MSBuild`)
- `Microsoft.Build.Locator` 1.11 (MSBuild discovery)
- `Spectre.Console.Cli` (CLI), `Microsoft.Extensions.Configuration` (JSON config)

## Build & run

```bash
dotnet build tools/FusionMapper.Migration
dotnet run --project tools/FusionMapper.Migration -- analyze <path-to.sln|.slnx> [-c config.json] [-o outDir]
```

`analyze` auto-detects the solution from the current directory when no path is given.
It reports pair counts, detected AutoMapper versions, and a flag histogram, and writes
`outDir/pairs.json`.

## Configuration (no hardcode)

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
      "members": ["Id", "CreatedBy", "CreatedDate", "ModifiedBy", "ModifiedDate", "DeletedBy", "DeletedDate", "Version"] }
  ]
}
```

`extensions[].method` matches a fully-qualified method name (`Namespace.Type.Method`)
or a bare method name. `effect` is one of `Flag`, `IgnoreMembers`, `Whitelist`,
`NullSkipAll`, `NoOp`. When no handler matches, the tool tries to infer the effect by
analyzing the extension method body (ForMember…Ignore / ForAllOtherMembers patterns).

## Status

- [x] Symbol-based, version-independent AutoMapper API resolution (`AutoMapperApi`)
- [x] Config-driven extraction with extension plugins + body auto-analysis (`PairExtractor`)
- [x] `analyze` / `plan` / `migrate` commands (RosGrant: 2448 pairs, AutoMapper 13 & 14; award migrate reproduces prior tool: 69 pairs, 87 calls, 14 profiles)
- [x] Reuse FusionMapper convention matching (`MemberResolution.cs` extracted from SourceGenerator, linked into tool; generator tests 44/0)
- [x] Version-independence tests (AutoMapper 13.0.1 & 17.0.0, TUnit, 2/0)

## Commands

```bash
fusion-migrate analyze [solution] [-c config.json] [-o out]
fusion-migrate plan    [solution] [-c config.json] [-o out]
fusion-migrate migrate [scopeDir] [-s solution] [-c config.json] [-o out] [--apply] [--diff] [--verify]
```

`migrate` is a dry-run without `--apply` (and writes a unified `.diff`). `--apply` writes changes;
`--verify` then builds the solution and surfaces FMAP diagnostics; `--diff` forces diff output.
After applying, add the FusionMapper package to the projects listed under "Projects needing
FusionMapper package", then build/test the scope.

`MigrateProjections` (config, default false) opts into rewriting convention-based mapping calls
inside expression trees (EF projections) to `Map().To<T>()`; conversion-based projections stay on
AutoMapper. Validate against the real query provider before enabling.

## Review improvements applied

Cross-platform paths (`PathUtil`); primary-constructor/property IMapper removal; `EditBuffer` +
phase-method decomposition; opt-in EF projection migration; `--verify`/`--diff` (DiffPlex);
symbol-based `Map` resolution (`AutoMapperApi.IsMapMethod`); config validation; engine test suite
(extractor, end-to-end migrate→build, diff). Tool tests 15/0; generator tests 44/0.

## Performance note

Measured `analyze` on RosGrant (190 projects): ~100s, dominated by MSBuild solution loading
(design-time builds), not the tool's syntax traversal. Parallelizing extraction or merging the
projection pre-pass would not address that bottleneck and risk MSBuildWorkspace thread-safety /
projection-vs-profile-deletion ordering, so those were intentionally not done. Load time is now
logged to support future, measurement-driven optimization.
