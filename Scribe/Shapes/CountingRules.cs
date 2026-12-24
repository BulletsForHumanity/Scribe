using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;

namespace Scribe;

/// <summary>
///     Rules about how many of something a type or a method contains: methods, properties, nested types,
///     parameters and so on.
/// </summary>
/// <remarks>
///     <para>What is counted is itself a shape. Only its markers matter here. Its own rules are reported by
///     its own analyzer.</para>
///     <para>Something missing is reported on the name of the container, and something that is too many on each
///     one of them. Only what the container declares itself counts, unless the shape says
///     <c>IncludingInherited()</c>.</para>
///     <para>With a <see cref="Relation"/>, what is counted is what the symbol is related to, from either end:
///     <c>Command.MustHaveExactly(1, Handles)</c>. That is always reported on the symbol itself.</para>
///     <para>Your own diagnostic goes last: <c>MustHaveExactly(1, Handler, "SHOP020")</c>. With more than four
///     shapes, put them in brackets.</para>
///     <para>Scribe.Scriptorium generates the methods.</para>
/// </remarks>
public static partial class CountingRules
{
    /// <summary>
    ///     What messages call a match of this shape, such as <c>apply method</c>. Without it they describe
    ///     the markers: <c>method with [Applies]</c>. A message that starts with "Type" or "Member" starts with
    ///     this name instead.
    /// </summary>
    /// <param name="shape">The shape to name.</param>
    /// <param name="name">A noun in the singular, without an article.</param>
    public static TShape CalledA<TShape>(this TShape shape, string name)
        where TShape : Shape =>
        string.IsNullOrEmpty(name)
            ? throw new ArgumentException("Name must not be empty.", nameof(name))
            : (TShape)shape.WithLabel(shape.Label with { Name = name });

    /// <summary>
    ///     Say how to write a match of this shape, so that a code fix can add one that a counting rule
    ///     misses.
    /// </summary>
    /// <example><code>Stencil.Methods().Named("^Validate$").FixByAdding(type =&gt; "public void Validate() { }")</code></example>
    /// <param name="shape">The shape to write.</param>
    /// <param name="write">
    ///     Gets the type that misses it, and returns one member as C#. Names that start with <c>global::</c>
    ///     are shortened where that is possible.
    /// </param>
    public static TShape FixByAdding<TShape>(this TShape shape, Func<INamedTypeSymbol, string> write)
        where TShape : Shape =>
        shape is ParameterShape or TypeParameterShape
            ? throw new ArgumentException("Only something that a type contains can be added.", nameof(shape))
            : (TShape)shape.WithLabel(
                shape.Label with { Write = write ?? throw new ArgumentNullException(nameof(write)) });

    private static TShape Count<TShape>(
        TShape shape, int min, int? max, DiagnosticSpec? spec, DiagnosticSeverity severity, Shape[] parts)
        where TShape : Shape =>
        Count(shape, min, max, spec, severity, Checked(shape, parts).Select(Countable.Of).ToArray());

    private static TShape Count<TShape>(
        TShape shape, int min, int? max, DiagnosticSpec? spec, DiagnosticSeverity severity, Relation[] relations)
        where TShape : Shape =>
        Count(shape, min, max, spec, severity, Checked(shape, relations));

