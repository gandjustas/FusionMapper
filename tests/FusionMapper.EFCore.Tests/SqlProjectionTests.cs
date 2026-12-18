using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace FusionMapper.EFCore.Tests;

public sealed class SqlProjectionTests
{
    internal sealed class Customer
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public string Secret { get; set; } = "";
    }

    internal sealed class Order
    {
        public int Id { get; set; }
        public Customer? Customer { get; set; }
        public string Secret { get; set; } = "";
        public List<Line> Lines { get; } = [];
    }

    internal sealed class Line
    {
        public int Id { get; set; }
        public int Amount { get; set; }
        public string Secret { get; set; } = "";
    }

    internal sealed class Summary
    {
        public int Id { get; set; }
        public string? CustomerName { get; set; }
        public int LinesCount { get; set; }
        public bool LinesAny { get; set; }
        public int LinesAmountSum { get; set; }
    }

    internal sealed record Header(int Id, string? CustomerName);
    internal sealed record RuntimeHeader(int Id, string? CustomerName);

    internal sealed class Details
    {
        public int Id { get; set; }
        public List<LineDto> Lines { get; set; } = [];
    }

    internal sealed class LineDto
    {
        public int Amount { get; set; }
    }

    private sealed class Store(DbContextOptions<Store> options) : DbContext(options)
    {
        public DbSet<Order> Orders => Set<Order>();
    }

    private static Store Open(List<string> commands)
    {
        var options = new DbContextOptionsBuilder<Store>();
        var connection = Environment.GetEnvironmentVariable("FUSIONMAPPER_TEST_POSTGRES");
        if (string.IsNullOrEmpty(connection))
        {
            options.UseSqlite("Data Source=:memory:");
        }
        else
        {
            options.UseNpgsql(connection);
        }

        options.LogTo(commands.Add, [RelationalEventId.CommandExecuted]);
        var db = new Store(options.Options);
        db.Database.OpenConnection();
        db.Database.BeginTransaction();
        if (db.Database.IsNpgsql())
        {
            // Keep DDL and seed data local to the current transaction.
            var schema = "fm_" + Guid.NewGuid().ToString("N");
            var setup = $"CREATE SCHEMA {schema}; SET LOCAL search_path TO {schema};";
            db.Database.ExecuteSqlRaw(setup);
        }

        db.Database.ExecuteSqlRaw(db.Database.GenerateCreateScript());
        db.Orders.AddRange(
            new Order { Id = 1, Customer = new Customer { Name = "Ada" }, Lines = { new Line { Amount = 2 }, new Line { Amount = 5 } } },
            new Order { Id = 2 });
        db.SaveChanges();
        db.ChangeTracker.Clear();
        commands.Clear();
        return db;
    }

    private static async Task CheckSql(List<string> commands, params string[] fragments)
    {
        await Assert.That(commands.Count).IsEqualTo(1);
        var sql = commands.Single();
        Console.WriteLine(sql);
        await Assert.That(sql.Contains("Secret", StringComparison.Ordinal)).IsFalse();
        foreach (var fragment in fragments)
        {
            await Assert.That(sql.Contains(fragment, StringComparison.OrdinalIgnoreCase)).IsTrue();
        }
    }

    [Test]
    public async Task Aggregates_and_optional_navigation_execute_on_server()
    {
        var commands = new List<string>();
        using var db = Open(commands);
        var rows = db.Orders.Project().To<Summary>().OrderBy(x => x.Id).ToList();

        await CheckSql(commands, "LEFT JOIN", "COUNT(", "EXISTS", "SUM(", "ORDER BY").ConfigureAwait(false);
        await Assert.That(rows.Count).IsEqualTo(2);
        await Assert.That(rows[0].CustomerName).IsEqualTo("Ada");
        await Assert.That(rows[0].LinesCount).IsEqualTo(2);
        await Assert.That(rows[0].LinesAny).IsTrue();
        await Assert.That(rows[0].LinesAmountSum).IsEqualTo(7);
        await Assert.That(rows[1].CustomerName).IsNull();
        await Assert.That(rows[1].LinesAmountSum).IsEqualTo(0);
        await Assert.That(rows[1].LinesAny).IsFalse();
    }

    [Test]
    public async Task Record_projection_supports_filter_and_ordering()
    {
        var commands = new List<string>();
        using var db = Open(commands);
        var rows = db.Orders.Project().To<Header>().Where(x => x.CustomerName == "Ada").OrderBy(x => x.Id).ToList();

        await CheckSql(commands, "LEFT JOIN", "WHERE", "ORDER BY").ConfigureAwait(false);
        await Assert.That(rows.Single()).IsEqualTo(new Header(1, "Ada"));
    }

    [Test]
    public async Task Runtime_record_projection_preserves_null_elements_in_memory()
    {
        var orders = new Order?[] { null, new Order { Id = 2 } }.AsQueryable();
        var rows = FusionMapper<Order?, RuntimeHeader?>.Project(orders).ToList();
        await Assert.That(rows[0]).IsNull();
        await Assert.That(rows[1]).IsEqualTo(new RuntimeHeader(2, null));
    }

    [Test]
    public async Task Runtime_record_projection_supports_filter_and_ordering()
    {
        var commands = new List<string>();
        using var db = Open(commands);
        var rows = FusionMapper<Order, RuntimeHeader>.Project(db.Orders)
            .Where(x => x.CustomerName == "Ada").OrderBy(x => x.Id).ToList();

        await CheckSql(commands, "LEFT JOIN", "WHERE", "ORDER BY").ConfigureAwait(false);
        await Assert.That(rows.Single()).IsEqualTo(new RuntimeHeader(1, "Ada"));
    }

    [Test]
    public async Task Nested_collection_uses_one_query()
    {
        var commands = new List<string>();
        using var db = Open(commands);
        var rows = db.Orders.Project().To<Details>().OrderBy(x => x.Id).ToList();

        await CheckSql(commands, "LEFT JOIN").ConfigureAwait(false);
        await Assert.That(rows.Count).IsEqualTo(2);
        await Assert.That(rows[0].Lines.Select(x => x.Amount).Order().SequenceEqual([2, 5])).IsTrue();
        await Assert.That(rows[1].Lines.Count).IsEqualTo(0);
    }

    [Test]
    public async Task Inline_map_in_predicate_is_translated()
    {
        var commands = new List<string>();
        using var db = Open(commands);
        var rows = db.Orders.Where(x => x.Map().To<Summary>().LinesAmountSum > 3).Project().To<Header>().ToList();

        await CheckSql(commands, "WHERE", "SUM(").ConfigureAwait(false);
        await Assert.That(rows.Single()).IsEqualTo(new Header(1, "Ada"));
    }
}
