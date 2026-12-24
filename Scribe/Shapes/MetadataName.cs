using System;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;

namespace Scribe.Shapes;

/// <summary>
///     Compares symbols with the names callers write, so every check and filter accepts the
///     same spelling. The canonical form is the CLR metadata name: <c>Ns.Outer+Widget`1</c>.
/// </summary>
internal static class MetadataName
{
    /// <summary>Metadata name of <paramref name="type"/>, without type arguments.</summary>
    public static string Of(Type type) =>
        (type.IsGenericType ? type.GetGenericTypeDefinition() : type).FullName!;

    /// <summary>Metadata name of <paramref name="symbol"/>, without type arguments.</summary>
    public static string Of(INamedTypeSymbol symbol)
    {
        if (symbol.ContainingType is { } outer)
        {
            return Of(outer) + "+" + symbol.MetadataName;
        }

        var ns = symbol.ContainingNamespace;
        return ns is null || ns.IsGlobalNamespace
            ? symbol.MetadataName
            : ns.ToDisplayString() + "." + symbol.MetadataName;
    }

    /// <summary>
    ///     Whether <paramref name="name"/> names <paramref name="symbol"/>. Besides the metadata
    ///     name, this accepts the C# spelling, with or without type arguments.
    /// </summary>
    public static bool Matches(INamedTypeSymbol symbol, string name)
    {
        if (string.Equals(Of(symbol), name, StringComparison.Ordinal))
        {
            return true;
        }

        var display = symbol.ToDisplayString();
        if (string.Equals(display, name, StringComparison.Ordinal))
        {
            return true;
        }

        var bracket = display.IndexOf('<');
        return bracket > 0
            && bracket == name.Length
            && string.CompareOrdinal(display, 0, name, 0, bracket) == 0;
    }

    /// <summary>Whether <paramref name="symbol"/> carries an attribute that <paramref name="name"/> names.</summary>
    public static bool HasAttribute(ISymbol symbol, string name)
    {
        foreach (var attribute in symbol.GetAttributes())
        {
            if (attribute.AttributeClass is { } attributeClass && Matches(attributeClass, name))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    ///     Every type visible to <paramref name="compilation"/> with this metadata name. More than
    ///     one when several references define it; empty when none does.
    /// </summary>
    public static ImmutableArray<INamedTypeSymbol> Resolve(Compilation compilation, string metadataName) =>
        compilation.GetTypeByMetadataName(metadataName) is { } single
            ? ImmutableArray.Create(single)
            : compilation.GetTypesByMetadataName(metadataName);
}
