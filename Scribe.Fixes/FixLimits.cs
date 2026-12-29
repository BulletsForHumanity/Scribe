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
            ? !(IsModifier(kind) && HasTwoParts(symbol, declaration)) && AllowsForMember(kind, symbol, diagnostic, model.Compilation, ct)
            : AllowsForType(kind, type, declaration, diagnostic, model.Compilation, ct)
                && (!NeedsNoDerivedClass(kind, type, diagnostic)
                    || !(await SymbolFinder.FindDerivedClassesAsync(type, document.Project.Solution, transitive: false, cancellationToken: ct)
                        .ConfigureAwait(false)).Any());
    }

    private static bool IsModifier(FixKind kind) => kind is FixKind.SetVisibility
        or FixKind.AddStaticModifier or FixKind.RemoveStaticModifier or FixKind.AddVirtualModifier or FixKind.RemoveVirtualModifier
        or FixKind.AddSealedModifier or FixKind.RemoveSealedModifier or FixKind.AddRequiredModifier or FixKind.RemoveRequiredModifier;

    // Both parts of a partial member need the same modifiers, and a fix changes only one.
    private static bool HasTwoParts(ISymbol member, MemberDeclarationSyntax declaration) =>
        declaration.Modifiers.Any(SyntaxKind.PartialKeyword)
        && member is not IMethodSymbol { PartialDefinitionPart: null, PartialImplementationPart: null };

    // Nothing can derive from a sealed or static class or a struct, and only records can derive from records.
    private static bool NeedsNoDerivedClass(FixKind kind, INamedTypeSymbol type, Diagnostic diagnostic) =>
        type.TypeKind == TypeKind.Class
        && (kind is FixKind.AddSealedModifier or FixKind.AddStaticModifier
            || (kind == FixKind.ChangeKind && ShapeFixes.Value(diagnostic, "keyword") != "interface"));

    private static SyntaxNode Named(MemberDeclarationSyntax declaration) =>
        declaration is BaseFieldDeclarationSyntax field ? field.Declaration.Variables[0] : declaration;

    private static bool AllowsForType(
        FixKind kind, INamedTypeSymbol type, MemberDeclarationSyntax declaration, Diagnostic diagnostic, Compilation compilation, CancellationToken ct) => kind switch
    {
        FixKind.AddSealedModifier => !type.GetMembers().Any(static member => !member.IsImplicitlyDeclared && (member.IsVirtual || member.IsAbstract)),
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
            // Without accessors of its own, it is stored in a field that changes.
            IEventSymbol raised => !raised.IsStatic
                && raised.DeclaringSyntaxReferences.Any(static reference => reference.GetSyntax() is VariableDeclaratorSyntax),
            _ => false,
        }) && !type.DeclaringSyntaxReferences.Any(reference => ReplacesItself(reference.GetSyntax(ct))),
        FixKind.SetVisibility => AllowsVisibility(type, declaration, ShapeFixes.Value(diagnostic, "visibility")),
        FixKind.AddParameterlessConstructor => AllowsConstructor(type, declaration),
        FixKind.AddBaseClass => type is { TypeKind: TypeKind.Class, IsStatic: false, BaseType.SpecialType: SpecialType.System_Object }
            && (Resolve(compilation, ShapeFixes.Value(diagnostic, "baseClass")) is not { } newBase
                || (newBase.IsRecord == type.IsRecord && !newBase.IsSealed)),
        FixKind.AddInterfaceToBaseList => !type.IsStatic,
        FixKind.ChangeKind => AllowsKind(type, ShapeFixes.Value(diagnostic, "keyword")),
        FixKind.RenameTo => ShapeFixes.Value(diagnostic, "name") is not { } name
            || (type.GetMembers(name).IsEmpty
                && type.TypeParameters.All(parameter => parameter.Name != name)
                && type.ContainingType?.Name != name
                && (type.ContainingSymbol is not INamespaceOrTypeSymbol owner
                    || !owner.GetMembers(name).Any(other => other is not INamedTypeSymbol { Arity: var arity } || arity == type.Arity))),
        _ => true,
    };

    private static bool AllowsForMember(
        FixKind kind, ISymbol member, Diagnostic diagnostic, Compilation compilation, CancellationToken ct) => kind switch
    {
        FixKind.AddVirtualModifier => member is { IsStatic: false, IsOverride: false, IsAbstract: false, IsSealed: false }
            && member.DeclaredAccessibility != Accessibility.Private
            && member.ContainingType is { TypeKind: TypeKind.Class, IsSealed: false },
        FixKind.AddStaticModifier => member is { IsVirtual: false, IsOverride: false, IsAbstract: false } && !IsExplicit(member) && !IsForInterface(member)
            && !member.DeclaringSyntaxReferences.Any(reference => UsesInstance(reference.GetSyntax(ct), compilation, ct)),
        FixKind.AddSealedModifier => member is { IsOverride: true },
        FixKind.AddAbstractModifier or FixKind.RemoveAbstractModifier => false, // The body has to come or go too.
        FixKind.AddRequiredModifier => member.ContainingType.TypeKind != TypeKind.Interface && IsVisibleWithItsType(member) && (member is IFieldSymbol { IsReadOnly: false, IsStatic: false }
            || (member is IPropertySymbol { SetMethod: { } set, IsStatic: false } && IsVisibleWithItsType(set))),
        FixKind.SetVisibility => !IsExplicit(member)
            && !member.IsOverride
            && member is not IMethodSymbol { MethodKind: MethodKind.StaticConstructor or MethodKind.Destructor or MethodKind.UserDefinedOperator or MethodKind.Conversion }
            && (ShapeFixes.Value(diagnostic, "visibility") == "public" || !IsForInterface(member))
            && !(ShapeFixes.Value(diagnostic, "visibility") == "private" && (member.IsVirtual || member.IsAbstract))
            && !(ShapeFixes.Value(diagnostic, "visibility") == "protected" && member.ContainingType is { IsValueType: true } or { IsStatic: true })
            && AreVisible(TypesIn(member), AudienceOf(ShapeFixes.Value(diagnostic, "visibility")) & AudienceOf(member.ContainingType)),
        FixKind.RenameTo => ShapeFixes.Value(diagnostic, "name") is not { } name
            || member.ContainingType is not { TypeKind: not TypeKind.Interface } owner
            || owner.Name != name,
        _ => true,
    };

    // Whoever can create the object has to be able to set it.
    private static bool IsVisibleWithItsType(ISymbol member) =>
        ((AudienceOf(member.ContainingType) | AudienceOf(Accessibility.Internal)) & ~AudienceOf(member.DeclaredAccessibility)) == 0;

    private static bool IsForInterface(ISymbol member) =>
        member.ContainingType is { TypeKind: not TypeKind.Interface } type
        && type.AllInterfaces.SelectMany(static found => found.GetMembers())
            .Any(wanted => SymbolEqualityComparer.Default.Equals(type.FindImplementationForInterfaceMember(wanted), member));

    /// <summary>Who can use a symbol. The code in the same type always can.</summary>
    [Flags]
    private enum Audience
    {
        None = 0,
        DerivedHere = 1,
        DerivedElsewhere = 2,
        Project = 4,
        Everyone = 8,
        All = DerivedHere | DerivedElsewhere | Project | Everyone,
    }

    private static Audience AudienceOf(string? visibility) => visibility switch
    {
        "public" => Audience.All,
        "internal" => AudienceOf(Accessibility.Internal),
        "protected" => AudienceOf(Accessibility.Protected),
        "protected internal" => AudienceOf(Accessibility.ProtectedOrInternal),
        "private protected" => AudienceOf(Accessibility.ProtectedAndInternal),
        _ => Audience.None,
    };

    private static Audience AudienceOf(Accessibility accessibility) => accessibility switch
    {
        Accessibility.Private => Audience.None,
        Accessibility.ProtectedAndInternal => Audience.DerivedHere,
        Accessibility.Protected => Audience.DerivedHere | Audience.DerivedElsewhere,
        Accessibility.Internal => Audience.DerivedHere | Audience.Project,
        Accessibility.ProtectedOrInternal => Audience.DerivedHere | Audience.DerivedElsewhere | Audience.Project,
        _ => Audience.All,
    };

    private static Audience AudienceOf(INamedTypeSymbol type)
    {
        var audience = Audience.All;
        for (var current = type; current is not null; current = current.ContainingType)
        {
            audience &= AudienceOf(current.DeclaredAccessibility);
        }

        return audience;
    }

    private static IEnumerable<ITypeSymbol> TypesIn(ISymbol member) => member switch
    {
        IMethodSymbol method => method.Parameters.Select(static parameter => parameter.Type).Append(method.ReturnType)
            .Concat(method.TypeParameters.SelectMany(static parameter => parameter.ConstraintTypes)),
        IPropertySymbol property => property.Parameters.Select(static parameter => parameter.Type).Append(property.Type),
        IFieldSymbol field => [field.Type],
        IEventSymbol raised => [raised.Type],
        _ => [],
    };

    private static bool AreVisible(IEnumerable<ITypeSymbol> types, Audience audience) => types.All(type => type switch
    {
        IArrayTypeSymbol array => AreVisible([array.ElementType], audience),
        IPointerTypeSymbol pointer => AreVisible([pointer.PointedAtType], audience),
        INamedTypeSymbol named => (audience & ~AudienceOf(named)) == 0 && AreVisible(named.TypeArguments, audience),
        _ => true,
    });

    // Or has a modifier that only instance members can have.
    private static bool UsesInstance(SyntaxNode declaration, Compilation compilation, CancellationToken ct)
    {
        if (declaration is MemberDeclarationSyntax member && member.Modifiers.Any(SyntaxKind.ReadOnlyKeyword))
        {
            return true;
        }

        var model = compilation.GetSemanticModel(declaration.SyntaxTree);
        return declaration.DescendantNodes(static node => !IsNameOf(node)).Any(node => node switch
        {
            ThisExpressionSyntax or BaseExpressionSyntax => true,
            AccessorDeclarationSyntax accessor => accessor.IsKind(SyntaxKind.InitAccessorDeclaration) || accessor.Modifiers.Any(SyntaxKind.ReadOnlyKeyword),
            // Of a member that is used without 'this', or of a parameter of the primary constructor.
            SimpleNameSyntax name when !IsPartOfAnother(name) => model.GetSymbolInfo(name, ct).Symbol switch
            {
                IFieldSymbol or IPropertySymbol or IEventSymbol or IMethodSymbol { MethodKind: MethodKind.Ordinary } =>
                    model.GetSymbolInfo(name, ct).Symbol is { IsStatic: false },
                IParameterSymbol { ContainingSymbol: IMethodSymbol { MethodKind: MethodKind.Constructor } made } =>
                    made.DeclaringSyntaxReferences.Any(static reference => reference.GetSyntax() is TypeDeclarationSyntax),
                _ => false,
            },
            _ => false,
        });

        static bool IsNameOf(SyntaxNode node) =>
            node is InvocationExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.Text: "nameof" } };

        // The name after a dot, or in 'new Order { Name = … }', 'order with { … }', 'order is { Name: … }' and '[Order(Name = …)]'.
        static bool IsPartOfAnother(SimpleNameSyntax name) => name.Parent switch
        {
            MemberAccessExpressionSyntax access => access.Name == name,
            MemberBindingExpressionSyntax or QualifiedNameSyntax or NameColonSyntax or NameEqualsSyntax => true,
            AssignmentExpressionSyntax { Parent: InitializerExpressionSyntax } assignment => assignment.Left == name,
            _ => false,
        };
    }

    // 'this = …', '(this, x) = …' or 'ref this'. A constructor and an 'init' accessor can still do that in a readonly struct.
    private static bool ReplacesItself(SyntaxNode type) =>
        type.DescendantNodes(node => node == type || node is not (TypeDeclarationSyntax or ConstructorDeclarationSyntax))
            .OfType<ThisExpressionSyntax>()
            .Any(static self => self.AncestorsAndSelf().TakeWhile(static node => node is ThisExpressionSyntax or ArgumentSyntax or TupleExpressionSyntax)
                    .LastOrDefault() is { Parent: AssignmentExpressionSyntax assignment } target && assignment.Left == target
                ? !self.Ancestors().OfType<AccessorDeclarationSyntax>().Any(static accessor => accessor.IsKind(SyntaxKind.InitAccessorDeclaration))
                : self.Parent is RefExpressionSyntax or ArgumentSyntax { RefKindKeyword.RawKind: (int)SyntaxKind.RefKeyword or (int)SyntaxKind.OutKeyword });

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
