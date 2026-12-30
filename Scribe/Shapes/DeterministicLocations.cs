using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Scribe;

/// <summary>
///     Picks a deterministic primary <see cref="Location"/> or
///     <see cref="SyntaxReference"/> for a symbol. Necessary because
///     <c>ISymbol.Locations[0]</c> and <c>ISymbol.DeclaringSyntaxReferences[0]</c>
///     do not guarantee a stable ordering across partial declarations —
///     the same type declared in two files may yield different "first"
///     references depending on compilation ordering. Ordering by
///     <see cref="SyntaxTree.FilePath"/> then <see cref="Microsoft.CodeAnalysis.Text.TextSpan.Start"/>
///     produces a stable anchor so diagnostic squiggles land on a predictable
///     declaration. Of a partial type, a declaration that the user wrote comes before a generated one, because
///     the compiler drops what is reported in generated code. After that, the declaration with attributes comes
///     first, and then one with a base list, because that is where authors look for what the type is.
/// </summary>
internal static class DeterministicLocations
{
    public static Location? PrimaryLocation(ISymbol symbol)
    {
        var reference = PrimaryReference(symbol);
        if (reference is not null)
        {
            return Location.Create(reference.SyntaxTree, reference.Span);
        }

        var locations = symbol.Locations;
        if (locations.Length == 0)
        {
            return null;
        }

        if (locations.Length == 1)
        {
            return locations[0];
        }

        Location? best = null;
        foreach (var candidate in locations)
        {
            if (best is null || CompareLocations(candidate, best) < 0)
            {
                best = candidate;
            }
        }

        return best;
    }

    public static Location PrimaryLocationOrNone(ISymbol symbol)
        => PrimaryLocation(symbol) ?? Location.None;

    public static SyntaxReference? PrimaryReference(ISymbol symbol) => First(symbol, preferWritten: true);

    private static SyntaxReference? First(ISymbol symbol, bool preferWritten)
    {
        var refs = symbol.DeclaringSyntaxReferences;
        if (refs.Length == 0)
        {
            return null;
        }

        if (refs.Length == 1)
        {
            return refs[0];
        }

        var options = preferWritten ? GeneratedCode.OptionsOf(symbol) : null;
        var best = refs[0];
        var bestRank = RankOf(best);
        for (var i = 1; i < refs.Length; i++)
        {
            var rank = RankOf(refs[i]);
            if (rank < bestRank || (rank == bestRank && CompareReferences(refs[i], best) < 0))
            {
                best = refs[i];
                bestRank = rank;
            }
        }

        return best;

        int RankOf(SyntaxReference reference) =>
            Rank(reference) + (preferWritten && GeneratedCode.Contains(reference.SyntaxTree, options) ? GeneratedRank : 0);
    }

    /// <summary>
    ///     Whether <paramref name="node"/> is the declaration that speaks for
    ///     <paramref name="symbol"/>. A type split across partial declarations is visited once
    ///     per declaration; keeping only the primary one yields a single row per type. Generated
    ///     declarations count like others here: a generator may be shown only the one with the attribute or base list.
    /// </summary>
    public static bool IsPrimaryDeclaration(ISymbol symbol, SyntaxNode node)
    {
        var primary = First(symbol, preferWritten: false);
        return primary is null || Refers(primary, node);
    }

    /// <summary>
    ///     As <see cref="IsPrimaryDeclaration"/>, but considers only the declarations carrying
    ///     <paramref name="attributeClass"/> — the others are never visited by
    ///     <c>ForAttributeWithMetadataName</c>.
    /// </summary>
    public static bool IsPrimaryAttributedDeclaration(
        ISymbol symbol, SyntaxNode node, INamedTypeSymbol attributeClass)
    {
        // A field or event is declared by its name, below the declaration with the attributes.
        var declaration = node is VariableDeclaratorSyntax { Parent.Parent: { } parent } ? parent : node;
        SyntaxReference? best = null;
        foreach (var attribute in symbol.GetAttributes())
        {
            if (attribute.ApplicationSyntaxReference is not { } application
                || !SymbolEqualityComparer.Default.Equals(
                    attribute.AttributeClass?.OriginalDefinition, attributeClass.OriginalDefinition))
            {
                continue;
            }

            if (best is null || CompareReferences(application, best) < 0)
            {
                best = application;
            }
        }

        return best is null || (best.SyntaxTree == node.SyntaxTree && declaration.Span.Contains(best.Span));
    }

    // More than any other rank, so that a generated declaration comes last.
    private const int GeneratedRank = 3;

    private static int Rank(SyntaxReference reference) =>
        reference.GetSyntax() switch
        {
            BaseTypeDeclarationSyntax { AttributeLists.Count: > 0 } => 0,
            BaseTypeDeclarationSyntax { BaseList: not null } => 1,
            _ => 2,
        };

    private static bool Refers(SyntaxReference reference, SyntaxNode node) =>
        reference.SyntaxTree == node.SyntaxTree && reference.Span == node.Span;

    private static int CompareReferences(SyntaxReference x, SyntaxReference y)
    {
        var fileCmp = string.CompareOrdinal(x.SyntaxTree.FilePath, y.SyntaxTree.FilePath);
        return fileCmp != 0 ? fileCmp : x.Span.Start.CompareTo(y.Span.Start);
    }

    private static int CompareLocations(Location x, Location y)
    {
        var xPath = x.SourceTree?.FilePath ?? string.Empty;
        var yPath = y.SourceTree?.FilePath ?? string.Empty;
        var fileCmp = string.CompareOrdinal(xPath, yPath);
        return fileCmp != 0 ? fileCmp : x.SourceSpan.Start.CompareTo(y.SourceSpan.Start);
    }
}
