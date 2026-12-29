using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Scribe;

/// <summary>
///     Finds types that may inherit from a given type, by reading only syntax. Loading the symbol of every
///     type is what makes a generator slow while someone types, so symbols are loaded just for the
///     candidates found here.
/// </summary>
/// <remarks>
///     It follows names, not types: a base list that says <c>IWidget</c> is a candidate even when it
///     means another <c>IWidget</c>. The caller checks each candidate's symbol. It must never miss
///     one, which is why aliases count as types too.
/// </remarks>
internal static class BaseListIndex
{
    private static readonly ConditionalWeakTable<SyntaxTree, Entries> s_entries = new();

    /// <summary>
    ///     Whether names in base lists are enough to find every type that inherits from
    ///     <paramref name="baseType"/>. They aren't for framework types, because the compiler adds some of
    ///     them itself, such as <c>IEquatable</c> to a record.
    /// </summary>
    public static bool CanFind(string baseType) => !baseType.StartsWith("System.", StringComparison.Ordinal);

    /// <summary>The names in one file. Shapes share them, so a file is read once per edit.</summary>
    public static EquatableArray<Entry> Read(SyntaxTree tree, CancellationToken ct)
    {
        if (s_entries.TryGetValue(tree, out var known))
        {
            return known.Items;
        }

        var items = EquatableArray.From(tree.GetRoot(ct)
            .DescendantNodes(static node =>
                node is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax or TypeDeclarationSyntax)
            .Select(ToEntry)
            .Where(static entry => entry is not null)
            .Select(static entry => entry!));
        return s_entries.GetValue(tree, _ => new Entries(items)).Items;
    }

    /// <summary>
    ///     Metadata names of the types whose base list leads to one of <paramref name="names"/>, directly
    ///     or through other types.
    /// </summary>
    public static EquatableArray<string> Follow(
        ImmutableArray<EquatableArray<Entry>> files, IEnumerable<string> names, CancellationToken ct)
    {
        var byBase = files.SelectMany(static file => file)
            .SelectMany(static entry => entry.Bases, static (entry, name) => (entry, name))
            .ToLookup(static pair => pair.name, static pair => pair.entry, StringComparer.Ordinal);

        var seen = new HashSet<string>(names, StringComparer.Ordinal);
        var queue = new Queue<string>(seen);
        var found = new HashSet<string>(StringComparer.Ordinal);
        while (queue.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            foreach (var entry in byBase[queue.Dequeue()])
            {
                if (entry.MetadataName is { } metadataName)
                {
                    found.Add(metadataName);
                }

                if (seen.Add(entry.Name))
                {
                    queue.Enqueue(entry.Name);
                }
            }
        }

        return EquatableArray.From(found.OrderBy(static name => name, StringComparer.Ordinal));
    }

    /// <summary>The types that <paramref name="metadataName"/> names in this project.</summary>
    public static IEnumerable<INamedTypeSymbol> Find(IAssemblySymbol assembly, string metadataName)
    {
        if (assembly.GetTypeByMetadataName(metadataName) is { } type)
        {
            return [type];
        }

        // The compiler gives a file-local type another name.
        var nested = metadataName.Split('+');
        var dot = nested[0].LastIndexOf('.');
        INamespaceSymbol? ns = assembly.GlobalNamespace;
        foreach (var part in dot < 0 ? [] : nested[0].Substring(0, dot).Split('.'))
        {
            ns = ns?.GetNamespaceMembers().FirstOrDefault(member => member.Name == part);
        }

        var types = Named(ns, nested[0].Substring(dot + 1));
        return nested.Skip(1).Aggregate(types, static (outer, name) => outer.SelectMany(type => Named(type, name)));

        static IEnumerable<INamedTypeSymbol> Named(INamespaceOrTypeSymbol? container, string name)
        {
            var arity = name.IndexOf('`');
            return container is null ? ImmutableArray<INamedTypeSymbol>.Empty
                : arity < 0 ? container.GetTypeMembers(name, 0)
                : container.GetTypeMembers(
                    name.Substring(0, arity),
                    int.Parse(name.Substring(arity + 1), System.Globalization.CultureInfo.InvariantCulture));
        }
    }

    private static Entry? ToEntry(SyntaxNode node) =>
        node switch
        {
            TypeDeclarationSyntax { BaseList.Types: var bases } type => new Entry(
                MetadataNameOf(type),
                type.Identifier.ValueText,
                EquatableArray.From(bases.Select(static entry => NameOf(entry.Type)))),
            UsingDirectiveSyntax { Alias.Name: var alias, NamespaceOrType: TypeSyntax target } => new Entry(
                null, alias.Identifier.ValueText, EquatableArray.Create(NameOf(target))),
            _ => null,
        };

    /// <summary>The last name in <paramref name="type"/>, as it is written, without type arguments.</summary>
    internal static string NameOf(TypeSyntax type) =>
        type switch
        {
            SimpleNameSyntax name => name.Identifier.ValueText,
            QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText,
            AliasQualifiedNameSyntax alias => alias.Name.Identifier.ValueText,
            _ => "",
        };

    private static string MetadataNameOf(TypeDeclarationSyntax type)
    {
        var name = WithArity(type);
        for (var outer = type.Parent; outer is not null; outer = outer.Parent)
        {
            name = outer switch
            {
                TypeDeclarationSyntax declaration => WithArity(declaration) + "+" + name,
                BaseNamespaceDeclarationSyntax ns => NamespaceOf(ns) + "." + name,
                _ => name,
            };
        }

        return name;
    }

    private static string WithArity(TypeDeclarationSyntax type) =>
        type.TypeParameterList is { Parameters.Count: var count and > 0 }
            ? type.Identifier.ValueText + "`" + count.ToString(System.Globalization.CultureInfo.InvariantCulture)
            : type.Identifier.ValueText;

    // From the tokens, because a name can be escaped (@class) or have spaces in it.
    private static string NamespaceOf(BaseNamespaceDeclarationSyntax ns) =>
        string.Concat(ns.Name.DescendantTokens().Select(static token => token.ValueText));

    /// <summary>A type with a base list, or a <c>using</c> alias, which has no metadata name.</summary>
    internal sealed record Entry(string? MetadataName, string Name, EquatableArray<string> Bases);

    private sealed class Entries(EquatableArray<Entry> items)
    {
        public EquatableArray<Entry> Items { get; } = items;
    }
}
