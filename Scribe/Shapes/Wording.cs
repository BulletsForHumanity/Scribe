using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace Scribe.Shapes;

/// <summary>Names of symbols and shapes in diagnostic messages.</summary>
internal static class Wording
{
    /// <summary>A symbol's name as people write it. A constructor is called like its type.</summary>
    public static string NameOf(ISymbol symbol) =>
        symbol is IMethodSymbol { MethodKind: MethodKind.Constructor or MethodKind.StaticConstructor } constructor
            ? constructor.ContainingType.Name
            : symbol is IPropertySymbol { IsIndexer: true } ? "this[]" : symbol.Name;

    /// <summary>A noun and what the markers say about it, such as <c>methods with [Applies]</c>.</summary>
    public static string Describe(string noun, IEnumerable<SymbolFilter> filters, bool plural) =>
        string.Join(
            " ",
            new[] { Noun(noun, plural) }.Concat(
                filters.Where(static filter => filter.Phrase is not null).Select(static filter => filter.Phrase!)));

    public static string WithArticle(string description) =>
        ("aeiouAEIOU".IndexOf(description[0]) < 0 ? "a " : "an ") + description;

    public static string Noun(string noun, bool plural) =>
        !plural ? noun
        : noun.EndsWith("y", StringComparison.Ordinal) ? noun.Substring(0, noun.Length - 1) + "ies"
        : noun.EndsWith("s", StringComparison.Ordinal) ? noun + "es"
        : noun + "s";
}
