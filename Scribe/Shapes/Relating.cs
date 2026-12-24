using System;
using System.Collections.Immutable;
using System.Linq;

namespace Scribe.Shapes;

/// <summary>Starts a <see cref="Relation"/> between two shapes.</summary>
public static class Relating
{
    /// <summary>
    ///     Say how matches of <paramref name="source"/> point at a type that matches <paramref name="target"/>:
    ///     <c>Handler.RelatedTo(Command, via => via.BaseType("Shop.Handler`1").TypeArgument(0))</c>.
    /// </summary>
    /// <param name="source">What does the pointing. Only its markers matter here.</param>
    /// <param name="target">What it points at. Only its markers matter here.</param>
    /// <param name="via">Where the target is named. With several, any of them makes a link.</param>
    public static Relation RelatedTo(
        this Shape source, TypeShape target, params Func<ReferencePaths, ReferencePath>[] via) =>
        Relate(source, through: null, target, via);

    /// <summary>
    ///     Point through something that a type contains, such as the apply methods of an aggregate. The
    ///     type stays the source of the relation, and the method is what gets underlined.
    /// </summary>
    public static RelationStart Through(this TypeShape source, Shape part)
    {
        if (source is null)
        {
            throw new ArgumentNullException(nameof(source));
        }

        return new RelationStart(source, part ?? throw new ArgumentNullException(nameof(part)));
    }

    internal static Relation Relate(
        Shape source, Shape? through, TypeShape target, Func<ReferencePaths, ReferencePath>[] via)
    {
        if (source is null)
        {
            throw new ArgumentNullException(nameof(source));
        }

        if (target is null)
        {
            throw new ArgumentNullException(nameof(target));
        }

        return via is null || via.Length == 0 || via.Contains(null!)
            ? throw new ArgumentException("Say where the target is named.", nameof(via))
            : new Relation(new RelationLinks(
                source, through, target, via.Select(static path => path(ReferencePaths.Instance)).ToImmutableArray()));
    }
}

/// <summary>A type and what it points through. See <see cref="Relating.Through"/>.</summary>
public sealed class RelationStart
{
    private readonly TypeShape _source;
    private readonly Shape _part;

    internal RelationStart(TypeShape source, Shape part)
    {
        _source = source;
        _part = part;
    }

    /// <inheritdoc cref="Relating.RelatedTo"/>
    public Relation RelatedTo(TypeShape target, params Func<ReferencePaths, ReferencePath>[] via) =>
        Relating.Relate(_source, _part, target, via);
}
