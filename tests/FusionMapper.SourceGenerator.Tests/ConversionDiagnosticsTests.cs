using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace FusionMapper.SourceGenerator.Tests;

public class ConversionDiagnosticsTests
{
    [Test]
    public async Task Instance_Conversion_Should_Produce_FMAP012()
    {
        var source = """
            using FusionMapper;

            public class Conversions
            {
                [FusionMapperConversion]
                public long Map(decimal value) => (long)value;
            }
            """;

        var diagnostics = RunGenerator(source);

        var warning = diagnostics.FirstOrDefault(d => d.Id == "FMAP012");
        await Assert.That(warning).IsNotNull();
        await Assert.That(warning!.GetMessage()).Contains("must be static");
        await Assert.That(warning.GetMessage()).Contains("Conversions.Map");
    }

    [Test]
    public async Task Generic_Conversion_Should_Produce_FMAP012()
    {
        var source = """
            using FusionMapper;

            public class Conversions
            {
                [FusionMapperConversion]
                public static T Map<T>(T value) => value;
            }
            """;

        var diagnostics = RunGenerator(source);

        var warning = diagnostics.FirstOrDefault(d => d.Id == "FMAP012");
        await Assert.That(warning).IsNotNull();
        await Assert.That(warning!.GetMessage()).Contains("must not be generic");
    }

    [Test]
    public async Task Void_Conversion_Should_Produce_FMAP012()
    {
        var source = """
            using FusionMapper;

            public class Conversions
            {
                [FusionMapperConversion]
                public static void Map(decimal value) { }
            }
            """;

        var diagnostics = RunGenerator(source);

        var warning = diagnostics.FirstOrDefault(d => d.Id == "FMAP012");
        await Assert.That(warning).IsNotNull();
        await Assert.That(warning!.GetMessage()).Contains("must return a value");
    }

    [Test]
    public async Task Two_Parameter_Conversion_Should_Produce_FMAP012()
    {
        var source = """
            using FusionMapper;

            public class Conversions
            {
                [FusionMapperConversion]
                public static long Map(decimal value, int scale) => (long)value;
            }
            """;

        var diagnostics = RunGenerator(source);

        var warning = diagnostics.FirstOrDefault(d => d.Id == "FMAP012");
        await Assert.That(warning).IsNotNull();
        await Assert.That(warning!.GetMessage()).Contains("exactly one parameter");
    }

    [Test]
    public async Task Ref_Parameter_Conversion_Should_Produce_FMAP012()
    {
        var source = """
            using FusionMapper;

            public class Conversions
            {
                [FusionMapperConversion]
                public static long Map(ref decimal value) => (long)value;
            }
            """;

        var diagnostics = RunGenerator(source);

        var warning = diagnostics.FirstOrDefault(d => d.Id == "FMAP012");
        await Assert.That(warning).IsNotNull();
        await Assert.That(warning!.GetMessage()).Contains("ref/out/in");
    }

    [Test]
    public async Task Private_Conversion_Should_Produce_FMAP012()
    {
        var source = """
            using FusionMapper;

            public class Conversions
            {
                [FusionMapperConversion]
                private static long Map(decimal value) => (long)value;
            }
            """;

        var diagnostics = RunGenerator(source);

        var warning = diagnostics.FirstOrDefault(d => d.Id == "FMAP012");
        await Assert.That(warning).IsNotNull();
        await Assert.That(warning!.GetMessage()).Contains("public or internal");
    }

    [Test]
    public async Task Generic_Containing_Type_Should_Produce_FMAP012()
    {
        var source = """
            using FusionMapper;

            public class Conversions<T>
            {
                [FusionMapperConversion]
                public static long Map(decimal value) => (long)value;
            }
            """;

        var diagnostics = RunGenerator(source);

        var warning = diagnostics.FirstOrDefault(d => d.Id == "FMAP012");
        await Assert.That(warning).IsNotNull();
        await Assert.That(warning!.GetMessage()).Contains("containing type must not be generic");
    }

