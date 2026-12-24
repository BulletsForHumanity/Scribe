using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.FindSymbols;

namespace Scribe.Fixes;

/// <summary>
///     Knows when a fix would write code that doesn't compile. The rule is still broken then, but only the user
///     can decide what to change.
/// </summary>
internal static class FixLimits
{
    /// <summary>Whether the usual fix for <paramref name="diagnostic"/> works here.</summary>
    public static async Task<bool> AllowAsync(Document document, SyntaxNode node, Diagnostic diagnostic, CancellationToken ct)
    {
        if (!Enum.TryParse<FixKind>(ShapeFixes.Value(diagnostic, "fixKind"), out var kind)
            || DeclarationFix.DeclarationOf(node) is not { } declaration
            || await document.GetSemanticModelAsync(ct).ConfigureAwait(false) is not { } model
            || model.GetDeclaredSymbol(Named(declaration), ct) is not { } symbol)
        {
            return true;
        }

        return symbol is not INamedTypeSymbol type
            ? AllowsForMember(kind, symbol, diagnostic)
            : kind == FixKind.AddSealedModifier
                ? !type.GetMembers().Any(static member => !member.IsImplicitlyDeclared && (member.IsVirtual || member.IsAbstract))
                    && !(await SymbolFinder.FindDerivedClassesAsync(type, document.Project.Solution, transitive: false, cancellationToken: ct)
                        .ConfigureAwait(false)).Any()
                : AllowsForType(kind, type, declaration, diagnostic, model.Compilation);
    }

    private static SyntaxNode Named(MemberDeclarationSyntax declaration) =>
        declaration is BaseFieldDeclarationSyntax field ? field.Declaration.Variables[0] : declaration;

    private static bool AllowsForType(
        FixKind kind, INamedTypeSymbol type, MemberDeclarationSyntax declaration, Diagnostic diagnostic, Compilation compilation) => kind switch
    {
        FixKind.AddStaticModifier => type is { TypeKind: TypeKind.Class, IsRecord: false, Interfaces.IsEmpty: true, BaseType.SpecialType: SpecialType.System_Object }
            && type.GetMembers().All(static member => member.IsStatic || member.IsImplicitlyDeclared || member is INamedTypeSymbol),
        FixKind.RemoveAbstractModifier => !type.GetMembers().Any(member => member.IsAbstract),
        FixKind.AddReadOnlyModifier => !type.GetMembers().Any(member => member switch
        {
            IFieldSymbol field => field is { IsStatic: false, IsReadOnly: false, AssociatedSymbol: null },
            IPropertySymbol property => property is { IsStatic: false, SetMethod.IsInitOnly: false }
                // The property of a primary constructor parameter follows the struct.
                && !property.DeclaringSyntaxReferences.Any(static reference => reference.GetSyntax() is ParameterSyntax)
                && type.GetMembers().OfType<IFieldSymbol>().Any(field => SymbolEqualityComparer.Default.Equals(field.AssociatedSymbol, property)),
            _ => false,
        }),
        FixKind.SetVisibility => AllowsVisibility(type, declaration, ShapeFixes.Value(diagnostic, "visibility")),
        FixKind.AddParameterlessConstructor => AllowsConstructor(type, declaration),
        FixKind.AddBaseClass => type is { TypeKind: TypeKind.Class, IsStatic: false, BaseType.SpecialType: SpecialType.System_Object }
            && (Resolve(compilation, ShapeFixes.Value(diagnostic, "baseClass")) is not { } newBase
                || (newBase.IsRecord == type.IsRecord && !newBase.IsSealed)),
        FixKind.AddInterfaceToBaseList => !type.IsStatic,
        FixKind.ChangeKind => AllowsKind(type, ShapeFixes.Value(diagnostic, "keyword")),
        FixKind.RenameTo => ShapeFixes.Value(diagnostic, "name") is not { } name
            || type.ContainingSymbol is not INamespaceOrTypeSymbol owner
            || !owner.GetMembers(name).Any(other => other is not INamedTypeSymbol { Arity: var arity } || arity == type.Arity),
        _ => true,
    };

