using System.Linq;
using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;

namespace Scribe;

/// <summary>The names of a symbol that generators need.</summary>
internal static class SymbolNames
{
    private static readonly ConditionalWeakTable<INamespaceOrTypeSymbol, HashSet<string>> s_alikeNames = new();

    /// <summary>The name to write in generated code. Only types have one that works anywhere.</summary>
    public static string InCode(ISymbol symbol) =>
        symbol is ITypeSymbol
            ? symbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)
            : Display(symbol);

    // The full name of an assembly has its version in it.
    private static string Display(ISymbol symbol) =>
        symbol is IAssemblySymbol ? symbol.Name : symbol.ToDisplayString();

    /// <summary>
    ///     The full name with only characters that <c>AddSource</c> accepts. Type parameters and parameters
    ///     stay in it, so <c>Widget</c>, <c>Widget&lt;T&gt;</c> and overloads get different files. File names
    ///     ignore case, so <c>Id</c> and <c>ID</c> get a number as well.
    /// </summary>
    public static string ForFile(ISymbol symbol) =>
        InFileName(symbol) + (HasNameAlike(symbol) ? "." + StableHash.Of(symbol.ToDisplayString()) : "");

    private static bool HasNameAlike(ISymbol symbol)
    {
        for (var inner = symbol; inner.ContainingSymbol is INamespaceOrTypeSymbol outer; inner = outer)
        {
            if (s_alikeNames.GetValue(outer, FindNamesAlike).Contains(inner.Name))
            {
                return true;
            }
        }

        return false;
    }

    private static HashSet<string> FindNamesAlike(INamespaceOrTypeSymbol outer) =>
        new(outer.GetMembers().Select(static member => member.Name).Distinct()
            .GroupBy(static name => name, StringComparer.OrdinalIgnoreCase)
            .Where(static alike => alike.Skip(1).Any())
            .SelectMany(static alike => alike), StringComparer.Ordinal);

    private static string InFileName(ISymbol symbol) =>
        string.Concat(Display(symbol).Where(static c => c != '@').Select(static c => c switch
        {
            '<' => '{',
            '>' => '}',
            '.' or ',' or '-' or '_' or ' ' or '(' or ')' or '[' or ']' or '{' or '}' => c,
            _ when char.IsLetterOrDigit(c) => c,
            _ => '_',
        }));
}
