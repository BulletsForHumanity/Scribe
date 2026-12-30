using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Scribe;

/// <summary>A partial method without a body that the user marked with an attribute, for a generator to fill in.</summary>
/// <param name="Name">The method's name.</param>
/// <param name="ReturnType">The complete name of the type, or <c>void</c>.</param>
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

    /// <summary>Names that already mean something where the body goes.</summary>
    internal EquatableArray<string> NamesAround { get; init; }

    /// <summary>Whether the first parameter is of this type, given as <c>Namespace.Type</c>.</summary>
    public bool Takes(string typeName) =>
        Parameters.Count > 0 && Parameters[0].Type == "global::" + typeName;

    internal static MarkedMethod? From(IMethodSymbol method, SyntaxNode node, string attribute)
    {
        if (node is not MethodDeclarationSyntax { Body: null, ExpressionBody: null } declaration
            || !declaration.Modifiers.Any(SyntaxKind.PartialKeyword)
            || method.PartialImplementationPart is not null
            // After one } too many, or before its class is written.
            || method.ContainingType is not { IsImplicitClass: false, CanBeReferencedByName: true })
        {
            return null;
        }

        var space = method.ContainingNamespace is { IsGlobalNamespace: false } found ? found.ToDisplayString() : "";
        return new MarkedMethod(
            method.Name,
            method.ReturnType.ToDisplayString(s_type),
            EquatableArray.From(method.Parameters.Select(static parameter =>
                new MethodParameter(parameter.Name, parameter.Type.ToDisplayString(s_type)))),
            space,
            EquatableArray.From(TypesAround(method.ContainingType)),
            declaration.Modifiers + " " + method.ToDisplayString(s_signature),
            HintNameOf(method, attribute))
        {
            NamesAround = EquatableArray.From(NamesIn(method)),
        };
    }

    // What a simple name in the body finds before it finds a using.
    private static IEnumerable<string> NamesIn(IMethodSymbol method)
    {
        var names = new SortedSet<string>(StringComparer.Ordinal);
        names.UnionWith(method.Parameters.Select(static parameter => parameter.Name));
        names.UnionWith(method.TypeParameters.Select(static parameter => parameter.Name));
        for (var around = method.ContainingType; around is not null; around = around.ContainingType)
        {
            names.UnionWith(around.TypeParameters.Select(static parameter => parameter.Name));
            for (var type = around; type is { SpecialType: SpecialType.None }; type = type.BaseType)
            {
                names.UnionWith(type.MemberNames);
                names.UnionWith(type.GetTypeMembers().Select(static nested => nested.Name));
            }
        }

        if (method.ContainingNamespace is { IsGlobalNamespace: false } space)
        {
            names.UnionWith(space.GetMembers().Select(static member => member.Name));
        }

        names.RemoveWhere(static name => !SyntaxFacts.IsValidIdentifier(name));
        return names;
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
    // While someone types, a method can have the attributes of two generators' calls, and a second file with the
    // same name would take away the code of all methods.
    private static string HintNameOf(IMethodSymbol method, string attribute)
    {
        var id = method.GetDocumentationCommentId() ?? method.ToDisplayString();
        return method.ContainingType.Name + "." + method.Name + "." + StableHash.Of(id + " " + attribute) + ".g.cs";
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
}

/// <summary>A parameter of a <see cref="MarkedMethod"/>.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Type">The complete name of its type.</param>
public sealed record MethodParameter(string Name, string Type);
