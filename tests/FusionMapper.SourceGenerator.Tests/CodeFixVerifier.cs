using FusionMapper.CodeFixes;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace FusionMapper.SourceGenerator.Tests;

// Прогоняет генератор над исходником в AdhocWorkspace, применяет первый предложенный фикс
// и возвращает изменённый текст. Диагностика и документ используют одни и те же syntax trees,
// поэтому Location из генератора корректно resolves в документе.
internal static class CodeFixVerifier
{
    public static async Task<string> ApplyFirstFixAsync(
        string source, string diagnosticId, string? otherDocumentSource = null)
    {
        var (document, diagnostics) = await PrepareAsync(source, otherDocumentSource).ConfigureAwait(false);
        var diagnostic = diagnostics.First(d => d.Id == diagnosticId);

        var actions = await GetActionsAsync(document, diagnostic).ConfigureAwait(false);

        if (actions.Count == 0)
        {
            throw new InvalidOperationException($"No code fix offered for {diagnosticId}.");
        }

        return await ApplyAsync(document, actions[0]).ConfigureAwait(false);
    }

    public static async Task<IReadOnlyList<string>> GetFixTitlesAsync(string source, string diagnosticId)
    {
        var (document, diagnostics) = await PrepareAsync(source, null).ConfigureAwait(false);
        var diagnostic = diagnostics.First(d => d.Id == diagnosticId);
        var actions = await GetActionsAsync(document, diagnostic).ConfigureAwait(false);

        return [.. actions.Select(a => a.Title)];
    }

    public static async Task<string> ApplyFixByTitleAsync(string source, string diagnosticId, string titleFragment)
    {
        var (document, diagnostics) = await PrepareAsync(source, null).ConfigureAwait(false);
        var diagnostic = diagnostics.First(d => d.Id == diagnosticId);
        var actions = await GetActionsAsync(document, diagnostic).ConfigureAwait(false);

        var action = actions.FirstOrDefault(a => a.Title.Contains(titleFragment, StringComparison.Ordinal))
            ?? throw new InvalidOperationException($"No code fix with title containing '{titleFragment}' for {diagnosticId}.");

        return await ApplyAsync(document, action).ConfigureAwait(false);
    }

    public static async Task<bool> HasFixAsync(string source, string diagnosticId)
    {
        var (document, diagnostics) = await PrepareAsync(source, null).ConfigureAwait(false);
        var diagnostic = diagnostics.FirstOrDefault(d => d.Id == diagnosticId);

        return diagnostic is not null && (await GetActionsAsync(document, diagnostic).ConfigureAwait(false)).Count > 0;
    }

    private static async Task<(Document Document, IReadOnlyList<Diagnostic> Diagnostics)> PrepareAsync(
        string source, string? otherDocumentSource)
    {
        var references = AppDomain.CurrentDomain.GetAssemblies()
            .Where(a => !a.IsDynamic && !string.IsNullOrWhiteSpace(a.Location))
            .Select(a => MetadataReference.CreateFromFile(a.Location))
            .Cast<MetadataReference>()
            .ToList();

        references.AddRange(
            typeof(FusionMapper).Assembly.GetReferencedAssemblies()
                .Select(System.Reflection.Assembly.Load)
                .Select(a => MetadataReference.CreateFromFile(a.Location)));

        using var workspace = new AdhocWorkspace();

        var projectInfo = ProjectInfo.Create(
            ProjectId.CreateNewId(),
            VersionStamp.Create(),
            "CodeFixTest",
            "CodeFixTest",
            LanguageNames.CSharp,
            compilationOptions: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary),
            parseOptions: new CSharpParseOptions(LanguageVersion.Latest),
            metadataReferences: references);

        var project = workspace.AddProject(projectInfo);
        var document = project.AddDocument("Test.cs", SourceText.From(source));

        if (otherDocumentSource is not null)
        {
            document = document.Project.AddDocument("Other.cs", SourceText.From(otherDocumentSource))
                .Project.GetDocument(document.Id)!;
        }

        var compilation = await document.Project.GetCompilationAsync().ConfigureAwait(false)
            ?? throw new InvalidOperationException("Compilation unavailable.");

        var driver = CSharpGeneratorDriver.Create(
            [new FusionMapperInterceptorGenerator().AsSourceGenerator()],
            optionsProvider: new OptionsProvider());

        driver.RunGeneratorsAndUpdateCompilation(compilation, out _, out var diagnostics);

        return (document, diagnostics);
    }

    // IDE консультирует все провайдеры, заявившие этот id (FMAP011 заявляют два) — harness тоже.
    private static async Task<IReadOnlyList<CodeAction>> GetActionsAsync(Document document, Diagnostic diagnostic)
    {
        var actions = new List<CodeAction>();

        foreach (var provider in AllProviders.Where(p => p.FixableDiagnosticIds.Contains(diagnostic.Id)))
        {
            var context = new CodeFixContext(
                document,
                diagnostic,
                (action, _) => actions.Add(action),
                CancellationToken.None);

            await provider.RegisterCodeFixesAsync(context).ConfigureAwait(false);
        }

        return actions;
    }

    private static readonly CodeFixProvider[] AllProviders =
    [
        new IgnoreUnmappedMembersFixProvider(),
        new MapUnmappedMembersFixProvider(),
        new ExplicitPathFixProvider(),
        new UserConversionStubFixProvider(),
        new ConversionSignatureFixProvider()
    ];

    private static async Task<string> ApplyAsync(Document document, CodeAction action)
    {
        var operations = await action.GetOperationsAsync(CancellationToken.None).ConfigureAwait(false);
        var applied = operations.OfType<ApplyChangesOperation>().First();

        var changedProject = applied.ChangedSolution.GetProject(document.Project.Id)!;

        foreach (var changed in changedProject.Documents)
        {
            var original = document.Project.GetDocument(changed.Id);
            var newText = await changed.GetTextAsync().ConfigureAwait(false);

            if (original is null)
            {
                return newText.ToString();
            }

            var oldText = await original.GetTextAsync().ConfigureAwait(false);

            if (!Equals(oldText, newText))
            {
                return newText.ToString();
            }
        }

        throw new InvalidOperationException("The code fix produced no document change.");
    }
}
