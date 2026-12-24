using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Scribe.Fixes;

/// <summary>One kind of repair.</summary>
internal interface IShapeFix
{
    /// <summary>What the editor offers, or <see langword="null"/> when this diagnostic can't be fixed.</summary>
    string? Title(Diagnostic diagnostic, SyntaxNode node);

    /// <summary>
    ///     Apply the fix to <paramref name="document"/>'s solution. Without anything to do, for example because
    ///     an earlier fix did it, return that solution unchanged.
    /// </summary>
    Task<Solution> FixAsync(Document document, SyntaxNode node, Diagnostic diagnostic, CancellationToken ct);
}

/// <summary>A repair that only changes the declaration the diagnostic is on.</summary>
/// <param name="title">What the editor offers.</param>
/// <param name="edit">Returns the changed declaration, or the same one when it can't be fixed.</param>
internal sealed class DeclarationFix(
    Func<Diagnostic, string?> title,
    Func<MemberDeclarationSyntax, Diagnostic, MemberDeclarationSyntax> edit) : IShapeFix
{
    public string? Title(Diagnostic diagnostic, SyntaxNode node) =>
        title(diagnostic) is { } text
        && DeclarationOf(node) is { } declaration
        && edit(declaration, diagnostic) != declaration
            ? text
            : null;

    public async Task<Solution> FixAsync(
        Document document, SyntaxNode node, Diagnostic diagnostic, CancellationToken ct)
    {
        var root = await document.GetSyntaxRootAsync(ct).ConfigureAwait(false);
        return root is null || DeclarationOf(node) is not { } declaration
            ? document.Project.Solution
            : document.WithSyntaxRoot(root.ReplaceNode(declaration, edit(declaration, diagnostic))).Project.Solution;
    }

    /// <summary>The type or member that a diagnostic is about. Parameters have no declaration of their own.</summary>
    public static MemberDeclarationSyntax? DeclarationOf(SyntaxNode node) =>
        node.AncestorsAndSelf().FirstOrDefault(static ancestor =>
            ancestor is MemberDeclarationSyntax or ParameterSyntax or TypeParameterSyntax) as MemberDeclarationSyntax;
}
