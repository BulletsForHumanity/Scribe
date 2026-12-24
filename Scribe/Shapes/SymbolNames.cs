using System.Linq;
using Microsoft.CodeAnalysis;

namespace Scribe.Shapes;

/// <summary>The names of a symbol that generators need.</summary>
internal static class SymbolNames
{
    /// <summary>The name to write in generated code. Only types have one that works anywhere.</summary>
    public static string InCode(ISymbol symbol) =>
        symbol is ITypeSymbol
            ? symbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)
            : symbol.ToDisplayString();

    /// <summary>
    ///     The full name with only characters that <c>AddSource</c> accepts. Type parameters and parameters
    ///     stay in it, so <c>Widget</c>, <c>Widget&lt;T&gt;</c> and overloads get different files.
    /// </summary>
    public static string ForFile(ISymbol symbol) =>
        string.Concat(symbol.ToDisplayString().Where(static c => c != '@').Select(static c => c switch
        {
            '<' => '{',
            '>' => '}',
            '.' or ',' or '-' or '_' or ' ' or '(' or ')' or '[' or ']' or '{' or '}' => c,
            _ when char.IsLetterOrDigit(c) => c,
            _ => '_',
        }));
}
