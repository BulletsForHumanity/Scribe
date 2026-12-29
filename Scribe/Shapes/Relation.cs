using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;

namespace Scribe;

/// <summary>
///     How matches of one shape point at types that match another, such as handlers at their command.
///     <see cref="Relating.RelatedTo"/> makes one.
/// </summary>
/// <remarks>
///     <para>A relation has rules of its own. To say how many there must be, use it in a counting rule on
///     either shape: <c>Command.MustHaveExactly(1, Handles)</c>.</para>
///     <para>A relation is immutable, like a shape.</para>
/// </remarks>
public sealed partial class Relation : RuleSource
{
    private readonly ImmutableArray<ShapeCheck> _checks;

    internal Relation(RelationLinks links)
        : this(links, ImmutableArray<ShapeCheck>.Empty)
    {
    }

    private Relation(RelationLinks links, ImmutableArray<ShapeCheck> checks)
    {
        Links = links;
        _checks = checks;
    }

    internal RelationLinks Links { get; }

    // The rules of a relation are rules of its source, without the ones the source has itself.
    internal override IEnumerable<ShapeDefinition> Definitions =>
        _checks.IsEmpty
            ? []
            : [_checks.Aggregate(Links.Source.WithoutRules(), static (shape, check) => shape.WithRule(check)).Definition];

    internal override IEnumerable<ExpectedType> Expects => Links.Expects;

    /// <summary>
    ///     Say how to write a missing link, so that a code fix can add it. Only needed after <c>Through</c>:
    ///     an attribute or a base type writes itself. Call it before adding rules.
    /// </summary>
    /// <example>
    ///     <code>
    ///         Applies.FixByAdding((aggregate, evt) =&gt;
    ///             $"[Applies&lt;{evt.Name}&gt;] public void Apply({evt.Name} e) {{ }}")
    ///     </code>
    /// </example>
    /// <param name="write">
    ///     Gets the source and the target, and returns one member as C#. Names that start with
    ///     <c>global::</c> are shortened where that is possible.
    /// </param>
    public Relation FixByAdding(Func<INamedTypeSymbol, INamedTypeSymbol, string> write) =>
        write is null ? throw new ArgumentNullException(nameof(write))
        : Links.Through is null ? throw new InvalidOperationException("Only a relation that goes Through a member needs this.")
        : !_checks.IsEmpty ? throw new InvalidOperationException("Call FixByAdding before adding rules.")
        : new Relation(Links.WrittenAs(write));

    /// <summary>
    ///     Leave out the links that <paramref name="predicate"/> returns <see langword="false"/> for. Call it
    ///     before adding rules.
    /// </summary>
    /// <param name="predicate">Gets the source and the target.</param>
    public Relation Where(Func<ISymbol, INamedTypeSymbol, bool> predicate) =>
        predicate is null ? throw new ArgumentNullException(nameof(predicate))
        : !_checks.IsEmpty ? throw new InvalidOperationException("Call Where before adding rules.")
        : new Relation(Links.Where(predicate));

    /// <summary>One model for every link, for a generator.</summary>
    /// <param name="context">The generator's context.</param>
    /// <param name="selector">Builds the model from the source and the target.</param>
    /// <typeparam name="TModel">Has to compare by value. Hold strings, never a symbol.</typeparam>
    public IncrementalValuesProvider<TModel> ToProvider<TModel>(
        IncrementalGeneratorInitializationContext context, Func<ISymbol, INamedTypeSymbol, TModel> selector)
        where TModel : IEquatable<TModel>
    {
        if (selector is null)
        {
            throw new ArgumentNullException(nameof(selector));
        }

        var links = Links;
        return Shape<EquatableArray<TModel>>
            .From<ISymbol>(links.Candidates.Definition, match => EquatableArray.From(
                links.From(match.Symbol, match.Compilation, match.CancellationToken)
                    .Select(link => selector(link.Source, link.Target))
                    .ToList()))
            .ToProvider(context)
            .SelectMany(static (models, _) => models);
    }

