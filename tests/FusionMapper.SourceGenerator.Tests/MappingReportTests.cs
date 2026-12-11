using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace FusionMapper.SourceGenerator.Tests;

public class MappingReportTests
{
    private const string FlatteningSource = """
        using FusionMapper;

        public class Address { public string City { get; set; } = ""; }
        public class Customer { public Address Address { get; set; } = new(); }
        public class Src { public string Name { get; set; } = ""; public Customer Customer { get; set; } = new(); }
        public class Tgt
        {
            public string Name { get; set; } = "";
            public string CustomerAddressCity { get; set; } = "";
            public string Nickname { get; set; } = "";
        }

        public static class TestClass
        {
            public static Tgt Map(Src s) => s.Map().To<Tgt>();
        }
        """;

    [Test]
    public async Task Comment_Report_Lists_Member_Paths()
    {
        var text = await GetGeneratedTextAsync(FlatteningSource, "comment", "FusionMapper.MappingReport.g.cs").ConfigureAwait(false);

        await Assert.That(text).Contains("Name <- Name");
        await Assert.That(text).Contains("CustomerAddressCity <- Customer.Address.City");
        await Assert.That(text).Contains("Nickname");
    }

    [Test]
    public async Task Json_Report_Is_Machine_Readable()
    {
        var text = await GetPayloadAsync(FlatteningSource, "json", "FusionMapper.MappingReport.Json.g.cs").ConfigureAwait(false);

        using var document = JsonDocument.Parse(text);
        var root = document.RootElement;

        var pairs = root.GetProperty("generatedPairs");
        await Assert.That(pairs.GetArrayLength()).IsEqualTo(1);

        var pair = pairs[0];
        await Assert.That(pair.GetProperty("kind").GetString()).IsEqualTo("SourceTo");
        await Assert.That(pair.GetProperty("source").GetString()).IsEqualTo("global::Src");
        await Assert.That(pair.GetProperty("target").GetString()).IsEqualTo("global::Tgt");

        var members = pair.GetProperty("members").EnumerateArray().ToArray();
        await Assert.That(members.Any(m =>
            m.GetProperty("target").GetString() == "CustomerAddressCity" &&
            m.GetProperty("source").GetString() == "Customer.Address.City")).IsTrue();

        var unmapped = root.GetProperty("unmapped").EnumerateArray().ToArray();
        await Assert.That(unmapped.Length).IsEqualTo(1);
        await Assert.That(unmapped[0].GetProperty("target").GetString()).IsEqualTo("global::Tgt");
        await Assert.That(unmapped[0].GetProperty("members")[0].GetString()).IsEqualTo("Nickname");
    }

    [Test]
    public async Task Markdown_Report_Contains_Member_Table()
    {
        var text = await GetPayloadAsync(FlatteningSource, "markdown", "FusionMapper.MappingReport.Markdown.g.cs").ConfigureAwait(false);

        await Assert.That(text).Contains("## Generated pairs: 1");
        await Assert.That(text).Contains("| CustomerAddressCity | Customer.Address.City |");
        await Assert.That(text).Contains("Nickname");
    }

