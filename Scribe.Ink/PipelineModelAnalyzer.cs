using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Scribe.Ink;

/// <summary>
///     Finds models that defeat the incremental generator cache, so the generator does all its work
///     again on every edit. Looks at what <c>Etch</c>, a query's <c>select</c> and the steps of a
///     hand-written pipeline (<c>CreateSyntaxProvider</c>, <c>ForAttributeWithMetadataName</c>,
///     <c>Select</c>, <c>SelectMany</c>) produce, including nested models and type arguments.
///     <para>
///         SCRIBE400: the model holds a Roslyn object such as an <c>ISymbol</c> or a <c>Location</c>.
///         Those differ in every compilation, and keep the old compilation in memory. Shapes are left to
///         <see cref="Shapes.CacheCorrectnessAnalyzer"/>, which reports the same as SCRIBE200.
///     </para>
///     <para>
///         SCRIBE401: the model holds something that compares by reference, such as a <c>List</c>,
///         an <c>ImmutableArray</c> or a class without <c>Equals</c>. A new run never equals the last one.
///     </para>
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class PipelineModelAnalyzer : DiagnosticAnalyzer
{
    public const string RoslynObjectId = "SCRIBE400";
    public const string ReferenceEqualityId = "SCRIBE401";

    private static readonly DiagnosticDescriptor RoslynObjectDescriptor = new(
        id: RoslynObjectId,
        title: "Cache-hostile type in a pipeline model",
        messageFormat: "{0} holds a Roslyn reference type ('{1}') — keeping it in a pipeline model defeats incremental caching. Extract primitives or use LocationInfo instead.",
        category: "Scribe.Cache",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor ReferenceEqualityDescriptor = new(
        id: ReferenceEqualityId,
        title: "Pipeline model compares by reference",
        messageFormat: "{0} contains '{1}', which compares by reference, so an unchanged result looks new after every edit. {2}.",
        category: "Scribe.Cache",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; }
        = ImmutableArray.Create(RoslynObjectDescriptor, ReferenceEqualityDescriptor);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(OnCompilationStart);
    }

    private static void OnCompilationStart(CompilationStartAnalysisContext context)
    {
        var owners = PipelineOwners(context.Compilation);
        var forbidden = CollectForbiddenTypes(context.Compilation);
        context.RegisterOperationAction(
            ctx => AnalyzeInvocation(ctx, owners, forbidden),
            OperationKind.Invocation);
    }

    private static ImmutableHashSet<INamedTypeSymbol> PipelineOwners(Compilation compilation) =>
        new[]
            {
                "Scribe.Shapes.TypeShape",
                "Scribe.Shapes.OneOfTypeShape",
                "Microsoft.CodeAnalysis.SyntaxValueProvider",
                "Microsoft.CodeAnalysis.IncrementalValueProviderExtensions",
            }
            .Select(compilation.GetTypeByMetadataName)
            .OfType<INamedTypeSymbol>()
            .ToImmutableHashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);

    private static ImmutableArray<INamedTypeSymbol> CollectForbiddenTypes(Compilation compilation)
    {
        var builder = ImmutableArray.CreateBuilder<INamedTypeSymbol>();
        void Add(string metadataName)
        {
            var t = compilation.GetTypeByMetadataName(metadataName);
            if (t is not null)
            {
                builder.Add(t);
            }
        }

        Add("Microsoft.CodeAnalysis.ISymbol");
        Add("Microsoft.CodeAnalysis.SyntaxNode");
        Add("Microsoft.CodeAnalysis.SyntaxTree");
        Add("Microsoft.CodeAnalysis.SemanticModel");
        Add("Microsoft.CodeAnalysis.Compilation");
        Add("Microsoft.CodeAnalysis.Location");
        Add("Microsoft.CodeAnalysis.AttributeData");

        return builder.ToImmutable();
    }

    private static void AnalyzeInvocation(
        OperationAnalysisContext context,
        ImmutableHashSet<INamedTypeSymbol> owners,
        ImmutableArray<INamedTypeSymbol> forbidden)
    {
        if (context.Operation is not IInvocationOperation invocation)
        {
            return;
        }

        // Etch seals a shape, and Select is its query-syntax spelling. In all of these the last type
        // argument is what the step produces.
        var method = invocation.TargetMethod;
        if (method.Name is not ("Etch" or "Select" or "SelectMany"
                or "CreateSyntaxProvider" or "ForAttributeWithMetadataName")
            || method.TypeArguments.IsEmpty
            || !owners.Contains(method.OriginalDefinition.ContainingType)
            || HasOwnComparer(invocation))
        {
            return;
        }

        // CacheCorrectnessAnalyzer already reports Roslyn objects in the model of a shape.
        var reportsRoslynObjects = method.OriginalDefinition.ContainingNamespace.Name == "CodeAnalysis";
        var model = method.TypeArguments[method.TypeArguments.Length - 1];
        if (FindForbidden(model, forbidden) is { } offender)
        {
            if (reportsRoslynObjects)
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    RoslynObjectDescriptor,
                    invocation.Syntax.GetLocation(),
                    $"Model '{model.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}'",
                    offender.ToDisplayString()));
            }

            return;
        }

        if (FindReferenceCompared(model) is { } unequal)
        {
            context.ReportDiagnostic(ReferenceEquality(
                invocation.Syntax.GetLocation(),
                $"Model '{model.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}'",
                unequal));
            return;
        }

        var visited = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        CheckMembers(context, model, invocation.Syntax.GetLocation(), forbidden, reportsRoslynObjects, visited);
    }

    /// <summary>Whether the step is followed by <c>WithComparer</c>, which replaces the model's own equality.</summary>
    private static bool HasOwnComparer(IInvocationOperation invocation)
    {
        // An extension method call has the receiver as its first argument, an instance call has it directly.
        IOperation? parent = invocation.Parent;
        while (parent is IArgumentOperation or IConversionOperation)
        {
            parent = parent.Parent;
        }

        return parent is IInvocationOperation { TargetMethod.Name: "WithComparer" };
    }

    private static Diagnostic ReferenceEquality(Location location, string holder, ITypeSymbol offender) =>
        Diagnostic.Create(
            ReferenceEqualityDescriptor,
            location,
            holder,
            offender.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat),
            IsDeclaredHere(offender) ? "Make it a record" : "Use EquatableArray");

    /// <summary>
    ///     Reports every stored member of <paramref name="model"/> that holds a forbidden type,
    ///     then does the same for the models it contains.
    /// </summary>
    private static void CheckMembers(
        OperationAnalysisContext context,
        ITypeSymbol model,
        Location fallback,
        ImmutableArray<INamedTypeSymbol> forbidden,
        bool reportsRoslynObjects,
        HashSet<ITypeSymbol> visited)
    {
        // Only types from this compilation: their members can be fixed here, and framework
        // containers are covered by their type arguments.
        for (var type = model; type is not null && IsDeclaredHere(type) && visited.Add(type); type = type.BaseType)
        {
            var comparesItself = HasHandWrittenEquals(type);
            foreach (var member in type.GetMembers())
            {
                var memberType = member.IsStatic
                    ? null
                    : member switch
                    {
                        IFieldSymbol f when !f.IsImplicitlyDeclared => f.Type,
                        IPropertySymbol p when !p.IsIndexer => p.Type,
                        _ => null,
                    };
                if (memberType is null)
                {
                    continue;
                }

                if (FindForbidden(memberType, forbidden) is { } offender)
                {
                    if (reportsRoslynObjects)
                    {
                        context.ReportDiagnostic(Diagnostic.Create(
                            RoslynObjectDescriptor,
                            member.Locations.FirstOrDefault(static l => l.IsInSource) ?? fallback,
                            $"Member '{member.Name}' of type '{type.Name}'",
                            offender.ToDisplayString()));
                    }

                    continue;
                }

                if (!comparesItself && FindReferenceCompared(memberType) is { } unequal)
                {
                    context.ReportDiagnostic(ReferenceEquality(
                        member.Locations.FirstOrDefault(static l => l.IsInSource) ?? fallback,
                        $"Member '{member.Name}' of type '{type.Name}'",
                        unequal));
                    continue;
                }

                foreach (var part in Parts(memberType))
                {
                    CheckMembers(context, part, fallback, forbidden, reportsRoslynObjects, visited);
                }
            }
        }
    }

    private static bool IsDeclaredHere(ITypeSymbol type) =>
        type.DeclaringSyntaxReferences.Length > 0;

    /// <summary><paramref name="type"/> itself, its type arguments and its array element type.</summary>
    private static IEnumerable<ITypeSymbol> Parts(ITypeSymbol type)
    {
        yield return type;

        var inner = type switch
        {
            IArrayTypeSymbol array => ImmutableArray.Create(array.ElementType),
            INamedTypeSymbol named => named.TypeArguments,
            _ => ImmutableArray<ITypeSymbol>.Empty,
        };
        foreach (var argument in inner)
        {
            foreach (var part in Parts(argument))
            {
                yield return part;
            }
        }
    }

    private static ITypeSymbol? FindReferenceCompared(ITypeSymbol type) =>
        Parts(type).FirstOrDefault(ComparesByReference);

    private static bool ComparesByReference(ITypeSymbol type)
    {
        if (type is IArrayTypeSymbol)
        {
            return true;
        }

        if (type is not INamedTypeSymbol named)
        {
            return false;
        }

        // A struct, but its Equals compares the array inside by reference.
        if (named is { Name: "ImmutableArray", Arity: 1 })
        {
            return IsIn(named, "System.Collections.Immutable");
        }

        if (named.TypeKind == TypeKind.Interface)
        {
            return IsIn(named, "System.Collections.Generic") || IsIn(named, "System.Collections.Immutable");
        }

        if (named.TypeKind != TypeKind.Class || named.IsRecord || named.SpecialType != SpecialType.None)
        {
            return false;
        }

        // An abstract class may have subclasses that compare by value.
        return IsDeclaredHere(named)
            ? !named.IsAbstract && !InheritsEquals(named)
            : named.AllInterfaces.Any(static i => i.SpecialType == SpecialType.System_Collections_IEnumerable)
                && !InheritsEquals(named);
    }

    private static bool IsIn(ISymbol symbol, string ns) =>
        symbol.ContainingNamespace?.ToDisplayString() == ns;

    private static bool InheritsEquals(INamedTypeSymbol type)
    {
        for (var current = type; current is not null && current.SpecialType != SpecialType.System_Object; current = current.BaseType)
        {
            if (current.GetMembers("Equals").OfType<IMethodSymbol>().Any(static m => !m.IsStatic))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasHandWrittenEquals(ITypeSymbol type) =>
        type.GetMembers("Equals").OfType<IMethodSymbol>().Any(static m =>
            !m.IsStatic && !m.IsImplicitlyDeclared && m.Parameters.Length == 1);

    private static ITypeSymbol? FindForbidden(ITypeSymbol type, ImmutableArray<INamedTypeSymbol> forbidden) =>
        Parts(type)
            .Select(part => FindForbiddenBase(part, forbidden))
            .FirstOrDefault(static banned => banned is not null);

    private static ITypeSymbol? FindForbiddenBase(ITypeSymbol type, ImmutableArray<INamedTypeSymbol> forbidden)
    {
        var current = type;
        while (current is not null)
        {
            foreach (var banned in forbidden)
            {
                if (SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, banned))
                {
                    return banned;
                }
            }

            foreach (var iface in current.AllInterfaces)
            {
                foreach (var banned in forbidden)
                {
                    if (SymbolEqualityComparer.Default.Equals(iface.OriginalDefinition, banned))
                    {
                        return banned;
                    }
                }
            }

            current = current.BaseType;
        }

        return null;
    }
}
