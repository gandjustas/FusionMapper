using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using FusionMapper;
using FusionMapper.EFCore.AotSmoke;
using Microsoft.EntityFrameworkCore;

CheckProjections();
Console.WriteLine($"NativeAOT + EF Core projection and TryMap OK ({System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture})");

[DynamicDependency(DynamicallyAccessedMemberTypes.PublicProperties, typeof(Receipt))]
[UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "The generated member initializer calls Expression.Bind on Receipt setters. Both accessors are rooted above.")]
static void CheckProjections()
{
    using var db = new Store();
    db.Database.OpenConnection();
    // Deliberately omit Order.Secret: selecting the whole entity must fail this test.
    db.Database.ExecuteSqlRaw("""
        CREATE TABLE Orders (Id INTEGER PRIMARY KEY, Amount INTEGER NOT NULL);
        INSERT INTO Orders VALUES (1, 7), (2, 2);
        """);
    var rows = db.Orders.Project().To<Receipt>().Where(x => x.Amount > 3).ToList();
    if (rows.Count != 1 || rows[0].Id != 1 || rows[0].Amount != 7 || RuntimeFeature.IsDynamicCodeSupported)
    {
        throw new InvalidOperationException("Unexpected NativeAOT projection.");
    }

    var result = rows[0].TryMap().To<Payment>();
    if (!result.IsSuccess || result.Value is not { Id: 1, Amount: 7 })
    {
        throw new InvalidOperationException("Mapping the materialized row failed.");
    }

    var payments = db.Orders.Where(x => x.Id == 2).Project().To<Payment>().ToList();
    if (payments.Count != 1 || payments[0] != new Payment(2, 2))
    {
        throw new InvalidOperationException("Constructor projection failed.");
    }
}

namespace FusionMapper.EFCore.AotSmoke
{
    public sealed class Store : DbContext
    {
        [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "EF Tasks generates the Store model and both SQLite queries at publish time.")]
        [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "The smoke test executes only the compiled model and precompiled queries.")]
        public Store() { }

        public DbSet<Order> Orders => Set<Order>();

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseSqlite("Data Source=:memory:");
    }

    public sealed class Order
    {
        public int Id { get; set; }
        public int Amount { get; set; }
        public string? Secret { get; set; }
    }

    public sealed class Receipt
    {
        public int Id { get; set; }
        public int Amount { get; set; }
    }

    public sealed record Payment(int Id, int Amount);
}
