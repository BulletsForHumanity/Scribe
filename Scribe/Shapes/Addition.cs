using System;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace Scribe.Shapes;

/// <summary>Where the code of an <see cref="Addition"/> goes.</summary>
internal enum AdditionKind
{
    /// <summary>Into the brackets of an attribute list.</summary>
    Attribute,

    /// <summary>To the front of the base list.</summary>
    BaseType,

    /// <summary>To the end of the base list.</summary>
    Interface,

    /// <summary>To the end of the type.</summary>
    Member,
}

/// <summary>Code that is missing from a type. Type names in it are fully qualified, and the code fix shortens them.</summary>
/// <param name="Kind">Where it goes.</param>
/// <param name="Text">The code.</param>
/// <param name="Shown">What the title of the code fix says is added.</param>
/// <param name="Marker">Metadata name of the attribute or base type, if it is one.</param>
internal sealed record Addition(AdditionKind Kind, string Text, string Shown, string? Marker = null)
{
    /// <summary>The attribute or base type <paramref name="metadataName"/>, with its type arguments.</summary>
    public static Addition Of(AdditionKind kind, string metadataName, params string[] typeArguments)
    {
        var name = metadataName.Replace('+', '.');
        var arity = name.IndexOf('`');
        name = arity < 0 ? name : name.Substring(0, arity);
        const string suffix = "Attribute";
        if (kind == AdditionKind.Attribute && name.EndsWith(suffix, StringComparison.Ordinal))
        {
            name = name.Substring(0, name.Length - suffix.Length);
        }

        var shown = name.Substring(name.LastIndexOf('.') + 1);
        return new Addition(
            kind,
            "global::" + name + List(typeArguments),
            shown + List(typeArguments.Select(ShortName).ToArray()),
            metadataName);
    }

    /// <summary>Put <paramref name="arguments"/> after an attribute.</summary>
    public Addition WithArguments(string arguments, string shown) =>
        this with { Text = Text + "(" + arguments + ")", Shown = Shown + "(" + shown + ")" };

    /// <summary>Data for the code fix that adds this to <paramref name="target"/>, or <see langword="null"/> when it can't.</summary>
    public ImmutableDictionary<string, string?>? ToFix(INamedTypeSymbol target) =>
        target.DeclaringSyntaxReferences.IsEmpty
            ? null
            : FixData.For(
                FixKind.AddMissing,
                target,
                "Add " + (Kind == AdditionKind.Attribute ? "[" + Shown + "]" : Shown) + " to '" + target.Name + "'",
                ("part", Kind.ToString()),
                ("text", Text));

    /// <summary>How code anywhere names <paramref name="type"/>, or <see langword="null"/> for a generic one.</summary>
    public static string? NameOf(INamedTypeSymbol type) =>
        type.IsGenericType || type.ContainingType is { IsGenericType: true }
            ? null
            : type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

    public static string ShortName(string name) =>
        name.Substring(Math.Max(name.LastIndexOf('.'), name.LastIndexOf(':')) + 1);

    private static string List(string[] arguments) =>
        arguments.Length == 0 ? "" : "<" + string.Join(", ", arguments) + ">";
}

/// <summary>What a diagnostic tells the code fix. The keys are read in Scribe.Fixes.</summary>
internal static class FixData
{
    /// <param name="kind">Which code fix.</param>
    /// <param name="target">The type to change, which isn't always the one the diagnostic is on.</param>
    /// <param name="title">What the editor offers.</param>
    /// <param name="values">What else the code fix needs.</param>
    public static ImmutableDictionary<string, string?> For(
        FixKind kind, INamedTypeSymbol? target, string title, params (string Key, string Value)[] values)
    {
        var data = ImmutableDictionary<string, string?>.Empty
            .Add("fixKind", kind.ToString())
            .Add("title", title);
        if (target is not null)
        {
            data = data.Add("target", DocumentationCommentId.CreateDeclarationId(target.OriginalDefinition));
        }

        return data.AddRange(values.Select(static value =>
            new System.Collections.Generic.KeyValuePair<string, string?>(value.Key, value.Value)));
    }
}
