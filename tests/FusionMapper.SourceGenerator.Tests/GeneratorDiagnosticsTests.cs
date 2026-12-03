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