    /// <summary>
    ///     Add your own rule. <paramref name="predicate"/> gets the source and the target of a link and
    ///     returns <see langword="true"/> when they are fine together.
    /// </summary>
    /// <param name="predicate">Whether the link satisfies the rule.</param>
    /// <param name="id">Diagnostic ID.</param>
    /// <param name="title">One-line title.</param>
    /// <param name="message">Message. <c>{0}</c> is the source's name and <c>{1}</c> the target's.</param>
    /// <param name="severity">Severity.</param>
    public Relation Check(
        Func<ISymbol, INamedTypeSymbol, bool> predicate,
        string id,
        string title,
        string message,
        DiagnosticSeverity severity = DiagnosticSeverity.Warning) =>
        predicate is null
            ? throw new ArgumentNullException(nameof(predicate))
            : ForEachLink(
                null,
                severity,
                new DiagnosticSpec(id, title, message),
                (link, _, _) => predicate(link.Source, link.Target) ? null : Names(link));

    /// <summary>Add your own rule that needs the compilation, or whose message says more than the two names.</summary>
    /// <param name="predicate">Whether the source and the target are fine together.</param>
    /// <param name="id">Diagnostic ID.</param>
    /// <param name="title">One-line title.</param>
    /// <param name="message">Message.</param>
    /// <param name="messageArgs">What <paramref name="message"/> names. Without it, the source and the target.</param>
    /// <param name="severity">Severity.</param>
    public Relation Check(
        Func<ISymbol, INamedTypeSymbol, Compilation, bool> predicate,
        string id,
        string title,
        string message,
        Func<ISymbol, INamedTypeSymbol, Compilation, EquatableArray<string>>? messageArgs = null,
        DiagnosticSeverity severity = DiagnosticSeverity.Warning) =>
        predicate is null
            ? throw new ArgumentNullException(nameof(predicate))
            : ForEachLink(
                null,
                severity,
                new DiagnosticSpec(id, title, message),
                (link, compilation, _) => predicate(link.Source, link.Target, compilation)
                    ? null
                    : messageArgs?.Invoke(link.Source, link.Target, compilation) ?? Names(link));

    /// <summary>
    ///     The types that <paramref name="source"/> points at, for an analyzer of your own. It is empty when
    ///     <paramref name="source"/> doesn't match the relation's source.
    /// </summary>
    /// <param name="source">Usually a type.</param>
    /// <param name="compilation">The compilation that <paramref name="source"/> is from.</param>
    /// <param name="cancellationToken">Cancels the search.</param>
    public IReadOnlyList<INamedTypeSymbol> TargetsOf(
        ISymbol source, Compilation compilation, CancellationToken cancellationToken = default) =>
        Links.Source.IsMatch(source, compilation)
            ? Links.From(source, compilation, cancellationToken)
                .Select(static link => link.Target)
                .Distinct<INamedTypeSymbol>(SymbolEqualityComparer.Default)
                .ToList()
            : [];

    /// <summary>
    ///     What points at <paramref name="target"/>, for an analyzer of your own. The project is searched once
    ///     for each compilation, and also its references when the relation's source includes them.
    /// </summary>
    /// <param name="target">The type that is pointed at.</param>
    /// <param name="compilation">The compilation to search.</param>
    /// <param name="cancellationToken">Cancels the search.</param>
    public IReadOnlyList<ISymbol> SourcesOf(
        INamedTypeSymbol target, Compilation compilation, CancellationToken cancellationToken = default) =>
        Links.To((target ?? throw new ArgumentNullException(nameof(target))).OriginalDefinition, compilation, cancellationToken)
            .Select(static link => link.Source)
            .Distinct(SymbolEqualityComparer.Default)
            .ToList()!;

    private Relation TargetMatches(DiagnosticSpec? spec, DiagnosticSeverity severity, TypeShape? shape)
    {
        if (Links.LeadsToAllBases)
        {
            throw new InvalidOperationException(
                "AnyBaseType leads to every base type, also to object, so they can't all match. Leave this rule out.");
        }

        var target = shape ?? Links.Target;
        var what = target.Definition.DescribeOne();
        return Add(spec, severity, new DiagnosticSpec("SCRIBE311", "Wrong type", "'{0}' must be {1}"),
            (source, compilation, ct) => Links.AllFrom(source, compilation, ct)
                .Where(link => !target.Definition.AppliesTo(link.Target, compilation))
                .Select(link => new CheckFinding(EquatableArray.Create(link.Target.Name, what), Location: link.Place)));
    }

