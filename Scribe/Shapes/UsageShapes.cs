using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;
using Scribe.Cache;

namespace Scribe.Shapes;

/// <summary>
///     Describes something that code does, such as calling a method. <see cref="Stencil.Calls"/> and
///     <see cref="Stencil.Creations"/> start one.
/// </summary>
/// <remarks>
///     This looks at one call at a time, inside method bodies and initializers. It works in an analyzer
///     only: a generator that depended on method bodies would run again on every edit.
/// </remarks>
/// <typeparam name="TOperation">The compiler's operation for it.</typeparam>
/// <typeparam name="TSelf">The shape itself, so that calls can be chained.</typeparam>
public abstract partial class UsageShape<TOperation, TSelf> : RuleSource
    where TOperation : class, IOperation
    where TSelf : UsageShape<TOperation, TSelf>
{
    private readonly UsageRules _rules;

    private protected UsageShape(UsageRules rules) => _rules = rules;

    private protected abstract TSelf Create(UsageRules rules);

    // "called" or "created", for messages.
    private protected abstract string Verb { get; }

    internal sealed override IEnumerable<ShapeDefinition> Definitions => [];

    internal sealed override IEnumerable<UsageRules> Usages => _rules.Checks.IsEmpty ? [] : [_rules];

    private protected TSelf With(Func<Usage, bool> filter, IEnumerable<string>? namedTypes = null) =>
        Create(_rules with
        {
            Filters = _rules.Filters.Add(filter),
            NamedTypes = _rules.NamedTypes.AddRange(namedTypes ?? []),
        });

    /// <summary>
    ///     Look only at code inside a match of any of <paramref name="places"/>, such as a type or a
    ///     method, at any depth.
    /// </summary>
    public TSelf Inside(params Shape[] places)
    {
        var definitions = DefinitionsOf(places);
        return With(usage => usage.IsInside(definitions), definitions.SelectMany(static place => place.NamedTypes));
    }

    /// <summary>Look only at code outside of every match of <paramref name="places"/>.</summary>
    public TSelf NotInside(params Shape[] places)
    {
        var definitions = DefinitionsOf(places);
        return With(usage => !usage.IsInside(definitions), definitions.SelectMany(static place => place.NamedTypes));
    }

    /// <summary>Look only at code that passes <paramref name="predicate"/>.</summary>
    public TSelf Matching(Func<TOperation, bool> predicate) =>
        predicate is null
            ? throw new ArgumentNullException(nameof(predicate))
            : With(usage => predicate((TOperation)usage.Operation));

    /// <summary>
    ///     Add your own rule. <paramref name="predicate"/> gets the operation and the member it is in, and
    ///     returns <see langword="true"/> when it is fine.
    /// </summary>
    /// <param name="predicate">Whether the operation satisfies the rule.</param>
    /// <param name="id">Diagnostic ID.</param>
    /// <param name="title">One-line title.</param>
    /// <param name="message">Message. <c>{0}</c> is what is used and <c>{1}</c> the member that uses it.</param>
    /// <param name="severity">Severity.</param>
    public TSelf Check(
        Func<TOperation, ISymbol, bool> predicate,
        string id,
        string title,
        string message,
        DiagnosticSeverity severity = DiagnosticSeverity.Warning) =>
        predicate is null
            ? throw new ArgumentNullException(nameof(predicate))
            : Add(null, severity, new DiagnosticSpec(id, title, message), usage =>
                predicate((TOperation)usage.Operation, usage.Container)
                    ? null
                    : Finding(usage.Name, Wording.NameOf(usage.Container)));

    private TSelf Forbidden(DiagnosticSpec? spec, DiagnosticSeverity severity) =>
        Add(spec, severity, new DiagnosticSpec("SCRIBE401", "Forbidden code", "'{0}' must not be " + Verb + " here"),
            static usage => Finding(usage.Name));

    private TSelf OnlyInside(DiagnosticSpec? spec, DiagnosticSeverity severity, Shape place)
    {
        var definitions = DefinitionsOf([place]);
        return Add(spec, severity, new DiagnosticSpec("SCRIBE402", "Code in the wrong place", "'{0}' must only be " + Verb + " in {1}"),
            usage => usage.IsInside(definitions)
                ? null
                : Finding(usage.Name, definitions[0].DescribeOne()));
    }

    private TSelf Declared(DiagnosticSpec? spec, DiagnosticSeverity severity, Relation[] path)
    {
        if (path is null || path.Length == 0 || path.Contains(null!))
        {
            throw new ArgumentException("At least one relation is needed, and none may be null.", nameof(path));
        }

        for (var i = 1; i < path.Length; i++)
        {
            if (!path[i].Links.Source.Definition.Covers(path[i - 1].Links.Target.Definition))
            {
                throw new ArgumentException("Each relation has to start where the one before it ends.", nameof(path));
            }
        }

        var links = path.Select(static relation => relation.Links).ToArray();
        return Add(spec, severity, new DiagnosticSpec("SCRIBE403", "Undeclared use", "'{0}' is " + Verb + " in '{1}', which doesn't declare it"),
            usage =>
            {
                if (usage.Target is not { } target
                    || usage.Enclosing.FirstOrDefault(symbol =>
                        links[0].Source.Definition.AppliesTo(symbol, usage.Compilation)) is not { } start)
                {
                    return null;
                }

                IReadOnlyList<ISymbol> reached = [start], declaring = [];
                foreach (var link in links)
                {
                    declaring = reached;
                    reached = reached
                        .SelectMany(symbol => link.From(symbol, usage.Compilation, usage.Cancellation))
                        .Select(static found => (ISymbol)found.Target)
                        .ToList();
                }

                return reached.Contains(target.OriginalDefinition, SymbolEqualityComparer.Default)
                    ? null
                    : Finding(usage.Name, Wording.NameOf(start)) with
                    {
                        // Only clear when there is one place to declare it.
                        Properties = declaring.Count == 1 && declaring[0] is INamedTypeSymbol owner
                            ? links[links.Length - 1].Missing(owner, target.OriginalDefinition)?.ToFix(owner)
                            : null,
                    };
            },
            links);
    }

    private TSelf Add(
        DiagnosticSpec? spec,
        DiagnosticSeverity severity,
        DiagnosticSpec defaults,
        Func<Usage, CheckFinding?> judge,
        RelationLinks[]? declaredBy = null)
    {
        var diagnostic = RuleIds.Resolve(spec, defaults, severity);
        return Create(_rules with
        {
            Expects = _rules.Expects.AddRange((declaredBy ?? []).SelectMany(static links => links.Expects)),
            Checks = _rules.Checks.Add(new UsageCheck(
                ShapeDescriptors.Create(
                    RuleIds.Apply(_rules.FirstRuleId, diagnostic.Id!),
                    diagnostic.Title!,
                    diagnostic.Message!,
                    diagnostic.Severity!.Value),
                judge)),
        });
    }

    private static CheckFinding Finding(params string[] args) => new(EquatableArray.Create(args));

    private static ShapeDefinition[] DefinitionsOf(Shape[] places) =>
        places is null || places.Length == 0 || places.Contains(null!)
            ? throw new ArgumentException("At least one shape is needed, and none may be null.", nameof(places))
            : places.Select(static place => place.Definition).ToArray();
}

