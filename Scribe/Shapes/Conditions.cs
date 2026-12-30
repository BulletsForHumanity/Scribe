using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;

namespace Scribe;

/// <summary>Filters that look at what a symbol contains or is related to, and rules that depend on them.</summary>
public static class Conditions
{
    /// <summary>
    ///     Look only at matches that contain a match of each of <paramref name="parts"/>, such as types with
    ///     an apply method. Use <c>MustHaveAll</c> to report the others.
    /// </summary>
    public static TShape Having<TShape>(this TShape shape, params Shape[] parts)
        where TShape : Shape =>
        CountingRules.Checked(shape, parts).Select(CountingRules.Countable.Of).Aggregate(shape, With);

    /// <summary>
    ///     Look only at matches that each of <paramref name="relations"/> links to something, from either end:
    ///     <c>Aggregate.Having(Updates)</c> are the aggregates that an event updates.
    /// </summary>
    public static TShape Having<TShape>(this TShape shape, params Relation[] relations)
        where TShape : Shape =>
        CountingRules.Checked(shape, relations).Aggregate(shape, With);

    /// <summary>
    ///     Add rules that only hold for some matches: <c>Handler.When(it => it.Concrete(), then => then.MustBeSealed())</c>.
    /// </summary>
    /// <param name="shape">The shape.</param>
    /// <param name="condition">Adds filters. The rules hold for matches that have them all.</param>
    /// <param name="then">Adds the rules for those.</param>
    /// <param name="otherwise">Adds rules for the other matches.</param>
    public static TShape When<TShape>(
        this TShape shape,
        Func<TShape, TShape> condition,
        Func<TShape, TShape> then,
        Func<TShape, TShape>? otherwise = null)
        where TShape : Shape
    {
        if (shape is null)
        {
            throw new ArgumentNullException(nameof(shape));
        }

        if (condition is null)
        {
            throw new ArgumentNullException(nameof(condition));
        }

        if (then is null)
        {
            throw new ArgumentNullException(nameof(then));
        }

        var bare = (TShape)shape.WithoutRules();
        var chosen = condition(bare);
        if (chosen.Definition.Checks.Any())
        {
            throw new ArgumentException("A condition takes filters, such as Concrete(). Rules belong in the next argument.", nameof(condition));
        }

        var rules = Rules(bare, then, nameof(then)).Select(check => OnlyIf(check, chosen, expected: true));
        if (otherwise is not null)
        {
            rules = rules.Concat(
                Rules(bare, otherwise, nameof(otherwise)).Select(check => OnlyIf(check, chosen, expected: false)));
        }

        return (TShape)rules.Aggregate((Shape)shape, static (current, check) => current.WithRule(check));
    }

    private static IEnumerable<ShapeCheck> Rules<TShape>(
        TShape bare, Func<TShape, TShape> add, string argument)
        where TShape : Shape
    {
        var shape = add(bare);
        return shape.HasFiltersOf(bare)
            ? shape.Definition.Checks
            : throw new ArgumentException("Only rules can be added here. Filters belong in the condition.", argument);
    }

    private static ShapeCheck OnlyIf(ShapeCheck check, Shape condition, bool expected)
    {
        var (find, outer) = (check.Find, check.Condition);
        return check with
        {
            Find = (symbol, compilation, ct) => Holds(symbol, compilation) ? find(symbol, compilation, ct) : [],
            Condition = (symbol, compilation) => Holds(symbol, compilation) && outer?.Invoke(symbol, compilation) != false,
        };

        bool Holds(ISymbol symbol, Compilation compilation) =>
            condition.Definition.AppliesTo(symbol, compilation) == expected;
    }

    private static TShape With<TShape>(TShape shape, CountingRules.Countable part)
        where TShape : Shape =>
        (TShape)shape.AddFilter(SymbolFilter.Where(
            (symbol, compilation) => part.Find(symbol, compilation, CancellationToken.None).Any(),
            (part.IsInside ? "with " : "related to ") + part.What.Definition.DescribeOne()));
}
