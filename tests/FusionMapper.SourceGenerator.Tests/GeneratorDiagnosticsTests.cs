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
    public async Task TryMap_Inside_Expression_Tree_Should_Produce_FMAP001()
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
        await Assert.That(diagnostics.Any(d => d.Id == "FMAP001" && d.GetMessage().Contains("TryMap is not supported inside expression trees", StringComparison.Ordinal))).IsTrue();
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