/// <summary>Describes calls of a method.</summary>
public sealed class CallShape : UsageShape<IInvocationOperation, CallShape>
{
    internal CallShape(UsageRules rules)
        : base(rules)
    {
    }

    private protected override string Verb => "called";

    private protected override CallShape Create(UsageRules rules) => new(rules);

    /// <summary>
    ///     Look only at methods of <paramref name="typeName"/>, also when they are called through a type
    ///     that inherits from it. An extension method counts as a method of what it extends.
    /// </summary>
    /// <param name="typeName">CLR metadata name.</param>
    public CallShape On(string typeName)
    {
        var name = Shape.ValidName(typeName);
        return With(usage => ((IInvocationOperation)usage.Operation) is var call
            && Owners(call).Any(type => type.AllInterfaces.Concat(SelfAndBases(type))
                .Any(candidate => MetadataName.Matches(candidate, name))), [name]);
    }

    /// <summary>Look only at methods whose name matches a regular expression.</summary>
    public CallShape Named(string pattern)
    {
        var regex = Shape.ValidPattern(pattern);
        return With(usage => regex.IsMatch(((IInvocationOperation)usage.Operation).TargetMethod.Name));
    }

    /// <summary>Look only at calls of a method that matches <paramref name="method"/>.</summary>
    public CallShape Of(MethodShape method)
    {
        var definition = (method ?? throw new ArgumentNullException(nameof(method))).Definition;
        return With(usage => definition.AppliesTo(
            ((IInvocationOperation)usage.Operation).TargetMethod.OriginalDefinition, usage.Compilation), definition.NamedTypes);
    }

    private static IEnumerable<INamedTypeSymbol> Owners(IInvocationOperation call)
    {
        var method = call.TargetMethod;
        return new ITypeSymbol?[]
            {
                method.ContainingType,
                call.Instance?.Type,
                method.IsExtensionMethod ? (method.ReducedFrom ?? method).Parameters[0].Type : null,
            }
            .OfType<INamedTypeSymbol>();
    }

