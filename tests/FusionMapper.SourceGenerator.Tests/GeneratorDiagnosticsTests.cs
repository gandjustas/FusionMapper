using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace FusionMapper.SourceGenerator.Tests;

public class GeneratorDiagnosticsTests
{
    [Test]
    public async Task Anonymous_Type_Should_Produce_FMAP003()
    {
        var source = """
            using FusionMapper;

            public static class TestClass
            {
                public static object MapAnonymous()
                {
                    var anonymous = new { Id = 1 };
                    return anonymous.Map().To<object>();
                }
            }
            """;

        var compilation = CreateCompilation(source);
        var precomileDiagnostics = compilation.GetDiagnostics();
        await Assert.That(precomileDiagnostics.Where(x => x.Severity == DiagnosticSeverity.Error).Count()).IsEqualTo(0);

        var generator = new FusionMapperInterceptorGenerator();

        var driver = CSharpGeneratorDriver.Create([generator.AsSourceGenerator()], optionsProvider: new OptionsProvider());
        var result = driver.RunGeneratorsAndUpdateCompilation(compilation, out _, out var diagnostics);
        await Assert.That(result).IsNotNull();
        await Assert.That(diagnostics.Any(d => d.Id == "FMAP003")).IsTrue();
    }

    [Test]
    public async Task TryMap_Inside_Expression_Tree_Should_Produce_FMAP002()
    {
        var source = """
            using System.Linq;
            using FusionMapper;

            public class Src { public int X { get; set; } }
            public class Tgt { public int X { get; set; } }

            public static class TestClass
            {
                public static IQueryable<Tgt> MapInQuery(IQueryable<Src> query)
                {
                    return query.Select(s => s.TryMap().To<Tgt>().Value);
                }
            }
            """;

        var compilation = CreateCompilation(source);
        var precomileDiagnostics = compilation.GetDiagnostics();
        await Assert.That(precomileDiagnostics.Where(x => x.Severity == DiagnosticSeverity.Error).Count()).IsEqualTo(0);

        var generator = new FusionMapperInterceptorGenerator();

        var driver = CSharpGeneratorDriver.Create([generator.AsSourceGenerator()], optionsProvider: new OptionsProvider());
        var result = driver.RunGeneratorsAndUpdateCompilation(compilation, out _, out var diagnostics);
        await Assert.That(result).IsNotNull();
        await Assert.That(diagnostics.Any(d => d.Id == "FMAP002" && d.GetMessage().Contains("TryMap()", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task Recursive_Mapping_Should_Produce_FMAP007()
    {
        var source = """
            using FusionMapper;

            public class Node { public string Name { get; set; } public Node Child { get; set; } }
            public class NodeT { public string Name { get; set; } public NodeT Child { get; set; } }

            public static class TestClass
            {
                public static NodeT Map(Node n) => n.Map().To<NodeT>();
            }
            """;

        var diagnostics = RunGenerator(source);
        await Assert.That(diagnostics.Any(d => d.Id == "FMAP007")).IsTrue();
    }

    [Test]
    public async Task Unmaterializable_Collection_Should_Produce_FMAP008()
    {
        var source = """
            using System.Collections;
            using System.Collections.Generic;
            using FusionMapper;

            public class Src { public List<int> Items { get; set; } }
            public sealed class Bag : IEnumerable<int>
            {
                public IEnumerator<int> GetEnumerator() => throw new System.NotSupportedException();
                IEnumerator IEnumerable.GetEnumerator() => throw new System.NotSupportedException();
            }
            public class Tgt { public Bag Items { get; set; } }

            public static class TestClass
            {
                public static Tgt Map(Src s) => s.Map().To<Tgt>();
            }
            """;

        var diagnostics = RunGenerator(source);
        await Assert.That(diagnostics.Any(d => d.Id == "FMAP008")).IsTrue();
    }

    [Test]
    public async Task Missing_Constructor_Parameter_Should_Produce_FMAP009()
    {
        var source = """
            using FusionMapper;

            public class Src { public string Name { get; set; } }
            public class Tgt { public Tgt(string name, int missing) { Name = name; } public string Name { get; } }

            public static class TestClass
            {
                public static Tgt Map(Src s) => s.Map().To<Tgt>();
            }
            """;

        var diagnostics = RunGenerator(source);
        await Assert.That(diagnostics.Any(d => d.Id == "FMAP009")).IsTrue();
    }

    [Test]
    public async Task Existing_Target_Without_Writable_Members_Should_Produce_FMAP010()
    {
        var source = """
            using FusionMapper;

            public class Src { public string Name { get; set; } }
            public class Tgt { public string Name { get; } }

            public static class TestClass
            {
                public static void Map(Src s, Tgt t) => s.Map().To(t);
            }
            """;

        var diagnostics = RunGenerator(source);
        await Assert.That(diagnostics.Any(d => d.Id == "FMAP010")).IsTrue();
    }

    [Test]
    public async Task Unresolved_Explicit_Path_Should_Produce_FMAP011()
    {
        var source = """
            using FusionMapper;

            public class Src { public string Name { get; set; } }
            public class Tgt { [FusionMapperProperty("DoesNotExist")] public string Name { get; set; } }

            public static class TestClass
            {
                public static Tgt Map(Src s) => s.Map().To<Tgt>();
            }
            """;

        var diagnostics = RunGenerator(source);
        await Assert.That(diagnostics.Any(d => d.Id == "FMAP011")).IsTrue();
    }

    [Test]
    public async Task User_Conversion_In_Projection_Should_Produce_FMAP001()
    {
        var source = """
            using System.Linq;
            using FusionMapper;

            public class Src { public string Code { get; set; } }
            public class Tgt { public int Code { get; set; } }

            public static class Conversions
            {
                [FusionMapperConversion]
                public static Tgt Map(Src s) => new Tgt { Code = int.Parse(s.Code) };
            }

            public static class TestClass
            {
                public static IQueryable<Tgt> Project(IQueryable<Src> query) => query.Project().To<Tgt>();
            }
            """;

        var diagnostics = RunGenerator(source);
        await Assert.That(diagnostics.Any(d => d.Id == "FMAP001")).IsTrue();
    }

    [Test]
    public async Task Dictionary_In_Projection_Should_Produce_FMAP001()
    {
        var source = """
            using System.Collections.Generic;
            using System.Linq;
            using FusionMapper;

            public class Src { public Dictionary<string, int> Items { get; set; } }
            public class Tgt { public Dictionary<string, int> Items { get; set; } }

            public static class TestClass
            {
                public static IQueryable<Tgt> Project(IQueryable<Src> query) => query.Project().To<Tgt>();
            }
            """;

        var diagnostics = RunGenerator(source);
        await Assert.That(diagnostics.Any(d => d.Id == "FMAP001")).IsTrue();
    }

    [Test]
    public async Task Dictionary_Without_Parameterless_Constructor_Should_Produce_FMAP008()
    {
        var source = """
            using System.Collections.Generic;
            using FusionMapper;

            public class CtorDict : Dictionary<string, int>
            {
                public CtorDict(int capacity) : base(capacity) { }
            }

            public class Src { public Dictionary<string, int> Items { get; set; } }
            public class Tgt { public CtorDict Items { get; set; } }

            public static class TestClass
            {
                public static Tgt Map(Src s) => s.Map().To<Tgt>();
            }
            """;

        var diagnostics = RunGenerator(source);
        await Assert.That(diagnostics.Any(d => d.Id == "FMAP008")).IsTrue();
    }

    [Test]
    public async Task FMAP011_Message_Names_Failed_Segment_And_Suggests_Candidate()
    {
        var source = """
            using FusionMapper;

            public class Address { public string City { get; set; } }
            public class Customer { public Address Address { get; set; } }
            public class Src { public Customer Customer { get; set; } }
            public class Tgt { [FusionMapperProperty("Customer.Adress.City")] public string City { get; set; } }

            public static class TestClass
            {
                public static Tgt Map(Src s) => s.Map().To<Tgt>();
            }
            """;

        var diagnostic = RunGenerator(source).First(d => d.Id == "FMAP011");
        var message = diagnostic.GetMessage();

        await Assert.That(message).Contains("segment 'Adress' not found");
        await Assert.That(message).Contains("after 'Customer'");
        await Assert.That(message).Contains("'Address'");
        await Assert.That(diagnostic.Properties.ContainsKey("failedSegment")).IsTrue();
        await Assert.That(diagnostic.Properties["candidateSegments"]).Contains("Address");
    }

    [Test]
    public async Task FMAP005_Message_Suggests_Closest_Source_Member()
    {
        var source = """
            using FusionMapper;

            public class Src { public string Name { get; set; } public string Nicknam { get; set; } }
            public class Tgt { public string Name { get; set; } public string Nickname { get; set; } }

            public static class TestClass
            {
                public static Tgt Map(Src s) => s.Map().To<Tgt>();
            }
            """;

        var diagnostic = RunGenerator(source).First(d => d.Id == "FMAP005");

        await Assert.That(diagnostic.GetMessage()).Contains("Nickname (closest: Nicknam)");
        await Assert.That(diagnostic.Properties["unmappedMembers"]).IsEqualTo("Nickname");
    }

    [Test]
    public async Task FMAP007_Message_Suggests_User_Conversion_And_Names_Cycle()
    {
        var source = """
            using FusionMapper;

            public class Node { public string Name { get; set; } public Node Child { get; set; } }
            public class NodeT { public string Name { get; set; } public NodeT Child { get; set; } }

            public static class TestClass
            {
                public static NodeT Map(Node n) => n.Map().To<NodeT>();
            }
            """;

        var message = RunGenerator(source).First(d => d.Id == "FMAP007").GetMessage();

        await Assert.That(message).Contains("Cycle:");
        await Assert.That(message).Contains("[FusionMapperConversion]");
    }

    [Test]
    public async Task FMAP005_Message_Caps_Long_List_But_Properties_Keep_All_Members()
    {
        var targetMembers = string.Join(" ", Enumerable.Range(0, 15)
            .Select(i => $"public string Missing{i:D2} {{ get; set; }}"));

        var source = $$"""
            using FusionMapper;

            public class Src { public string Name { get; set; } }
            public class Tgt { public string Name { get; set; } {{targetMembers}} }

            public static class TestClass
            {
                public static Tgt Map(Src s) => s.Map().To<Tgt>();
            }
            """;

        var diagnostic = RunGenerator(source).First(d => d.Id == "FMAP005");

        await Assert.That(diagnostic.GetMessage()).Contains("… and 5 more");
        await Assert.That(diagnostic.Properties["unmappedMembers"]!.Split(',').Length).IsEqualTo(15);
    }

    [Test]
    public async Task Mapping_Report_Is_Opt_In_And_Lists_Pairs_And_Unmapped_Members()
    {
        var source = """
            using FusionMapper;

            public class Src { public string Name { get; set; } }
            public class Tgt { public string Name { get; set; } public string Nickname { get; set; } }

            public static class TestClass
            {
                public static Tgt Map(Src s) => s.Map().To<Tgt>();
            }
            """;

        var compilation = CreateCompilation(source);

        var enabled = CSharpGeneratorDriver.Create(
            [new FusionMapperInterceptorGenerator().AsSourceGenerator()],
            optionsProvider: new OptionsProvider(emitMappingReport: true));

        var report = enabled.RunGenerators(compilation).GetRunResult().GeneratedTrees
            .FirstOrDefault(t => t.FilePath.EndsWith("FusionMapper.MappingReport.g.cs", StringComparison.Ordinal));

        await Assert.That(report).IsNotNull();

        var text = (await report!.GetTextAsync().ConfigureAwait(false)).ToString();
        await Assert.That(text).Contains("global::Src -> global::Tgt");
        await Assert.That(text).Contains("Nickname");

        var disabled = CSharpGeneratorDriver.Create(
            [new FusionMapperInterceptorGenerator().AsSourceGenerator()],
            optionsProvider: new OptionsProvider());

        var absent = disabled.RunGenerators(compilation).GetRunResult().GeneratedTrees
            .Any(t => t.FilePath.EndsWith("FusionMapper.MappingReport.g.cs", StringComparison.Ordinal));

        await Assert.That(absent).IsFalse();
    }

    private static Microsoft.CodeAnalysis.Diagnostic[] RunGenerator(string source)
    {
        var compilation = CreateCompilation(source);
        var generator = new FusionMapperInterceptorGenerator();
        var driver = CSharpGeneratorDriver.Create([generator.AsSourceGenerator()], optionsProvider: new OptionsProvider());
        driver.RunGeneratorsAndUpdateCompilation(compilation, out _, out var diagnostics);
        return diagnostics.ToArray();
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