    private Relation SourceNested(DiagnosticSpec? spec, DiagnosticSeverity severity) =>
        Add(spec, severity, new DiagnosticSpec("SCRIBE312", "Must be nested", "'{0}' must be nested in '{1}'"),
            (source, compilation, ct) => Links.From(source, compilation, ct)
                .Where(static link => !IsInside(link.Source, link.Target))
                .Select(static link => new CheckFinding(Names(link), Nest(link.Source as INamedTypeSymbol, link.Target))));

    private Relation TargetNested(DiagnosticSpec? spec, DiagnosticSeverity severity) =>
        ForEachLink(spec, severity, new DiagnosticSpec("SCRIBE313", "Must be nested", "'{1}' must be nested in '{0}'"),
            static (link, _, _) => IsInside(link.Target, link.Source) ? null : Names(link),
            static link => Nest(link.Target, link.Source as INamedTypeSymbol));

    private Relation PointsBack(DiagnosticSpec? spec, DiagnosticSeverity severity, Relation other)
    {
        if (other is null)
        {
            throw new ArgumentNullException(nameof(other));
        }

        if (Links.Source is not TypeShape || other.Links.Source is not TypeShape)
        {
            throw new ArgumentException("Only relations between types can point back. Use Through for what a type contains.", nameof(other));
        }

        return ForEachLink(spec, severity, new DiagnosticSpec("SCRIBE314", "Must point back", "'{1}' must point back at '{0}'"),
            (link, compilation, ct) =>
                other.Links.Source.Definition.AppliesTo(link.Target, compilation)
                && other.Links.From(link.Target, compilation, ct).Any(back => Same(back.Target, link.Source))
                    ? null
                    : Names(link),
            link => link.Source is INamedTypeSymbol source ? other.Links.Missing(link.Target, source)?.ToFix(link.Target) : null);
    }

    private Relation Unique(DiagnosticSpec? spec, DiagnosticSeverity severity) =>
        Add(spec, severity, new DiagnosticSpec("SCRIBE315", "Must not repeat", "'{0}' points at '{1}' more than once"),
            (source, compilation, ct) => Links.From(source, compilation, ct)
                .GroupBy(static link => link.Target, (IEqualityComparer<INamedTypeSymbol>)SymbolEqualityComparer.Default)
                .SelectMany(links => links.Skip(1).Select(link => Repeated(links.First().Written(ct), link, link.Written(ct)))));

    private static CheckFinding Repeated(string first, RelationLink link, string second) =>
        new(EquatableArray.Create(Wording.NameOf(link.Source), link.Target.Name, first, second),
            link.IsAttribute
                ? FixData.For(FixKind.RemoveRepeated, null, "Remove [" + second + "]", ("first", first))
                : null,
            link.Place);

    private Relation NamedAfter(
        DiagnosticSpec? spec, DiagnosticSeverity severity, Func<INamedTypeSymbol, string> name)
    {
        if (name is null)
        {
            throw new ArgumentNullException(nameof(name));
        }

        return Add(spec, severity, new DiagnosticSpec("SCRIBE316", "Wrong name", "'{0}' must be named '{1}'"),
            (source, compilation, ct) => Links.From(source, compilation, ct)
                .GroupBy(static link => link.Carrier, SymbolEqualityComparer.Default)
                .Select(links => (carrier: links.Key!, names: links.Select(link => name(link.Target)).Distinct().ToList()))
                .Where(static entry => !entry.names.Contains(entry.carrier.Name))
                .Select(entry => new CheckFinding(
                    EquatableArray.Create(Wording.NameOf(entry.carrier), string.Join("' or '", entry.names)),
                    entry.carrier.CanBeReferencedByName
                        ? FixData.For(FixKind.RenameTo, null, "Rename to '" + entry.names[0] + "'", ("name", entry.names[0]))
                        : null,
                    SquiggleLocator.Resolve(entry.carrier, SquiggleAt.Identifier, ct))));
    }

    private Relation NoLoop(DiagnosticSpec? spec, DiagnosticSeverity severity) =>
        Links.Source is not TypeShape
            ? throw new InvalidOperationException("Only relations between types can form a loop. Use Through for what a type contains.")
            : ForEachLink(spec, severity, new DiagnosticSpec("SCRIBE317", "Must not form a loop", "'{0}' leads back to itself: {1}"),
                (link, compilation, ct) => PathBack(link, compilation, ct) is { } path
                    ? EquatableArray.Create(link.Source.Name, string.Join(" → ", path.Select(static type => type.Name)))
                    : null);