    private static IEnumerable<INamedTypeSymbol> SelfAndBases(INamedTypeSymbol type)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            yield return current;
        }
    }
}

/// <summary>Describes code that creates an object with <c>new</c>.</summary>
public sealed class CreationShape : UsageShape<IObjectCreationOperation, CreationShape>
{
    internal CreationShape(UsageRules rules)
        : base(rules)
    {
    }

    private protected override string Verb => "created";

    private protected override CreationShape Create(UsageRules rules) => new(rules);

    /// <summary>Look only at objects whose type matches <paramref name="type"/>. Only its markers count.</summary>
    public CreationShape Of(TypeShape type)
    {
        var definition = (type ?? throw new ArgumentNullException(nameof(type))).Definition;
        return With(usage => usage.Target is { } target && definition.AppliesTo(target, usage.Compilation), definition.NamedTypes);
    }
}

/// <summary>The immutable rules of one <see cref="UsageShape{TOperation, TSelf}"/>.</summary>
internal sealed record UsageRules(
    OperationKind Kind, ImmutableArray<Func<Usage, bool>> Filters, ImmutableArray<UsageCheck> Checks)
{
    /// <summary>Types that a rule expects to be declared, for a code fix that creates missing ones.</summary>
    public ImmutableArray<ExpectedType> Expects { get; init; } = ImmutableArray<ExpectedType>.Empty;

    /// <summary>Every type that a filter names.</summary>
    public ImmutableArray<string> NamedTypes { get; init; } = ImmutableArray<string>.Empty;

    /// <summary>What replaces <c>SCRIBE</c> in default IDs, or <see langword="null"/>.</summary>
    public string? FirstRuleId { get; init; }

    public static UsageRules For(OperationKind kind, Assembly author) =>
        new(kind, ImmutableArray<Func<Usage, bool>>.Empty, ImmutableArray<UsageCheck>.Empty) { FirstRuleId = RuleIds.Of(author) };

    public void Analyze(OperationAnalysisContext context)
    {
        var usage = new Usage(context);
        if (!Filters.All(filter => filter(usage)))
        {
            return;
        }

        foreach (var check in Checks)
        {
            if (check.Judge(usage) is { } finding)
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    check.Descriptor, usage.Location, finding.Properties, finding.MessageArgs.Cast<object?>().ToArray()));
            }
        }
    }
}

/// <summary>One rule. <paramref name="Judge"/> returns what is wrong when it is broken.</summary>
internal sealed record UsageCheck(DiagnosticDescriptor Descriptor, Func<Usage, CheckFinding?> Judge);

/// <summary>One call or creation in code.</summary>
internal sealed class Usage
{
    private readonly OperationAnalysisContext _context;

    public Usage(OperationAnalysisContext context) => _context = context;

    public IOperation Operation => _context.Operation;

    public Compilation Compilation => _context.Compilation;

    public CancellationToken Cancellation => _context.CancellationToken;

    /// <summary>The member that the code is in.</summary>
    public ISymbol Container => _context.ContainingSymbol;

    /// <summary>The type of a created object, or of what a call returns, if it returns anything.</summary>
    public INamedTypeSymbol? Target =>
        Operation.Type is INamedTypeSymbol { SpecialType: not SpecialType.System_Void } type ? type : null;

    public string Name =>
        Operation switch
        {
            IInvocationOperation call => call.TargetMethod.Name,
            _ => Operation.Type?.Name ?? "",
        };

    /// <summary>The member and the types around it, from the inside out.</summary>
    public IEnumerable<ISymbol> Enclosing
    {
        get
        {
            for (var symbol = Container; symbol is not (null or INamespaceSymbol); symbol = symbol.ContainingSymbol)
            {
                yield return symbol;
            }
        }
    }

    public Location Location =>
        Operation.Syntax switch
        {
            InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax access } => access.Name.GetLocation(),
            InvocationExpressionSyntax { Expression: MemberBindingExpressionSyntax binding } => binding.Name.GetLocation(),
            InvocationExpressionSyntax call => call.Expression.GetLocation(),
            ObjectCreationExpressionSyntax creation => creation.Type.GetLocation(),
            ImplicitObjectCreationExpressionSyntax creation => creation.NewKeyword.GetLocation(),
            var other => other.GetLocation(),
        };

    public bool IsInside(ShapeDefinition[] places) =>
        Enclosing.Any(symbol => places.Any(place => place.AppliesTo(symbol, Compilation)));
}
