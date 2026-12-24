using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;

namespace Scribe.Shapes;

/// <summary>
///     A place that names a type of a known shape. When the named type doesn't exist yet, a code fix knows
///     from this what to create.
/// </summary>
/// <param name="Carrier">What the place is in, or <see langword="null"/> for anything with that place.</param>
/// <param name="Path">Where the type is named.</param>
/// <param name="Target">What the type has to look like.</param>
internal sealed record ExpectedType(Shape? Carrier, ReferencePath Path, TypeShape Target)
{
    /// <summary>Whether <paramref name="symbol"/> names the missing type <paramref name="name"/> here.</summary>
    public bool Names(ISymbol symbol, string name, Compilation compilation, CancellationToken ct) =>
        Carrier?.Definition.AppliesTo(symbol, compilation) != false
        && Path.Find(symbol, ct).Any(reference =>
            reference.Type is INamedTypeSymbol { TypeKind: TypeKind.Error, Arity: 0 } type && type.Name == name);
}

/// <summary>Writes the first draft of a type that matches a shape.</summary>
internal static class TypeDraft
{
    private static readonly (TypeKinds Kind, string Keyword)[] s_kinds =
    [
        (TypeKinds.Class, "class"),
        (TypeKinds.Record, "record"),
        (TypeKinds.Interface, "interface"),
        (TypeKinds.Struct, "struct"),
        (TypeKinds.RecordStruct, "record struct"),
        (TypeKinds.Enum, "enum"),
    ];

    /// <summary>
    ///     A declaration with the markers of <paramref name="rules"/>, without an accessibility. The code fix
    ///     brings it in line with the rules. <see langword="null"/> when a marker needs type arguments that
    ///     nobody knows.
    /// </summary>
    /// <param name="rules">The markers.</param>
    /// <param name="name">Name of the new type.</param>
    /// <param name="known">Parts whose type arguments are known.</param>
    public static string? Write(ShapeRules rules, string name, params Addition[] known)
    {
        var keyword = s_kinds.FirstOrDefault(entry => (rules.Kinds & entry.Kind) != 0).Keyword;
        var parts = known.ToList();
        foreach (var part in rules.Filters.Select(static filter => filter.Part).Where(static part => part is not null))
        {
            if (parts.Any(other => other.Marker == part!.Marker))
            {
                continue;
            }

            if (part!.Marker!.Contains('`'))
            {
                return null;
            }

            parts.Add(part);
        }

        var bases = parts.Where(static part => part.Kind is AdditionKind.BaseType or AdditionKind.Interface)
            .OrderBy(static part => part.Kind)
            .Select(static part => part.Text)
            .ToList();
        return keyword is null
            ? null
            : string.Concat(parts.Where(static part => part.Kind == AdditionKind.Attribute)
                .Select(static part => "[" + part.Text + "]\n"))
            + keyword + " " + name
            + (bases.Count == 0 ? "" : " : " + string.Join(", ", bases))
            + "\n{\n}";
    }

    /// <summary>
    ///     A name for a new match of <paramref name="shape"/> that belongs to <paramref name="owner"/>:
    ///     <c>AddHandler</c> for a handler of <c>Add</c>.
    /// </summary>
    public static string NameFor(TypeShape shape, INamedTypeSymbol owner)
    {
        var words = shape.Label.Name;
        if (words is null)
        {
            var marker = MetadataName.Short(shape.Rules.MarkerTypes.FirstOrDefault() ?? "Type");
            words = marker.Length > 2 && marker[0] == 'I' && char.IsUpper(marker[1]) ? marker.Substring(1) : marker;
        }

        return owner.Name + string.Concat(words.Split(' ', '-')
            .Where(static word => word.Length > 0)
            .Select(static word => char.ToUpperInvariant(word[0]) + word.Substring(1)));
    }
}
