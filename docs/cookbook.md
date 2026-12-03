# Cookbook

## CQRS: Command → Domain

Map an API command straight into a domain object whose constructor enforces invariants. `TryMap`
turns validation failures into a result instead of an exception:

```csharp
public sealed record SignUpCommand(string Email, string DisplayName);

public sealed class User
{
    public User(string email, string displayName)
    {
        if (!email.Contains('@')) throw new ArgumentException("Invalid email.", nameof(email));
        Email = email;
        DisplayName = displayName;
    }

    public string Email { get; }
    public string DisplayName { get; }
}

public static class SignUpHandler
{
    public static Result Handle(SignUpCommand command)
    {
        var result = command.TryMap().To<User>();
        if (!result.IsSuccess)
        {
            return Result.BadRequest(result.Error.PropertyPath, result.Error.Exception.Message);
        }

        repository.Add(result.Value!);
        return Result.Ok();
    }
}
```

No mapping profile, no DI registration — the generator wires the call site at compile time.

## EF Core: entity → DTO projection

```csharp
var users = dbContext.Users
    .Where(u => u.IsActive)
    .Project().To<UserDto>()
    .ToList();
```

Only the mapped columns are selected; flattening (`CustomerAddressCity`) and aggregates
(`OrdersCount`) translate to SQL.

## Updating a tracked entity

Map an incoming DTO onto an existing instance — collections are mutated in place, preserving
references EF Core is tracking:

```csharp
dto.Map().To(existingEntity);
dbContext.SaveChanges();
```

`init`-only members are left untouched; settable members and collections are updated.

## Batch pipeline with per-element errors

```csharp
foreach (var row in rows)
{
    var result = row.TryMap().To<ImportRecord>();
    if (!result.IsSuccess)
    {
        logger.LogWarning("Row skipped at {Path}: {Message}",
            result.Error.PropertyPath, result.Error.Exception.Message);
        continue;
    }

    Process(result.Value!);
}
```