    private static TShape Count<TShape>(
        TShape shape, int min, int? max, DiagnosticSpec? spec, DiagnosticSeverity severity, Countable[] parts)
        where TShape : Shape
    {
        if (min < 0 || max < min)
        {
            throw new ArgumentOutOfRangeException(nameof(min), "A count must not be negative, and the minimum not above the maximum.");
        }

        var expected = Expect(min, max, parts);
        return Add(shape, spec, severity, new DiagnosticSpec(
            Id: max == 0 ? "SCRIBE302" : "SCRIBE301",
            Title: max == 0 ? "Must not contain" : "Must contain the right number",
            Message: "'{0}' must " + (max == 0 ? "not have {1}" : "have {1}, but has {2}")),
            (owner, compilation, ct) =>
            {
                var symbols = parts.SelectMany(part => part.Find(owner, compilation, ct))
                    .Distinct<ISymbol>(SymbolEqualityComparer.Default)
                    .ToList();
                if (symbols.Count >= min && !(symbols.Count > max))
                {
                    return [];
                }

                // What is related can be in another file, and an editor only shows what belongs to the open one.
                var isInside = parts.All(static part => part.IsInside);
                var args = EquatableArray.Create(
                    Wording.NameOf(owner),
                    expected,
                    symbols.Count == 0 ? "none"
                        : isInside || symbols.Count == 1 ? Number(symbols.Count)
                        : Number(symbols.Count) + ": " + string.Join(", ", symbols.Select(Wording.NameOf)));
                return symbols.Count < min ? [new CheckFinding(args, FixFor(parts, owner))]
                    : isInside ? OnEach(symbols, args)
                    : [new CheckFinding(args)];
            },
            parts);
    }

    private static TShape All<TShape>(
        TShape shape, DiagnosticSpec? spec, DiagnosticSeverity severity, Shape[] parts)
        where TShape : Shape =>
        All(shape, spec, severity, Checked(shape, parts).Select(Countable.Of).ToArray());

    private static TShape All<TShape>(
        TShape shape, DiagnosticSpec? spec, DiagnosticSeverity severity, Relation[] relations)
        where TShape : Shape =>
        All(shape, spec, severity, Checked(shape, relations));

    private static TShape All<TShape>(
        TShape shape, DiagnosticSpec? spec, DiagnosticSeverity severity, Countable[] parts)
        where TShape : Shape =>
        Add(shape, spec, severity, new DiagnosticSpec(
            Id: "SCRIBE303",
            Title: "Must contain one of each",
            Message: "'{0}' must have {1}"),
            (owner, compilation, ct) => parts
                .Where(part => !part.Find(owner, compilation, ct).Any())
                .Select(part => new CheckFinding(EquatableArray.Create(
                    Wording.NameOf(owner), part.What.Definition.DescribeOne()), FixFor([part], owner))),
            parts);

    // The first alternative that can be written.
    private static ImmutableDictionary<string, string?>? FixFor(Countable[] parts, ISymbol owner) =>
        owner is INamedTypeSymbol type
            ? parts.Select(part => part.Fix(type)).FirstOrDefault(static fix => fix is not null)
            : null;

    private static TShape Add<TShape>(
        TShape shape,
        DiagnosticSpec? spec,
        DiagnosticSeverity severity,
        DiagnosticSpec defaults,
        Func<ISymbol, Compilation, CancellationToken, IEnumerable<CheckFinding>> find,
        Countable[] parts)
        where TShape : Shape
    {
        var diagnostic = RuleIds.Resolve(spec, defaults, severity);
        return (TShape)shape.WithRule(new ShapeCheck(
            Id: diagnostic.Id!,
            Title: diagnostic.Title!,
            MessageFormat: diagnostic.Message!,
            Severity: diagnostic.Severity!.Value,
            SquiggleAt: diagnostic.Target ?? SquiggleAt.Identifier,
            FixKind: diagnostic.Fix?.Kind ?? FixKind.None,
            Find: find)
        {
            Expects = parts.SelectMany(static part => part.Expects).ToImmutableArray(),
        });
    }

    internal static Shape[] Checked(Shape shape, Shape[] parts)
    {
        if (shape is null)
        {
            throw new ArgumentNullException(nameof(shape));
        }

        if (parts is null || parts.Length == 0 || parts.Contains(null!))
        {
            throw new ArgumentException("At least one shape is needed, and none may be null.", nameof(parts));
        }

        return parts.FirstOrDefault(part => !shape.CanContain(part)) is { } wrong
            ? throw new ArgumentException(
                $"The shape is {shape.Definition.DescribeOne()}, which can't contain {wrong.Definition.DescribeOne()}.",
                nameof(parts))
            : parts;
    }