    [Test]
    public async Task Valid_Conversion_Should_Not_Produce_Conversion_Diagnostics()
    {
        var source = """
            using FusionMapper;

            public class Conversions
            {
                [FusionMapperConversion]
                public static long Map(decimal value) => (long)value;
            }

            public static class TestClass
            {
                public static long Map(decimal value) => value.Map().To<long>();
            }
            """;

        var diagnostics = RunGenerator(source);

        await Assert.That(diagnostics.Any(d => d.Id is "FMAP012" or "FMAP013")).IsFalse();
        await Assert.That(diagnostics.Any(d => d.Id == "FMAP001")).IsFalse();
    }

    [Test]
    public async Task Duplicate_Conversions_Should_Produce_FMAP013_On_Both()
    {
        var source = """
            using FusionMapper;

            public class ConversionsA
            {
                [FusionMapperConversion]
                public static long Map(decimal value) => (long)value;
            }

            public class ConversionsB
            {
                [FusionMapperConversion]
                public static long Map(decimal value) => (long)value * 2;
            }
            """;

        var diagnostics = RunGenerator(source);

        var warnings = diagnostics.Where(d => d.Id == "FMAP013").ToArray();
        await Assert.That(warnings.Length).IsEqualTo(2);
        await Assert.That(warnings[0].GetMessage()).Contains("ConversionsA.Map");
        await Assert.That(warnings[1].GetMessage()).Contains("ConversionsA.Map");

        // Сообщения идентичны by design (в каждом назван winner) — «on both» держится
        // только на разных location; без этого утверждения опечатка winner.Location жива.
        await Assert.That(warnings.Select(w => w.Location.SourceSpan.Start).Distinct().Count()).IsEqualTo(2);
    }

    [Test]
    public async Task Partial_Conversion_Should_Not_Produce_FMAP013()
    {
        // Обе части partial-метода несут атрибуты (они сливаются на символе), но метод один:
        // дедуп по идентичности метода обязален, иначе FMAP013 срабатывает на чистом коде.
        var source = """
            using System.Runtime.CompilerServices;
            using FusionMapper;

            public partial class Conversions
            {
                [FusionMapperConversion]
                public static partial long Map(decimal value);
            }

            public partial class Conversions
            {
                [MethodImpl(MethodImplOptions.AggressiveInlining)]
                public static partial long Map(decimal value) => (long)value;
            }
            """;

        var diagnostics = RunGenerator(source);

        await Assert.That(diagnostics.Any(d => d.Id is "FMAP012" or "FMAP013")).IsFalse();
    }

    [Test]
    public async Task FMAP013_Winner_Matches_The_Conversion_Used_By_The_Mapper()
    {
        // Winner диагностики и выбор ScanUserConversions — независимые реализации;
        // тест связывает их: сгенерированный вызов обязан именовать того же победителя.
        var source = """
            using FusionMapper;

            public class ConversionsA
            {
                [FusionMapperConversion]
                public static long Map(decimal value) => (long)value;
            }

            public class ConversionsB
            {
                [FusionMapperConversion]
                public static long Map(decimal value) => (long)value * 2;
            }

            public static class TestClass
            {
                public static long Map(decimal value) => value.Map().To<long>();
            }
            """;

        var compilation = CreateCompilation(source);
        var driver = CSharpGeneratorDriver.Create(
            [new FusionMapperInterceptorGenerator().AsSourceGenerator()],
            optionsProvider: new OptionsProvider());

        driver = (CSharpGeneratorDriver)driver.RunGeneratorsAndUpdateCompilation(compilation, out _, out var diagnostics);

        var generated = string.Join(
            "\n",
            driver.GetRunResult().Results[0].GeneratedSources.Select(s => s.SourceText.ToString()));

        await Assert.That(generated).Contains("ConversionsA.Map");
        await Assert.That(generated.Contains("ConversionsB.Map", StringComparison.Ordinal)).IsFalse();

        var warnings = diagnostics.Where(d => d.Id == "FMAP013").ToArray();
        await Assert.That(warnings.Length).IsEqualTo(2);
        await Assert.That(warnings[0].GetMessage()).Contains("ConversionsA.Map");
    }

