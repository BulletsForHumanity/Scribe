using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;

namespace Scribe.Fixes;

/// <summary>
///     Repairs what a <see cref="ShapeAnalyzer"/> with the same rules reports. Derive from it to ship code fixes.
/// </summary>
/// <remarks>
///     When the rules say what a named type has to look like, there is also a fix for a type that doesn't
///     exist yet: it creates one that follows the rules.
/// </remarks>
/// <example>
///     <code>
///         [ExportCodeFixProvider(LanguageNames.CSharp), Shared]
///         public sealed class WidgetFixes() : ShapeCodeFixProvider(WidgetRules.All);
///     </code>
/// </example>
public class ShapeCodeFixProvider : CodeFixProvider
{
    private readonly ShapeFixes _fixes;

    /// <summary>Create code fixes.</summary>
    /// <param name="rules">A shape, a relation or a <see cref="ShapeSet"/>. Pass the same one as to the analyzer.</param>
    /// <param name="customFixes">Your own fixes, by the tag that their rules name.</param>
    public ShapeCodeFixProvider(RuleSource rules, params (string Tag, IShapeCustomFix Fix)[] customFixes) =>
        _fixes = new ShapeFixes(rules ?? throw new ArgumentNullException(nameof(rules)), customFixes);

    /// <summary>Create code fixes for several shapes, relations or sets.</summary>
    /// <param name="rules">The same ones as in the analyzer.</param>
    public ShapeCodeFixProvider(params RuleSource[] rules)
        : this(new ShapeSet(rules))
    {
    }

    /// <inheritdoc/>
    public sealed override ImmutableArray<string> FixableDiagnosticIds => _fixes.Ids;

    /// <inheritdoc/>
    public sealed override FixAllProvider GetFixAllProvider() => new ShapeFixAllProvider(_fixes);

    /// <inheritdoc/>
    public sealed override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return;
        }

        foreach (var diagnostic in context.Diagnostics)
        {
            var node = root.FindNode(diagnostic.Location.SourceSpan, getInnermostNodeForTie: true);
            if (!await FixLimits.AllowAsync(context.Document, node, diagnostic, context.CancellationToken).ConfigureAwait(false))
            {
                continue;
            }

            foreach (var (fix, key) in _fixes.AllFor(diagnostic))
            {
                if (fix.Title(diagnostic, node) is not { } title
                    || (diagnostic.Id == ShapeFixes.MissingType
                        && await ((CreateTypeFix)fix).FindDraftAsync(context.Document, node, context.CancellationToken)
                            .ConfigureAwait(false) is null))
                {
                    continue;
                }

                context.RegisterCodeFix(
                    CodeAction.Create(title, ct => fix.FixAsync(context.Document, node, diagnostic, ct), key),
                    diagnostic);
            }
        }
    }
}
