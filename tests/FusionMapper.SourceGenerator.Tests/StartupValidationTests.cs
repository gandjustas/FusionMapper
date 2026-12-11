using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace FusionMapper.SourceGenerator.Tests;

public class StartupValidationTests
{
    private const string FailingPairSource = """
        using FusionMapper;

        public static class TestClass
        {
            public static int Map(string s) => s.Map().To<int>();
        }
        """;

    [Test]
    public async Task Validation_Is_Emitted_For_Failing_Pair_In_Fallback_Mode()
    {
        var text = await GetValidationSourceAsync(
            FailingPairSource, new OptionsProvider(validateAtStartup: true, targetFramework: "net8.0")).ConfigureAwait(false);

        await Assert.That(text).IsNotNull();
        await Assert.That(text!).Contains("EnsureMapCompiled()");
        await Assert.That(text).Contains("AggregateException");
        await Assert.That(text).Contains("string -> int (SourceTo)");
        await Assert.That(text).Contains("[global::System.Runtime.CompilerServices.ModuleInitializer]");
    }

    [Test]
    public async Task Validation_Initializer_Throws_On_Module_Load()
    {
        // Execution-тест: эмитированный ModuleInitializer компилируется, загружается и бросает
        // AggregateException со списком несгенерированных пар. Текстовые Contains-проверки
        // переживают мутацию "if (errors.Count > 0)" -> "if (false)", этот тест — нет.
        var compilation = CreateCompilation(FailingPairSource);
        var driver = CSharpGeneratorDriver.Create(
            [new FusionMapperInterceptorGenerator().AsSourceGenerator()],
            optionsProvider: new OptionsProvider(validateAtStartup: true, targetFramework: "net8.0"));

        driver.RunGeneratorsAndUpdateCompilation(compilation, out var updated, out var diagnostics);

        await Assert.That(diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();

        using var stream = new MemoryStream();
        var emit = updated.Emit(stream);
        await Assert.That(emit.Success).IsTrue();

        var assembly = System.Reflection.Assembly.Load(stream.ToArray());

        Exception? thrown = null;
        try
        {
            System.Runtime.CompilerServices.RuntimeHelpers.RunModuleConstructor(assembly.Modules.First().ModuleHandle);
        }
        catch (Exception ex)
        {
            thrown = ex;
        }

        await Assert.That(thrown).IsNotNull();
        var aggregate = thrown as AggregateException ?? thrown!.InnerException as AggregateException;
        await Assert.That(aggregate).IsNotNull();
        await Assert.That(aggregate!.InnerExceptions.Count).IsEqualTo(1);
        await Assert.That(aggregate.InnerExceptions[0]).IsTypeOf<global::FusionMapper.MappingException>();
        await Assert.That(aggregate.InnerExceptions[0].Message).Contains("string -> int (SourceTo)");
    }

    [Test]
    public async Task Validation_Is_Opt_In()
    {
        var text = await GetValidationSourceAsync(
            FailingPairSource, new OptionsProvider(targetFramework: "net8.0")).ConfigureAwait(false);

        await Assert.That(text).IsNull();
    }

    [Test]
    public async Task Validation_Is_Not_Emitted_When_Interceptors_Active()
    {
        var text = await GetValidationSourceAsync(
            FailingPairSource, new OptionsProvider(validateAtStartup: true)).ConfigureAwait(false);

        await Assert.That(text).IsNull();
    }

    [Test]
    public async Task Validation_Is_Not_Emitted_Without_Failing_Pairs()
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

        var text = await GetValidationSourceAsync(
            source, new OptionsProvider(validateAtStartup: true, targetFramework: "net8.0")).ConfigureAwait(false);

        await Assert.That(text).IsNull();
    }

    [Test]
    public async Task Existing_Kind_Ensures_Assigner_And_Creator()
    {
        var source = """
            using FusionMapper;

            public class Src { public string Name { get; set; } }
            public class Tgt { public string Name { get; } }

            public static class TestClass
            {
                public static Tgt Map(Src s, Tgt t) => s.Map().To(t);
            }
            """;

        var text = await GetValidationSourceAsync(
            source, new OptionsProvider(validateAtStartup: true, targetFramework: "net8.0")).ConfigureAwait(false);

        await Assert.That(text).IsNotNull();
        await Assert.That(text!).Contains("EnsureAssignerCompiled()");
        await Assert.That(text).Contains("EnsureMapCompiled()");
    }

    [Test]
    public async Task TryMap_Kind_Ensures_TryMapper()
    {
        var source = """
            using FusionMapper;

            public static class TestClass
            {
                public static MappingResult<int> Map(string s) => s.TryMap().To<int>();
            }
            """;

        var text = await GetValidationSourceAsync(
            source, new OptionsProvider(validateAtStartup: true, targetFramework: "net8.0")).ConfigureAwait(false);

        await Assert.That(text).IsNotNull();
        await Assert.That(text!).Contains("EnsureTryMapCompiled()");
    }

    [Test]
    public async Task Duplicate_Call_Sites_Are_Deduplicated()
    {
        var source = """
            using FusionMapper;

            public static class TestClass
            {
                public static int Map(string s) => s.Map().To<int>();
                public static int MapAgain(string s) => s.Map().To<int>();
            }
            """;

        var text = await GetValidationSourceAsync(
            source, new OptionsProvider(validateAtStartup: true, targetFramework: "net8.0")).ConfigureAwait(false);

        await Assert.That(text).IsNotNull();
        await Assert.That(CountOccurrences(text!, "EnsureMapCompiled()")).IsEqualTo(1);
    }

    private static int CountOccurrences(string text, string value)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }

        return count;
    }

    private static async Task<string?> GetValidationSourceAsync(string source, OptionsProvider options)
    {
        var compilation = CreateCompilation(source);
        var driver = CSharpGeneratorDriver.Create(
            [new FusionMapperInterceptorGenerator().AsSourceGenerator()],
            optionsProvider: options);

        var result = driver.RunGenerators(compilation).GetRunResult().Results[0];

        await Assert.That(result.Exception).IsNull();

        if (!result.GeneratedSources.Any(s => s.HintName == "FusionMapper.Validation.g.cs"))
        {
            return null;
        }

        return result.GeneratedSources.First(s => s.HintName == "FusionMapper.Validation.g.cs").SourceText.ToString();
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