    [Test]
    public async Task Wrapped_Payload_Is_Comment_Only()
    {
        // Roslyn компилирует generated sources как C#: payload должен быть комментарий-only.
        var text = await GetGeneratedTextAsync(FlatteningSource, "json", "FusionMapper.MappingReport.Json.g.cs").ConfigureAwait(false);

        await Assert.That(text.Split('\n').All(line =>
            line.TrimEnd('\r').Length == 0 ||
            line.StartsWith("//", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Comment_Report_Lists_Constructor_Arguments()
    {
        var source = """
            using FusionMapper;

            public record Src(int Id, string Name);
            public record Tgt(int Id, string Name);

            public static class TestClass
            {
                public static Tgt Map(Src s) => s.Map().To<Tgt>();
            }
            """;

        var text = await GetGeneratedTextAsync(source, "comment", "FusionMapper.MappingReport.g.cs").ConfigureAwait(false);

        await Assert.That(text).Contains(".ctor(Id) <- Id");
        await Assert.That(text).Contains(".ctor(Name) <- Name");
    }

    [Test]
    public async Task Comment_Report_Names_User_Conversion_In_Via()
    {
        var source = """
            using FusionMapper;

            public class Src { public decimal Amount { get; set; } }
            public class Money
            {
                public Money(decimal value) { Value = value; }
                public decimal Value { get; }
            }
            public class Tgt { public Money Amount { get; set; } = default!; }

            public static class Conversions
            {
                [FusionMapperConversion]
                public static Money Map(decimal value) => new Money(value);
            }

            public static class TestClass
            {
                public static Tgt Map(Src s) => s.Map().To<Tgt>();
            }
            """;

        var text = await GetGeneratedTextAsync(source, "comment", "FusionMapper.MappingReport.g.cs").ConfigureAwait(false);

        await Assert.That(text).Contains("Amount <- Amount (via global::Conversions.Map)");
    }

    [Test]
    public async Task SourceToExisting_Report_Describes_Mutation_Members()
    {
        // Existing-режим: assigner пропускает init-only Name и мутирует read-only Items;
        // отчёт обязан описывать именно mutation-семантику, а не creation.
        var source = """
            using FusionMapper;
            using System.Collections.Generic;

            public class Src
            {
                public string Name { get; set; } = "";
                public List<int> Items { get; set; } = new();
            }

            public class Tgt
            {
                public string Name { get; init; } = "";
                public List<int> Items { get; } = new();
            }

            public static class TestClass
            {
                public static void Map(Src s, Tgt t) => s.Map().To(t);
            }
            """;

        var text = await GetPayloadAsync(source, "json", "FusionMapper.MappingReport.Json.g.cs").ConfigureAwait(false);

        using var document = JsonDocument.Parse(text);
        var pair = document.RootElement.GetProperty("generatedPairs")[0];
        await Assert.That(pair.GetProperty("kind").GetString()).IsEqualTo("SourceToExisting");

        var members = pair.GetProperty("members").EnumerateArray().ToArray();
        await Assert.That(members.Any(m => m.GetProperty("target").GetString() == "Items")).IsTrue();
        await Assert.That(members.Any(m => m.GetProperty("target").GetString() == "Name")).IsFalse();
    }

    [Test]
    public async Task Json_Report_Names_Collection_And_Dictionary_Via()
    {
        var source = """
            using FusionMapper;
            using System.Collections.Generic;

            public class SrcItem { public int Value { get; set; } }
            public class TgtItem { public int Value { get; set; } }

            public class Src
            {
                public List<SrcItem> Items { get; set; } = new();
                public Dictionary<string, int> Lookup { get; set; } = new();
            }

            public class Tgt
            {
                public List<TgtItem> Items { get; set; } = new();
                public Dictionary<string, int> Lookup { get; set; } = new();
            }

            public static class TestClass
            {
                public static Tgt Map(Src s) => s.Map().To<Tgt>();
            }
            """;

        var text = await GetPayloadAsync(source, "json", "FusionMapper.MappingReport.Json.g.cs").ConfigureAwait(false);

        using var document = JsonDocument.Parse(text);
        var members = document.RootElement.GetProperty("generatedPairs")[0]
            .GetProperty("members").EnumerateArray().ToArray();

        await Assert.That(members.First(m => m.GetProperty("target").GetString() == "Items")
            .GetProperty("via").GetString()).IsEqualTo("collection");
        await Assert.That(members.First(m => m.GetProperty("target").GetString() == "Lookup")
            .GetProperty("via").GetString()).IsEqualTo("dictionary");
    }

    [Test]
    public async Task Unknown_Format_Falls_Back_To_Comment()
    {
        var text = await GetGeneratedTextAsync(FlatteningSource, "yaml", "FusionMapper.MappingReport.g.cs").ConfigureAwait(false);

        await Assert.That(text).Contains("// Generated pairs: 1");
    }

    private static async Task<string> GetPayloadAsync(string source, string format, string hintName)
    {
        var text = await GetGeneratedTextAsync(source, format, hintName).ConfigureAwait(false);

        // Та же развёртка, что в FusionMapper.targets: первая строка — auto-generated header,
        // у остальных снимается префикс "// ".
        return string.Join(Environment.NewLine, text
            .Split('\n')
            .Skip(1)
            .Select(line => line.TrimEnd('\r'))
            .Select(line => line.StartsWith("// ", StringComparison.Ordinal) ? line.Substring(3) : line));
    }

    private static async Task<string> GetGeneratedTextAsync(string source, string format, string hintName)
    {
        var compilation = CreateCompilation(source);
        var driver = CSharpGeneratorDriver.Create(
            [new FusionMapperInterceptorGenerator().AsSourceGenerator()],
            optionsProvider: new OptionsProvider(emitMappingReport: true, mappingReportFormat: format));

        var result = driver.RunGenerators(compilation).GetRunResult().Results[0];

        await Assert.That(result.Exception).IsNull();

        var report = result.GeneratedSources.FirstOrDefault(s => s.HintName == hintName);
        await Assert.That(report.SourceText).IsNotNull();

        return report.SourceText.ToString();
    }

    private static CSharpCompilation CreateCompilation(string source)
    {
        var references = AppDomain.CurrentDomain.GetAssemblies()
                .Where(a => !a.IsDynamic && !string.IsNullOrWhiteSpace(a.Location))
                .Select(a => MetadataReference.CreateFromFile(a.Location))
                .Cast<MetadataReference>()
                .ToList();

        references.AddRange(
            typeof(FusionMapper).Assembly.GetReferencedAssemblies()
                .Select(System.Reflection.Assembly.Load)
                .Select(a => MetadataReference.CreateFromFile(a.Location))
                );

        return CSharpCompilation.Create(
            "TestAssembly",
            [CSharpSyntaxTree.ParseText(source)],
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
    }
}