    internal static Countable[] Checked(Shape shape, Relation[] relations)
    {
        if (shape is null)
        {
            throw new ArgumentNullException(nameof(shape));
        }

        return relations is null || relations.Length == 0 || relations.Contains(null!)
            ? throw new ArgumentException("At least one relation is needed, and none may be null.", nameof(relations))
            : relations.Select(relation => Countable.Of(shape, relation.Links)).ToArray();
    }

    private static IEnumerable<CheckFinding> OnEach(IEnumerable<ISymbol> symbols, EquatableArray<string> args)
    {
        // Inherited ones may sit in another project, which leaves only the container to point at.
        var inSource = symbols
            .Where(static symbol => symbol.DeclaringSyntaxReferences.Length > 0)
            .Select(symbol => new CheckFinding(
                args, Location: SquiggleLocator.Resolve(symbol, SquiggleAt.Identifier, CancellationToken.None)))
            .ToList();
        return inSource.Count > 0 ? inSource : [new CheckFinding(args)];
    }

    private static string Expect(int min, int? max, Countable[] parts)
    {
        var plural = (max ?? min) > 1;
        var what = string.Join(" or ", parts.Select(part => part.What.Definition.Describe(plural)));
        return max == 0 ? Wording.WithArticle(what)
            : max is null ? $"at least {Number(min)} {what}"
            : min == 0 ? $"at most {Number(max.Value)} {what}"
            : min == max ? $"exactly {Number(min)} {what}"
            : $"between {Number(min)} and {Number(max.Value)} {what}";
    }

    private static string Number(int count) =>
        count == 1 ? "one" : count.ToString(CultureInfo.InvariantCulture);

    /// <summary>Something to count: what a symbol contains, or what it is related to.</summary>
    internal sealed record Countable(
        Shape What, bool IsInside, Func<ISymbol, Compilation, CancellationToken, IEnumerable<ISymbol>> Find)
    {
        /// <summary>Data for the code fix that gives a type one of these.</summary>
        public Func<INamedTypeSymbol, ImmutableDictionary<string, string?>?> Fix { get; init; } = static _ => null;

        public IEnumerable<ExpectedType> Expects { get; init; } = [];

        public static Countable Of(Shape part) => new(part, IsInside: true, (owner, compilation, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return (part.Definition.PartsOf(owner) ?? [])
                .Where(symbol => part.Definition.AppliesTo(symbol, compilation));
        })
        {
            Fix = owner => part.Label.Write is { } write
                ? new Addition(AdditionKind.Member, write(owner), part.Definition.DescribeOne()).ToFix(owner)
                : null,
        };

        // From either end: a command has handlers, and a handler has a command.
        public static Countable Of(Shape owner, RelationLinks links) =>
            IsEnd(owner, links.Source, links.Target)
                ? new(links.Target, IsInside: false, (symbol, compilation, ct) =>
                    links.From(symbol, compilation, ct).Select(static link => link.Target)) { Expects = links.Expects }
            : IsEnd(owner, links.Target, links.Source)
                ? new(links.Source, IsInside: false, (symbol, compilation, ct) =>
                    links.To(symbol, compilation, ct).Select(static link => link.Source))
                {
                    Expects = links.Expects,
                    Fix = target => links.Draft(target) is var (name, text)
                        ? FixData.For(FixKind.CreateType, target, $"Create '{name}'", ("name", name), ("text", text))
                        : null,
                }
            : throw new ArgumentException(
                $"The relation is between {links.Source.Definition.DescribeOne()} and "
                + $"{links.Target.Definition.DescribeOne()}, not {owner.Definition.DescribeOne()}. "
                + "Keep the shape in a variable, and use that one here and in RelatedTo.",
                nameof(owner));

        // The shape itself, or one with more markers. When both ends would do, the one with more markers is meant.
        private static bool IsEnd(Shape owner, Shape end, Shape other) =>
            owner.HasMarkersOf(end)
            || (!owner.HasMarkersOf(other)
                && end.Definition.Covers(owner.Definition)
                && (!other.Definition.Covers(owner.Definition)
                    || (other.Definition.Covers(end.Definition) && !end.Definition.Covers(other.Definition))));
    }
}
