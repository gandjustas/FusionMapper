## Release 1.2.0

### New Rules

Rule ID | Category    | Severity | Notes
--------|-------------|----------|-------
FMAP012 | FusionMapper | Warning | Conversion method is ignored: invalid signature
FMAP013 | FusionMapper | Warning | Duplicate user-defined conversions for the same pair

## Release 1.1.0

### New Rules

Rule ID | Category    | Severity | Notes
--------|-------------|----------|-------
FMAP006 | FusionMapper | Error   | No source members match the target
FMAP007 | FusionMapper | Error   | Recursive mapping
FMAP008 | FusionMapper | Error   | Cannot materialize target collection
FMAP009 | FusionMapper | Error   | No suitable constructor or required members are not mapped
FMAP010 | FusionMapper | Error   | Mapping into an existing instance is not supported
FMAP011 | FusionMapper | Error   | Explicit source path cannot be resolved

## Release 1.0.0

### New Rules

Rule ID | Category    | Severity | Notes
--------|-------------|----------|-------
FMAP001 | FusionMapper | Error   | Cannot generate mapping
FMAP002 | FusionMapper | Error   | Unsupported mapping inside expression tree
FMAP003 | FusionMapper | Warning | Cannot generate mapper for anonymous source
FMAP004 | FusionMapper | Warning | FusionMapper cannot resolve backing field
FMAP005 | FusionMapper | Warning | Target members have no matching source members
