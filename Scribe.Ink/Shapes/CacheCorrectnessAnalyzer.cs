using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Scribe.Ink.Shapes;

/// <summary>
///     SCRIBE200 — forbid Roslyn reference types on any TModel that <c>Etch</c> or a query's
///     <c>select</c> produces, including inside type arguments, arrays and nested models. Holding an <c>ISymbol</c>,
///     <c>SyntaxNode</c>, <c>Compilation</c>, <c>SemanticModel</c>, <c>SyntaxTree</c>,
///     <c>Location</c>, or <c>AttributeData</c> in an etched model defeats the
///     incremental generator cache: those objects identity-compare per compilation.
///     Extract the primitive data you need into strings, equatable arrays, or
///     <see cref="Scribe.Cache.LocationInfo"/> instead.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class CacheCorrectnessAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "SCRIBE200";

    private static readonly DiagnosticDescriptor Descriptor = new(
        id: DiagnosticId,
        title: "Cache-hostile type in etched Shape model",
        messageFormat: "{0} holds a Roslyn reference type ('{1}') — storing it in an etched Shape model defeats incremental caching. Extract primitives or use LocationInfo instead.",
        category: "Scribe.Cache",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; }
        = ImmutableArray.Create(Descriptor);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(OnCompilationStart);
    }

    private static void OnCompilationStart(CompilationStartAnalysisContext context)
    {
        var typeShape = context.Compilation.GetTypeByMetadataName("Scribe.Shapes.TypeShape");
        var oneOfShape = context.Compilation.GetTypeByMetadataName("Scribe.Shapes.OneOfTypeShape");
        if (typeShape is null)
        {
            return;
        }

        var forbidden = CollectForbiddenTypes(context.Compilation);
        if (forbidden.IsEmpty)
        {
            return;
        }

        context.RegisterOperationAction(
            ctx => AnalyzeInvocation(ctx, typeShape, oneOfShape, forbidden),
            OperationKind.Invocation);
    }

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
        INamedTypeSymbol typeShape,
        INamedTypeSymbol? oneOfShape,
        ImmutableArray<INamedTypeSymbol> forbidden)
    {
        if (context.Operation is not IInvocationOperation invocation)
        {
            return;
        }

        // Etch seals a shape, and Select is its query-syntax spelling.
        var method = invocation.TargetMethod;
        if (method.Name is not ("Etch" or "Select") || method.TypeArguments.Length != 1)
        {
            return;
        }

        var owner = method.OriginalDefinition.ContainingType;
        if (!SymbolEqualityComparer.Default.Equals(owner, typeShape)
            && !SymbolEqualityComparer.Default.Equals(owner, oneOfShape))
        {
            return;
        }

        var model = method.TypeArguments[0];
        if (FindForbidden(model, forbidden) is { } offender)
        {
            context.ReportDiagnostic(Diagnostic.Create(
                Descriptor, invocation.Syntax.GetLocation(), $"Model '{model.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}'", offender.ToDisplayString()));
            return;
        }

        var visited = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        CheckMembers(context, model, invocation.Syntax.GetLocation(), forbidden, visited);
    }

    /// <summary>
    ///     Reports every stored member of <paramref name="model"/> that holds a forbidden type,
    ///     then does the same for the models it contains.
    /// </summary>
    private static void CheckMembers(
        OperationAnalysisContext context,
        ITypeSymbol model,
        Location fallback,
        ImmutableArray<INamedTypeSymbol> forbidden,
        HashSet<ITypeSymbol> visited)
    {
        // Only types from this compilation: their members can be fixed here, and framework
        // containers are covered by their type arguments.
        for (var type = model; type is not null && IsDeclaredHere(type) && visited.Add(type); type = type.BaseType)
        {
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
                    context.ReportDiagnostic(Diagnostic.Create(
                        Descriptor,
                        member.Locations.FirstOrDefault(static l => l.IsInSource) ?? fallback,
                        $"Member '{member.Name}' of type '{type.Name}'",
                        offender.ToDisplayString()));
                    continue;
                }

                foreach (var part in Parts(memberType))
                {
                    CheckMembers(context, part, fallback, forbidden, visited);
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
