using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Scribe;

/// <summary>One place in the code of a type that uses another type.</summary>
/// <param name="Type">What is used, as declared.</param>
/// <param name="Name">For messages: <c>Store</c>, or <c>Store.Save</c> for a member.</param>
/// <param name="Location">The name in the code.</param>
internal readonly record struct TypeUsed(INamedTypeSymbol Type, string Name, Location Location);

/// <summary>
///     Finds what a type uses: every type that its code names, and every type of which it uses a member. The second
///     part is for code that names nothing, such as <c>Locator.Find().Save()</c> or an extension method.
/// </summary>
internal static class UsedTypes
{
    // TypeKind.Extension, which Roslyn has since 5.0.
    private const TypeKind ExtensionBlock = (TypeKind)14;

    /// <summary>The uses of a wanted type, each place once. Types nested in <paramref name="type"/> belong to it.</summary>
    /// <param name="type">The type whose code to read.</param>
    /// <param name="isWanted">Which types count. It gets them as declared.</param>
    /// <param name="compilation">The compilation of <paramref name="type"/>.</param>
    /// <param name="ct">Cancels the search.</param>
    public static IEnumerable<TypeUsed> In(
        INamedTypeSymbol type, Func<INamedTypeSymbol, bool> isWanted, Compilation compilation, CancellationToken ct)
    {
        var known = new Dictionary<INamedTypeSymbol, bool>(SymbolEqualityComparer.Default);
        foreach (var declaration in type.DeclaringSyntaxReferences.Select(reference => reference.GetSyntax(ct)))
        {
            var model = compilation.GetSemanticModel(declaration.SyntaxTree);
            foreach (var node in declaration.DescendantNodes())
            {
                ct.ThrowIfCancellationRequested();
                if (Find(node, model, IsWanted, ct) is { } found)
                {
                    yield return found;
                }
            }
        }

        bool IsWanted(INamedTypeSymbol candidate)
        {
            candidate = candidate.OriginalDefinition;
            if (!known.TryGetValue(candidate, out var wanted))
            {
                // Its own parts are no dependency.
                known.Add(candidate, wanted = !SymbolEqualityComparer.Default.Equals(Outermost(candidate), Outermost(type)) && isWanted(candidate));
            }

            return wanted;
        }
    }

    private static TypeUsed? Find(SyntaxNode node, SemanticModel model, Func<INamedTypeSymbol, bool> isWanted, CancellationToken ct)
    {
        switch (node)
        {
            case ImplicitObjectCreationExpressionSyntax creation:
                return Wanted(model.GetTypeInfo(creation, ct).Type) is { } created
                    ? new TypeUsed(created, created.Name, creation.NewKeyword.GetLocation())
                    : null;

            case ElementAccessExpressionSyntax access:
                return Member(access, access.Expression, access.ArgumentList);

            case ElementBindingExpressionSyntax binding:
                return Member(binding, ReceiverOf(binding), binding.ArgumentList);

            case TypeSyntax name and (SimpleNameSyntax or PredefinedTypeSyntax) when TypeUseShape.CanNameType(name) && TypeUseShape.TypeOf(name, model, ct) is { } named:
                return Wanted(named) is { } used ? new TypeUsed(used, used.Name, name.GetLocation()) : null;

            case SimpleNameSyntax name when !IsPartOfWantedType(name):
                return Member(name, ReceiverOf(name), name);

            default:
                return null;
        }

        INamedTypeSymbol? Wanted(ITypeSymbol? type) =>
            type is INamedTypeSymbol { TypeKind: not TypeKind.Error } named && isWanted(named) ? named.OriginalDefinition : null;

        TypeUsed? Member(SyntaxNode use, ExpressionSyntax? receiver, SyntaxNode place)
        {
            if (model.GetSymbolInfo(use, ct).Symbol is not { ContainingType: { } declaring } member
                || member is not (IMethodSymbol or IPropertySymbol or IFieldSymbol or IEventSymbol))
            {
                return null;
            }

            var instance = receiver is null ? null : TypeOf(receiver);
            if (declaring.TypeKind == ExtensionBlock)
            {
                declaring = declaring.ContainingType;
            }

            return (Wanted(instance) ?? Wanted(declaring)) is { } used
                ? new TypeUsed(used, member is IPropertySymbol { IsIndexer: true } ? used.Name : used.Name + "." + member.Name, place.GetLocation())
                : null;
        }

        // In kind?.Name, the member is the one of the enum, not of Nullable.
        ITypeSymbol? TypeOf(ExpressionSyntax receiver) =>
            model.GetTypeInfo(receiver, ct).Type switch
            {
                INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable when receiver.Parent is ConditionalAccessExpressionSyntax =>
                    nullable.TypeArguments[0],
                var type => type,
            };

        // Where the type stands right next to its member, one report is enough: Store.Open(), new Store { Count = 1 },
        // is Store { Count: 1 } and [Table(Name = "x")].
        bool IsPartOfWantedType(SimpleNameSyntax name) =>
            name.Parent switch
            {
                MemberAccessExpressionSyntax access when access.Name == name =>
                    Wanted(model.GetSymbolInfo(access.Expression, ct).Symbol as ITypeSymbol) is not null,
                AssignmentExpressionSyntax { Parent: InitializerExpressionSyntax { Parent: BaseObjectCreationExpressionSyntax creation } } assignment
                    when assignment.Left == name => Wanted(model.GetTypeInfo(creation, ct).Type) is not null,
                NameColonSyntax { Parent: SubpatternSyntax { Parent.Parent: RecursivePatternSyntax { Type: { } type } } } =>
                    Wanted(model.GetTypeInfo(type, ct).Type) is not null,
                NameEqualsSyntax { Parent: AttributeArgumentSyntax { Parent.Parent: AttributeSyntax attribute } } =>
                    Wanted(model.GetTypeInfo(attribute, ct).Type) is not null,
                _ => false,
            };
    }

    // What stands in front of a member: store in store.Save and store?.Save.
    private static ExpressionSyntax? ReceiverOf(ExpressionSyntax member) =>
        member.Parent switch
        {
            MemberAccessExpressionSyntax access when access.Name == member => access.Expression,
            MemberBindingExpressionSyntax binding => ReceiverOf(binding),
            _ when member is MemberBindingExpressionSyntax or ElementBindingExpressionSyntax =>
                member.Ancestors().OfType<ConditionalAccessExpressionSyntax>()
                    .FirstOrDefault(access => access.WhenNotNull.Span.Contains(member.Span))?.Expression,
            _ => null,
        };

    private static INamedTypeSymbol Outermost(INamedTypeSymbol type)
    {
        while (type.ContainingType is { } outer)
        {
            type = outer;
        }

        return type.OriginalDefinition;
    }
}
