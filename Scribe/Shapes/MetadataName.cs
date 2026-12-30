using System;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;

namespace Scribe;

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

    /// <summary>The part a message shows: <c>IHandler</c> for <c>Shop.IHandler`1</c>.</summary>
    public static string Short(string metadataName)
    {
        var start = metadataName.LastIndexOfAny(['.', '+']) + 1;
        var arity = metadataName.IndexOf('`', start);
        return arity < 0 ? metadataName.Substring(start) : metadataName.Substring(start, arity - start);
    }

    /// <summary><see cref="Short"/> without the <c>Attribute</c> suffix, as it is written in code.</summary>
    public static string ShortAttribute(string metadataName)
    {
        const string suffix = "Attribute";
        var name = Short(metadataName);
        return name.Length > suffix.Length && name.EndsWith(suffix, StringComparison.Ordinal)
            ? name.Substring(0, name.Length - suffix.Length)
            : name;
    }

    /// <summary>
    ///     Whether <paramref name="name"/> names <paramref name="type"/>, which can also be an array, a
    ///     type parameter or a keyword type: <c>System.String</c>, <c>string</c> and <c>int[]</c> all work.
    /// </summary>
    public static bool MatchesType(ITypeSymbol type, string name) =>
        (type is INamedTypeSymbol named && Matches(named, name))
        || string.Equals(
            type.WithNullableAnnotation(NullableAnnotation.None).ToDisplayString(), name, StringComparison.Ordinal);

    /// <summary>
    ///     Whether <paramref name="name"/> names <paramref name="symbol"/>. Besides the metadata
    ///     name, this accepts the C# spelling, with or without type arguments.
    /// </summary>
    public static bool Matches(INamedTypeSymbol symbol, string name)
    {
        // Most types fail here, before any string is built. Keywords, tuples and int? aren't written the
        // way their symbols are called.
        if (name.IndexOf(symbol.Name, StringComparison.Ordinal) < 0
            && !symbol.IsTupleType
            && (symbol.OriginalDefinition.SpecialType == SpecialType.None || !CanBeKeyword(name)))
        {
            return false;
        }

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

    // Such as int or nint. The dot rules out nearly every other name, and int? has a question mark.
    private static bool CanBeKeyword(string name) =>
        name.IndexOf('.') < 0 || name.EndsWith("?", StringComparison.Ordinal);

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