    // The shortest way from the link's target to its source, with the source at both ends.
    private List<ISymbol>? PathBack(RelationLink start, Compilation compilation, CancellationToken ct)
    {
        var cameFrom = new Dictionary<ISymbol, ISymbol>(SymbolEqualityComparer.Default) { [start.Target] = start.Source };
        var queue = new Queue<ISymbol>([start.Target]);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (Same(current, start.Source))
            {
                var path = new List<ISymbol> { current };
                do
                {
                    current = cameFrom[current];
                    path.Add(current);
                }
                while (!Same(current, start.Source));

                path.Reverse();
                return path;
            }

            if (!Links.Source.Definition.AppliesTo(current, compilation))
            {
                continue;
            }

            foreach (var next in Links.From(current, compilation, ct).Select(static link => link.Target))
            {
                if (!cameFrom.ContainsKey(next))
                {
                    cameFrom.Add(next, current);
                    queue.Enqueue(next);
                }
            }
        }

        return null;
    }

    private Relation ForEachLink(
        DiagnosticSpec? spec,
        DiagnosticSeverity severity,
        DiagnosticSpec defaults,
        Func<RelationLink, Compilation, CancellationToken, EquatableArray<string>?> judge,
        Func<RelationLink, ImmutableDictionary<string, string?>?>? fix = null) =>
        Add(spec, severity, defaults, (source, compilation, ct) => Links.From(source, compilation, ct)
            .Select(link => (link, args: judge(link, compilation, ct)))
            .Where(static entry => entry.args is not null)
            .Select(entry => new CheckFinding(entry.args!.Value, fix?.Invoke(entry.link), entry.link.Place)));

    private Relation Add(
        DiagnosticSpec? spec,
        DiagnosticSeverity severity,
        DiagnosticSpec defaults,
        Func<ISymbol, Compilation, CancellationToken, IEnumerable<CheckFinding>> find)
    {
        var diagnostic = RuleIds.Resolve(spec, defaults, severity);
        return new(Links, _checks.Add(new ShapeCheck(
            Id: diagnostic.Id!,
            Title: diagnostic.Title!,
            MessageFormat: diagnostic.Message!,
            Severity: diagnostic.Severity!.Value,
            SquiggleAt: diagnostic.Target ?? SquiggleAt.Identifier,
            FixKind: diagnostic.Fix?.Kind ?? FixKind.None,
            Find: find)));
    }

    private static EquatableArray<string> Names(RelationLink link) =>
        EquatableArray.Create(Wording.NameOf(link.Source), link.Target.Name);

    // Only for what the code fix can do: move it within the file, or wrap it in another part of the outer type.
    private static ImmutableDictionary<string, string?>? Nest(INamedTypeSymbol? inner, INamedTypeSymbol? outer) =>
        inner is { ContainingType: null, IsFileLocal: false, MightContainExtensionMethods: false, DeclaringSyntaxReferences.Length: 1 }
        && outer?.DeclaringSyntaxReferences.FirstOrDefault() is { } declaration
        && outer.Name != inner.Name
        && outer.TypeParameters.All(parameter => parameter.Name != inner.Name)
        && outer.GetMembers(inner.Name).All(member => member is INamedTypeSymbol other && other.Arity != inner.Arity)
        && (declaration.SyntaxTree == inner.DeclaringSyntaxReferences[0].SyntaxTree
            || (outer is { ContainingType: null, IsGenericType: false } && Same(inner.ContainingNamespace, outer.ContainingNamespace)))
            ? FixData.For(FixKind.NestInside, outer, $"Move '{inner.Name}' into '{outer.Name}'",
                ("inner", DocumentationCommentId.CreateDeclarationId(inner)!))
            : null;

    private static bool Same(ISymbol left, ISymbol right) =>
        SymbolEqualityComparer.Default.Equals(left.OriginalDefinition, right.OriginalDefinition);

    private static bool IsInside(ISymbol inner, ISymbol outer)
    {
        for (var type = inner.ContainingType; type is not null; type = type.ContainingType)
        {
            if (Same(type, outer))
            {
                return true;
            }
        }

        return false;
    }
}
