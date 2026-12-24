using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Scribe;

/// <summary>A partial method without a body that the user marked with an attribute, for a generator to fill in.</summary>
/// <param name="Name">The method's name.</param>
/// <param name="ReturnType">A type reference for Quill, or <c>void</c>.</param>
/// <param name="Parameters">The parameters, in order.</param>
/// <param name="Namespace">The namespace, or an empty string.</param>
/// <param name="Types">Headers of the types around it, from the outside in: <c>partial class Setup</c>.</param>
/// <param name="Signature">The whole declaration without a semicolon.</param>
/// <param name="HintName">A file name that no other method gets.</param>
public sealed record MarkedMethod(
    string Name,
    string ReturnType,
    EquatableArray<MethodParameter> Parameters,
    string Namespace,
    EquatableArray<string> Types,
    string Signature,
    string HintName)
{
    // The body belongs to an existing declaration, so names have to be complete and everything that
    // both parts must agree on has to be there.
    private static readonly SymbolDisplayFormat s_type = SymbolDisplayFormat.FullyQualifiedFormat
        .AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    private static readonly SymbolDisplayFormat s_signature = s_type
        .WithMemberOptions(SymbolDisplayMemberOptions.IncludeParameters
            | SymbolDisplayMemberOptions.IncludeType
            | SymbolDisplayMemberOptions.IncludeRef)
        .WithGenericsOptions(SymbolDisplayGenericsOptions.IncludeTypeParameters
            | SymbolDisplayGenericsOptions.IncludeTypeConstraints)
        .WithParameterOptions(SymbolDisplayParameterOptions.IncludeType
            | SymbolDisplayParameterOptions.IncludeName
            | SymbolDisplayParameterOptions.IncludeParamsRefOut
            | SymbolDisplayParameterOptions.IncludeExtensionThis);

    /// <summary>Whether the first parameter is of this type, given as <c>Namespace.Type</c>.</summary>
    public bool Takes(string typeName) =>
        Parameters.Count > 0 && Parameters[0].Type.Replace("@", "") == "global::" + typeName;

    internal static MarkedMethod? From(IMethodSymbol method, SyntaxNode node)
    {
        if (node is not MethodDeclarationSyntax { Body: null, ExpressionBody: null } declaration
            || !declaration.Modifiers.Any(SyntaxKind.PartialKeyword)
            || method.PartialImplementationPart is not null)
        {
            return null;
        }

        var space = method.ContainingNamespace is { IsGlobalNamespace: false } found ? found.ToDisplayString() : "";
        return new MarkedMethod(
            method.Name,
            Marked(method.ReturnType.ToDisplayParts(s_type)),
            EquatableArray.From(method.Parameters.Select(static parameter =>
                new MethodParameter(parameter.Name, Marked(parameter.Type.ToDisplayParts(s_type))))),
            space,
            EquatableArray.From(TypesAround(method.ContainingType)),
            declaration.Modifiers + " " + Marked(method.ToDisplayParts(s_signature)),
            HintNameOf(method));
    }

    /// <summary>Headers of <paramref name="type"/> and the types around it, from the outside in.</summary>
    internal static IEnumerable<string> TypesAround(INamedTypeSymbol? type)
    {
        var types = new Stack<string>();
        for (; type is not null; type = type.ContainingType)
        {
            types.Push("partial " + Keyword(type) + " " + type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat));
        }

        return types;
    }

    // Overloads differ in their parameters, and file names on Windows and macOS ignore case.
    private static string HintNameOf(IMethodSymbol method)
    {
        var id = method.GetDocumentationCommentId() ?? method.ToDisplayString();
        var hash = 2166136261u;
        foreach (var c in id)
        {
            hash = unchecked((hash ^ c) * 16777619u);
        }

        return method.ContainingType.Name + "." + method.Name + "." + hash.ToString("x8", System.Globalization.CultureInfo.InvariantCulture) + ".g.cs";
    }

    private static string Keyword(INamedTypeSymbol type) =>
        (type.IsRecord, type.TypeKind) switch
        {
            (true, TypeKind.Struct) => "record struct",
            (true, _) => "record",
            (_, TypeKind.Struct) => "struct",
            (_, TypeKind.Interface) => "interface",
            _ => "class",
        };

    // Marks the outermost type of each reference, so Quill shortens it.
    internal static string Marked(System.Collections.Immutable.ImmutableArray<SymbolDisplayPart> parts)
    {
        var text = new StringBuilder();
        foreach (var part in parts)
        {
            if (part.Symbol is INamedTypeSymbol { ContainingType: null, ContainingNamespace.IsGlobalNamespace: false }
                && text.Length > 0 && text[text.Length - 1] == '.')
            {
                text.Append('@');
            }

            text.Append(part.ToString());
        }

        return text.ToString();
    }
}

/// <summary>A parameter of a <see cref="MarkedMethod"/>.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Type">A type reference for Quill.</param>
public sealed record MethodParameter(string Name, string Type);