    [Test]
    public async Task Conversions_For_Different_Pairs_Should_Not_Produce_FMAP013()
    {
        var source = """
            using FusionMapper;

            public class Conversions
            {
                [FusionMapperConversion]
                public static long Map(decimal value) => (long)value;

                [FusionMapperConversion]
                public static int Map(string value) => int.Parse(value);
            }
            """;

        var diagnostics = RunGenerator(source);

        await Assert.That(diagnostics.Any(d => d.Id is "FMAP012" or "FMAP013")).IsFalse();
    }

    [Test]
    public async Task Nullability_Variants_Should_Produce_FMAP013()
    {
        var source = """
            #nullable enable
            using FusionMapper;

            public class ConversionsA
            {
                [FusionMapperConversion]
                public static long Map(string? value) => value?.Length ?? 0;
            }

            public class ConversionsB
            {
                [FusionMapperConversion]
                public static long Map(string value) => value.Length;
            }
            """;

        var diagnostics = RunGenerator(source);

        await Assert.That(diagnostics.Count(d => d.Id == "FMAP013")).IsEqualTo(2);
    }

    [Test]
    public async Task Invalid_Duplicate_Should_Not_Produce_FMAP013()
    {
        var source = """
            using FusionMapper;

            public class ConversionsA
            {
                [FusionMapperConversion]
                public static long Map(decimal value) => (long)value;
            }

            public class ConversionsB
            {
                [FusionMapperConversion]
                public long Map(decimal value) => (long)value;
            }
            """;

        var diagnostics = RunGenerator(source);

        await Assert.That(diagnostics.Count(d => d.Id == "FMAP012")).IsEqualTo(1);
        await Assert.That(diagnostics.Any(d => d.Id == "FMAP013")).IsFalse();
    }

    [Test]
    public async Task Diagnostics_Should_Have_HelpLinkUri()
    {
        var source = """
            using FusionMapper;

            public record Source(int Id);

            public record Target
            {
                public int Id { get; init; }
                public string Description { get; init; } = default!;
            }

            public static class TestClass
            {
                public static Target Map(Source source) => source.Map().To<Target>();
            }
            """;

        var diagnostics = RunGenerator(source);

        var warning = diagnostics.First(d => d.Id == "FMAP005");
        await Assert.That(warning.Descriptor.HelpLinkUri)
            .IsEqualTo("https://github.com/gandjustas/FusionMapper/blob/main/docs/diagnostics.md#fmap005");
    }

    [Test]
    public async Task Generated_Mappers_Should_Have_DebuggerStepThrough()
    {
        var source = """
            using FusionMapper;

            public record Source(int Id, string Name);
            public record Target(int Id, string Name);

            public static class TestClass
            {
                public static Target Map(Source source) => source.Map().To<Target>();
            }
            """;

        var compilation = CreateCompilation(source);
        var driver = CSharpGeneratorDriver.Create(
            [new FusionMapperInterceptorGenerator().AsSourceGenerator()],
            optionsProvider: new OptionsProvider());

        var result = driver.RunGenerators(compilation).GetRunResult().Results[0];

        var mappers = result.GeneratedSources.First(s => s.HintName == "FusionMapper.g.cs").SourceText.ToString();
        await Assert.That(mappers).Contains("[global::System.Diagnostics.DebuggerStepThroughAttribute]");

        var interceptors = result.GeneratedSources.First(s => s.HintName == "FusionMapper.Interceptors.g.cs").SourceText.ToString();
        await Assert.That(interceptors).Contains("[global::System.Diagnostics.DebuggerStepThroughAttribute]");
    }

    private static ImmutableArray<Diagnostic> RunGenerator(string source)
    {
        var compilation = CreateCompilation(source);
        var generator = new FusionMapperInterceptorGenerator();

        var driver = CSharpGeneratorDriver.Create(
            [generator.AsSourceGenerator()],
            optionsProvider: new OptionsProvider());

        driver.RunGeneratorsAndUpdateCompilation(compilation, out _, out var diagnostics);

        return diagnostics;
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