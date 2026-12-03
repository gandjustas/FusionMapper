# Mapping conventions

FusionMapper is zero-configuration: members are matched by name at compile time. There is no
`MapFrom`/`Ignore`/`ConvertUsing` fluent API — the conventions below are the contract.

## Member matching

Properties and fields are matched by:

1. **Exact name** — `Name` → `Name`.
2. **Case-insensitive** — `nAmE` → `Name`.
3. **Leading underscores** — `_name` → `Name`.
4. **Flattening** — concatenated nested paths: `Customer.Address.City` → `CustomerAddressCity`.

Exact matches win over case-insensitive ones. Target members with no match keep their default values
and produce [FMAP005](diagnostics.md#fmap005--unmapped-target-members); mark intentionally unmapped
members with `[FusionMapperIgnore]`.

## Nullability

NRT annotations are analyzed at compile time:

- Nullable intermediates in flattened paths get safe null checks.
- `null` source → `null`/default target for reference and nullable targets.
- Nullable → non-nullable assignment fails fast instead of silently producing `null`.

## Constructors

The best constructor is selected automatically (most mapped parameters wins). `required` and `init`
members are supported; unfillable ones produce [FMAP009](diagnostics.md#fmap009--no-suitable-constructor--required-members).

## Conversions

- Implicit and explicit casts.
- enum ↔ string, enum ↔ int.
- `Nullable<T>` wrapping/unwrapping.

## Collections

Arrays, `List<T>`, `IEnumerable<T>`/`IList<T>`/`IReadOnlyList<T>`/`ICollection<T>`, and custom
collections (via `IEnumerable<T>` constructor, `AddRange`, or `Add`). The generator picks the cheapest
materialization at compile time:

- Same-type elements → bulk copy / constructor injection.
- Element conversion → pre-sized loops (`MapList`/`MapCollection`), no LINQ iterators on the hot path.
- Collection expressions for array spreads.

Mapping into an existing object **clears and refills** the collection in place, preserving the
reference. Element failures are wrapped with an indexed path (`[3]`) — see [TryMap](trymap.md).

## Aggregates

By target naming convention: `Count`, `Any`, `All`, `Sum`, `Average`, `Max`, `Min`, `First`, `Last`,
`FirstOrDefault`, `LastOrDefault`.

```csharp
public class OrderDto
{
    public int LinesCount { get; set; }                  // Lines.Count()
    public bool LinesIsActiveAny { get; set; }           // Lines.Any(x => x.IsActive)
    public decimal LinesAmountSum { get; set; }          // Lines.Sum(x => x.Amount)
    public string? LinesNameFirstOrDefault { get; set; } // Lines.Select(x => x.Name).FirstOrDefault()
}
```

## Mapping into an existing object

```csharp
source.Map().To(existingDto);
```

Settable members are assigned; nested objects and collections are mutated in place. `init`-only
members are left untouched. Returns the same target instance.

## Not supported (by design)

Manual configuration, cyclic/recursive graphs, runtime polymorphism, anonymous types.
