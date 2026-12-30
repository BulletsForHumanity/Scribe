using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Scribe;

/// <summary>One symbol that points at a type.</summary>
/// <param name="Source">The match of the relation's source.</param>
/// <param name="Carrier">What names the target: the source itself, or what it contains.</param>
/// <param name="Target">The type it names, without type arguments.</param>
/// <param name="Location">Where it names it, if that is a place of its own.</param>
internal sealed record RelationLink(ISymbol Source, ISymbol Carrier, INamedTypeSymbol Target, Location? Location)
{
    /// <summary>What to underline when the link is wrong.</summary>
    public Location? Place =>
        Location ?? (ReferenceEquals(Carrier, Source)
            ? null
            : SquiggleLocator.Resolve(Carrier, SquiggleAt.Identifier, CancellationToken.None));

    /// <summary>Whether an attribute names the target.</summary>
    public bool IsAttribute => Node(CancellationToken.None) is AttributeSyntax;

    /// <summary>What names the target, as it stands in the code: <c>AppliedBy&lt;Order&gt;</c>.</summary>
    public string Written(CancellationToken ct) => Node(ct)?.ToString() ?? Wording.NameOf(Carrier);

    private SyntaxNode? Node(CancellationToken ct) => Location?.SourceTree?.GetRoot(ct).FindNode(Location.SourceSpan);
}

/// <summary>How a relation finds its links. Rules don't change it, so every copy of a relation shares one.</summary>
internal sealed class RelationLinks
{
    private readonly ImmutableArray<ReferencePath> _paths;
    private readonly Func<ISymbol, INamedTypeSymbol, bool>? _where;
    private readonly Func<INamedTypeSymbol, INamedTypeSymbol, string>? _write;

    public RelationLinks(
        Shape source,
        Shape? through,
        TypeShape target,
        ImmutableArray<ReferencePath> paths,
        Func<ISymbol, INamedTypeSymbol, bool>? where = null,
        Func<INamedTypeSymbol, INamedTypeSymbol, string>? write = null)
    {
        Source = source;
        Through = through;
        Target = target;
        _paths = paths;
        _where = where;
        _write = write;
    }

    public Shape Source { get; }

    public Shape? Through { get; }

    public TypeShape Target { get; }

    /// <summary>Whether a path leads to every base class and interface, so also to <c>object</c>.</summary>
    public bool LeadsToAllBases => _paths.Any(static path => path.IsAnyBaseType);

    /// <summary>
    ///     <see cref="Source"/>, without what surely has no link. A generator looks at far fewer types
    ///     with it.
    /// </summary>
    public Shape Candidates =>
        Through is null && Source is TypeShape types && _paths.All(static path => path.IsAnyBaseType)
            ? types.InheritingFrom(Target)
            : Source;

    public RelationLinks Where(Func<ISymbol, INamedTypeSymbol, bool> predicate) =>
        new(Source, Through, Target, _paths, _where is null
            ? predicate
            : (source, target) => _where(source, target) && predicate(source, target), _write);

    public RelationLinks WrittenAs(Func<INamedTypeSymbol, INamedTypeSymbol, string> write) =>
        new(Source, Through, Target, _paths, _where, write);

    /// <summary>The places that name a target, for a code fix that creates it.</summary>
    public IEnumerable<ExpectedType> Expects => _paths.Select(path => new ExpectedType(Through ?? Source, path, Target));

    /// <summary>What <paramref name="source"/> is missing to point at <paramref name="target"/>, if that is known.</summary>
    public Addition? Missing(INamedTypeSymbol source, INamedTypeSymbol target) =>
        _write is not null
            ? new Addition(AdditionKind.Member, _write(source, target), Through!.Definition.DescribeOne())
            : Through is null && Addition.NameOf(target) is { } name
                ? Reference(name)
                : null;

    /// <summary>A new match of the source that points at <paramref name="target"/>, if a code fix can write one.</summary>
    public (string Name, string Text)? Draft(INamedTypeSymbol target)
    {
        if (Source is not TypeShape source || Through is not null
            || Addition.NameOf(target) is not { } targetName
            || Reference(targetName) is not { } reference)
        {
            return null;
        }

        var name = TypeDraft.NameFor(source, target);
        return TypeDraft.Write(source.Rules, name, reference) is { } text ? (name, text) : null;
    }

    private Addition? Reference(string target) =>
        _paths.FirstOrDefault(static path => path.Write is not null)?.Write!(target);