    private static bool AllowsForMember(FixKind kind, ISymbol member, Diagnostic diagnostic) => kind switch
    {
        FixKind.AddVirtualModifier => member is { IsStatic: false, IsOverride: false, IsAbstract: false, IsSealed: false }
            && member.DeclaredAccessibility != Accessibility.Private
            && member.ContainingType is { TypeKind: TypeKind.Class, IsSealed: false },
        FixKind.AddStaticModifier => member is { IsVirtual: false, IsOverride: false, IsAbstract: false } && !IsExplicit(member),
        FixKind.AddSealedModifier => member is { IsOverride: true },
        FixKind.AddAbstractModifier or FixKind.RemoveAbstractModifier => false, // The body has to come or go too.
        FixKind.AddRequiredModifier => member is IFieldSymbol { IsReadOnly: false, IsStatic: false } or IPropertySymbol { SetMethod: not null, IsStatic: false },
        FixKind.SetVisibility => !IsExplicit(member)
            && !member.IsOverride
            && member is not IMethodSymbol { MethodKind: MethodKind.StaticConstructor or MethodKind.Destructor or MethodKind.UserDefinedOperator or MethodKind.Conversion }
            && !(ShapeFixes.Value(diagnostic, "visibility") == "private" && (member.IsVirtual || member.IsAbstract))
            && !(ShapeFixes.Value(diagnostic, "visibility") == "protected" && member.ContainingType is { IsValueType: true } or { IsStatic: true }),
        _ => true,
    };

    private static bool AllowsVisibility(INamedTypeSymbol type, MemberDeclarationSyntax declaration, string? visibility) =>
        (type.ContainingType is { } outer
            ? visibility != "protected" || outer is { IsValueType: false, IsStatic: false }
            : visibility is "public" or "internal")
        && type.DeclaringSyntaxReferences.Select(static reference => reference.GetSyntax()).OfType<MemberDeclarationSyntax>()
            .Where(other => other.SyntaxTree != declaration.SyntaxTree || other.Span != declaration.Span)
            .All(static other => !other.Modifiers.Any(static modifier => modifier.Kind()
                is SyntaxKind.PublicKeyword or SyntaxKind.InternalKeyword or SyntaxKind.PrivateKeyword or SyntaxKind.ProtectedKeyword));

    // Only the user knows what a primary constructor or a base class should get.
    private static bool AllowsConstructor(INamedTypeSymbol type, MemberDeclarationSyntax declaration) =>
        type is { TypeKind: TypeKind.Class or TypeKind.Struct, IsStatic: false }
        && !type.DeclaringSyntaxReferences.Any(static reference => reference.GetSyntax() is TypeDeclarationSyntax { ParameterList: not null })
        && (type.IsValueType || type.BaseType is not { } parent
            || parent.InstanceConstructors.Any(static made => made.Parameters.IsEmpty && made.DeclaredAccessibility != Accessibility.Private))
        && (type.InstanceConstructors.FirstOrDefault(static made => made is { IsImplicitlyDeclared: false, Parameters.IsEmpty: true }) is not { } existing
            || existing.DeclaringSyntaxReferences.All(reference => reference.SyntaxTree == declaration.SyntaxTree && declaration.Span.Contains(reference.Span)));

    private static bool AllowsKind(INamedTypeSymbol type, string? keyword)
    {
        var hasBase = type.TypeKind == TypeKind.Class && type.BaseType is { SpecialType: not SpecialType.System_Object };
        return keyword switch
        {
            "record" => !hasBase || type.BaseType!.IsRecord,
            "class" => !hasBase || !type.BaseType!.IsRecord,
            "interface" => !hasBase && type.GetMembers().All(static member => member is
                { IsImplicitlyDeclared: true } or IMethodSymbol { MethodKind: MethodKind.Ordinary or MethodKind.PropertyGet or MethodKind.PropertySet or MethodKind.EventAdd or MethodKind.EventRemove }
                or IPropertySymbol or IEventSymbol or INamedTypeSymbol { IsImplicitlyDeclared: false }),
            _ => !hasBase && !type.GetMembers().Any(static member =>
                member is IMethodSymbol { MethodKind: MethodKind.Destructor }
                || (!member.IsImplicitlyDeclared && (member.IsVirtual || member.IsAbstract
                    || member.DeclaredAccessibility is Accessibility.Protected or Accessibility.ProtectedOrInternal or Accessibility.ProtectedAndInternal))),
        };
    }

    private static bool IsExplicit(ISymbol member) => member switch
    {
        IMethodSymbol method => !method.ExplicitInterfaceImplementations.IsEmpty,
        IPropertySymbol property => !property.ExplicitInterfaceImplementations.IsEmpty,
        IEventSymbol raised => !raised.ExplicitInterfaceImplementations.IsEmpty,
        _ => false,
    };

    private static INamedTypeSymbol? Resolve(Compilation compilation, string? metadataName) =>
        metadataName is null ? null : compilation.GetTypesByMetadataName(metadataName).FirstOrDefault();
}
