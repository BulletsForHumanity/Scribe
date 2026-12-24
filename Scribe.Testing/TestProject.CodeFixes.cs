using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Scribe.Testing;

public sealed partial class TestProject
{
    /// <summary>
    ///     Apply a code fix to the first diagnostic it can fix, and return the changed project.
    /// </summary>
    /// <param name="fix">The code fix.</param>
    /// <param name="analyzer">
    ///     Reports the diagnostic. Leave it out for a fix of a compiler error, and call
    ///     <see cref="AllowingCompilerErrors"/>.
    /// </param>
    /// <param name="title">The title of the action to take, when the fix offers several.</param>
    /// <remarks>Marks are gone from the result, so analyzing it shows what the fix left over.</remarks>
    /// <exception cref="TestFailedException">
    ///     There is nothing to fix, no such action, or several actions and no <paramref name="title"/>.
    /// </exception>
    public async Task<TestProject> FixAsync(
        CodeFixProvider fix, DiagnosticAnalyzer? analyzer = null, string? title = null)
    {
        ArgumentNullException.ThrowIfNull(fix);
        using var workspace = new AdhocWorkspace();
        var project = Open(workspace);
        var diagnostics = await FixableAsync(project, fix, analyzer).ConfigureAwait(false);
        var action = await ChooseAsync(project, fix, diagnostics, title).ConfigureAwait(false);
        return await ApplyAsync(project, action).ConfigureAwait(false);
    }

    /// <summary>
    ///     Run the code fix's Fix All on the whole project, as <c>dotnet format</c> and the editor do,
    ///     and return the changed project.
    /// </summary>
    /// <param name="fix">The code fix.</param>
    /// <param name="analyzer">Reports the diagnostics. Leave it out for a fix of a compiler error.</param>
    /// <param name="title">The title of the action to take, when the fix offers several.</param>
    /// <exception cref="TestFailedException">The code fix has no Fix All, or there is nothing to fix.</exception>
    public async Task<TestProject> FixAllAsync(
        CodeFixProvider fix, DiagnosticAnalyzer? analyzer = null, string? title = null)
    {
        ArgumentNullException.ThrowIfNull(fix);
        var fixAll = fix.GetFixAllProvider()
            ?? throw new TestFailedException("The code fix has no Fix All provider.");

        using var workspace = new AdhocWorkspace();
        var project = Open(workspace);
        var diagnostics = await FixableAsync(project, fix, analyzer).ConfigureAwait(false);
        var chosen = await ChooseAsync(project, fix, diagnostics, title).ConfigureAwait(false);
        var action = await fixAll.GetFixAsync(new FixAllContext(
                project,
                fix,
                FixAllScope.Project,
                chosen.EquivalenceKey,
                diagnostics.Select(static d => d.Id).Distinct(),
                new KnownDiagnostics(diagnostics),
                CancellationToken.None))
            .ConfigureAwait(false)
            ?? throw new TestFailedException("Fix All changed nothing.");
        return await ApplyAsync(project, action).ConfigureAwait(false);
    }

    private Project Open(AdhocWorkspace workspace)
    {
        var project = workspace.AddProject(ProjectInfo.Create(
            ProjectId.CreateNewId(),
            VersionStamp.Create(),
            _assemblyName,
            _assemblyName,
            LanguageNames.CSharp,
            compilationOptions: CompilationOptions,
            parseOptions: ParseOptions,
            metadataReferences: _references));
        foreach (var file in _files)
        {
            project = project.AddDocument(file.Path, file.ToSourceText(), filePath: file.Path).Project;
        }

        return project;
    }

    private async Task<ImmutableArray<Diagnostic>> FixableAsync(
        Project project, CodeFixProvider fix, DiagnosticAnalyzer? analyzer)
    {
        var compilation = (await project.GetCompilationAsync().ConfigureAwait(false))!;
        ThrowOnUnexpectedCompilerErrors(compilation);

        var reported = analyzer is null
            ? compilation.GetDiagnostics()
            : await AnalyzeAsync(compilation, [analyzer]).ConfigureAwait(false);
        var fixable = reported
            .Where(diagnostic => diagnostic.Location.IsInSource && fix.FixableDiagnosticIds.Contains(diagnostic.Id))
            .ToImmutableArray();
        return !fixable.IsEmpty
            ? fixable
            : throw new TestFailedException(
                $"There is nothing to fix. The code fix handles {string.Join(", ", fix.FixableDiagnosticIds)}, "
                + "and these were reported:" + Environment.NewLine
                + string.Join(Environment.NewLine, reported.Select(CompilerErrors.Describe)));
    }

    // The first diagnostic with an action decides. Some rules have no fix.
    private static async Task<CodeAction> ChooseAsync(
        Project project, CodeFixProvider fix, ImmutableArray<Diagnostic> diagnostics, string? title)
    {
        var actions = new List<CodeAction>();
        var matching = actions;
        var diagnostic = diagnostics[0];
        foreach (var candidate in diagnostics)
        {
            var document = project.GetDocument(candidate.Location.SourceTree)!;
            var offered = new List<CodeAction>();
            await fix.RegisterCodeFixesAsync(new CodeFixContext(
                    document, candidate, (action, _) => offered.Add(action), CancellationToken.None))
                .ConfigureAwait(false);
            actions.AddRange(offered);
            matching = title is null ? offered : offered.FindAll(action => action.Title == title);
            if (matching.Count > 0)
            {
                diagnostic = candidate;
                break;
            }
        }

        return matching.Count == 1
            ? matching[0]
            : throw new TestFailedException(
                (title is null
                    ? $"Expected one action for {diagnostic.Id}, but there are {actions.Count}."
                    : $"Expected one action '{title}' for {diagnostic.Id}, but there are {matching.Count}.")
                + " Offered: " + string.Join(", ", actions.Select(static action => $"'{action.Title}'")));
    }

    private async Task<TestProject> ApplyAsync(Project before, CodeAction action)
    {
        var operations = await action.GetOperationsAsync(CancellationToken.None).ConfigureAwait(false);
        var solution = operations.OfType<ApplyChangesOperation>().Single().ChangedSolution;
        var files = ImmutableArray.CreateBuilder<TestFile>();
        foreach (var document in solution.GetProject(before.Id)!.Documents)
        {
            var text = await document.GetTextAsync().ConfigureAwait(false);
            files.Add(new TestFile(document.FilePath ?? document.Name, text.ToString(), []));
        }

        return With(files: files.ToImmutable());
    }

    private sealed class KnownDiagnostics(ImmutableArray<Diagnostic> diagnostics)
        : FixAllContext.DiagnosticProvider
    {
        public override Task<IEnumerable<Diagnostic>> GetAllDiagnosticsAsync(
            Project project, CancellationToken cancellationToken) =>
            Task.FromResult<IEnumerable<Diagnostic>>(diagnostics);

        public override async Task<IEnumerable<Diagnostic>> GetDocumentDiagnosticsAsync(
            Document document, CancellationToken cancellationToken)
        {
            var tree = await document.GetSyntaxTreeAsync(cancellationToken).ConfigureAwait(false);
            return diagnostics.Where(diagnostic => diagnostic.Location.SourceTree == tree);
        }

        public override Task<IEnumerable<Diagnostic>> GetProjectDiagnosticsAsync(
            Project project, CancellationToken cancellationToken) =>
            Task.FromResult<IEnumerable<Diagnostic>>([]);
    }
}