    /// <summary>Every type that a match of the source names, whether or not it is a match of the target.</summary>
    public IEnumerable<RelationLink> AllFrom(ISymbol source, Compilation compilation, CancellationToken ct)
    {
        var carriers = Through is null
            ? [source]
            : (Through.Definition.PartsOf(source) ?? [])
                .Where(part => Through.Definition.AppliesTo(part, compilation));
        foreach (var carrier in carriers)
        {
            ct.ThrowIfCancellationRequested();
            foreach (var reference in _paths.SelectMany(path => path.Find(carrier, ct)))
            {
                // The compiler already reports a name it can't find.
                if (reference.Type is INamedTypeSymbol { TypeKind: not TypeKind.Error, OriginalDefinition: var target }
                    && _where?.Invoke(source, target) != false)
                {
                    yield return new RelationLink(source, carrier, target, reference.Location);
                }
            }
        }
    }

    /// <summary>The links from a match of the source to matches of the target.</summary>
    public IEnumerable<RelationLink> From(ISymbol source, Compilation compilation, CancellationToken ct) =>
        AllFrom(source, compilation, ct).Where(link => Target.Definition.AppliesTo(link.Target, compilation));

    /// <summary>The links from anywhere in the project to <paramref name="target"/>.</summary>
    public IEnumerable<RelationLink> To(ISymbol target, Compilation compilation, CancellationToken ct) =>
        RelationIndex.For(compilation).LinksOf(this, ct)[target];
}

/// <summary>
///     Who points at whom in one compilation. Relations share the list of types, so the project is walked
///     once, however many relations there are.
/// </summary>
internal sealed class RelationIndex
{
    private static readonly ConditionalWeakTable<Compilation, RelationIndex> s_indexes = new();

    private readonly object _gate = new();
    private readonly Dictionary<RelationLinks, ILookup<ISymbol, RelationLink>> _byTarget = new();
    private readonly Dictionary<ShapeDefinition, List<ISymbol>> _matches = new();
    private readonly Dictionary<RelationLinks, RelationLoops> _loops = new();
    private readonly Compilation _compilation;
    private List<INamedTypeSymbol>? _types;

    private RelationIndex(Compilation compilation) => _compilation = compilation;

    public static RelationIndex For(Compilation compilation) =>
        s_indexes.GetValue(compilation, static key => new RelationIndex(key));

    public ILookup<ISymbol, RelationLink> LinksOf(RelationLinks relation, CancellationToken ct)
    {
        lock (_gate)
        {
            if (_byTarget.TryGetValue(relation, out var links))
            {
                return links;
            }

            links = MatchesOf(relation.Source.Definition, ct)
                .SelectMany(source => relation.From(source, _compilation, ct))
                .ToLookup(static link => (ISymbol)link.Target, SymbolEqualityComparer.Default);
            _byTarget.Add(relation, links);
            return links;
        }
    }

    /// <summary>
    ///     The shortest way from the link's target back to its source, with the source at both ends, or
    ///     <see langword="null"/> when there is none.
    /// </summary>
    public IReadOnlyList<ISymbol>? LoopOf(RelationLinks relation, RelationLink link, CancellationToken ct)
    {
        lock (_gate)
        {
            if (!_loops.TryGetValue(relation, out var loops))
            {
                _loops.Add(relation, loops = new RelationLoops(relation, _compilation));
            }

            return loops.PathBack(link, ct);
        }
    }

    /// <summary>Every match of <paramref name="shape"/> in the project, and in references if it includes them.</summary>
    public IReadOnlyList<ISymbol> MatchesOf(ShapeDefinition shape, CancellationToken ct)
    {
        lock (_gate)
        {
            if (!_matches.TryGetValue(shape, out var matches))
            {
                _matches.Add(shape, matches = Search(shape, ct));
            }

            return matches;
        }
    }

    private List<ISymbol> Search(ShapeDefinition source, CancellationToken ct)
    {
        if (_types is null)
        {
            var types = new List<INamedTypeSymbol>();
            NamespaceWalker.WalkLocalAssembly(_compilation, type => types.Add(type), ct);
            _types = types;
        }

        var sources = new List<ISymbol>();
        Collect(source is AssemblyDefinition ? [_compilation.Assembly] : _types.SelectMany(source.SymbolsOf));
        if (source.IncludesReferences)
        {
            Collect(source.CandidatesInReferences(_compilation, ct));
        }

        return sources;

        void Collect(IEnumerable<ISymbol> candidates)
        {
            foreach (var symbol in candidates)
            {
                ct.ThrowIfCancellationRequested();
                if (source.AppliesTo(symbol, _compilation))
                {
                    sources.Add(symbol);
                }
            }
        }
    }
}
