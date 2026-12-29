using System;
using System.Collections.Immutable;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Scribe;

// Which types a shape looks at, and what it makes of them. Nothing here reports a diagnostic,
// except the kind rules at the end.
public sealed partial class TypeShape
{
    /// <summary>
    ///     Look only at types that implement the interface named by <paramref name="metadataName"/>,
    ///     directly or through a base type. A second call asks for both interfaces.
    /// </summary>
    /// <param name="metadataName">
    ///     CLR metadata name. A generic interface needs its arity (<c>Ns.IWidget`1</c>), and any
    ///     construction of it matches.
    /// </param>
    public TypeShape Implementing(string metadataName) =>
        WithFilter(SymbolFilter.Implementing(ValidName(metadataName)));

    /// <summary>
    ///     Look only at types that implement <typeparamref name="T"/>. For an open generic interface,
    ///     pass the metadata name instead.
    /// </summary>
    public TypeShape Implementing<T>()
        where T : class
        => Implementing(MetadataName.Of(typeof(T)));

    /// <summary>
    ///     Look only at types that have the class named by <paramref name="metadataName"/> among their
    ///     base classes. The class itself doesn't match.
    /// </summary>
    /// <param name="metadataName">CLR metadata name, with the arity of a generic class (<c>Ns.Handler`1</c>).</param>
    public TypeShape DerivedFrom(string metadataName) =>
        WithFilter(SymbolFilter.DerivedFrom(ValidName(metadataName)));

    /// <summary>Look only at types that have <typeparamref name="T"/> among their base classes.</summary>
    public TypeShape DerivedFrom<T>()
        where T : class
        => DerivedFrom(MetadataName.Of(typeof(T)));

    /// <summary>
    ///     Look only at types that have a match of <paramref name="ancestor"/> among their base classes and
    ///     interfaces, directly or through another type. Only the filters of <paramref name="ancestor"/> count. The
    ///     match itself is skipped, unless it inherits from another one.
    /// </summary>
    /// <remarks>
    ///     To know which one it is, use a relation: <c>RelatedTo(ancestor, via => via.AnyBaseType())</c>. This is
    ///     fast when <paramref name="ancestor"/> has a <c>WithAttribute</c>, <c>Implementing</c> or
    ///     <c>DerivedFrom</c> filter. Otherwise a generator looks at every type after every edit.
    /// </remarks>
    /// <example>
    ///     <code>
    ///         Stencil.Types().InheritingFrom(Stencil.Types().WithAttribute("Shop.PolymorphicAttribute"))
    ///     </code>
    /// </example>
    public TypeShape InheritingFrom(TypeShape ancestor) =>
        WithFilter(SymbolFilter.InheritingFrom(ancestor ?? throw new ArgumentNullException(nameof(ancestor))));

    /// <summary>
    ///     Look only at types that carry the attribute named by <paramref name="metadataName"/>.
    ///     Use <see cref="MustHaveAttribute(string, DiagnosticSpec?)"/> to report types without it. A
    ///     second call asks for both attributes.
    /// </summary>
    /// <remarks>
    ///     The first attribute is the fastest filter for a generator, because the compiler keeps an index
    ///     of them. Its arguments are in <see cref="ShapeMatch{TSymbol}.Attribute"/>.
    /// </remarks>
    /// <param name="metadataName">
    ///     CLR metadata name. A generic attribute needs its arity (<c>Ns.WidgetAttribute`1</c>), and a
    ///     nested one a plus sign (<c>Ns.Outer+WidgetAttribute</c>).
    /// </param>
    public TypeShape WithAttribute(string metadataName) =>
        WithFilter(SymbolFilter.WithAttribute(ValidName(metadataName)));

    /// <summary>Look only at types that carry <paramref name="attribute"/>, and check its rules there.</summary>
    public TypeShape WithAttribute(AttributeShape attribute) =>
        attribute is null
            ? throw new ArgumentNullException(nameof(attribute))
            : attribute.AddTo(WithAttribute(attribute.Name));

    /// <summary>Require <paramref name="attribute"/>, and check its rules.</summary>
    public TypeShape MustHaveAttribute(AttributeShape attribute, DiagnosticSpec? spec = null) =>
        attribute is null
            ? throw new ArgumentNullException(nameof(attribute))
            : attribute.AddTo(MustHaveAttribute(attribute.Name, spec));

    /// <summary>As <see cref="MustHaveAttribute(AttributeShape, DiagnosticSpec?)"/>, but a missing attribute is a warning.</summary>
    public TypeShape ShouldHaveAttribute(AttributeShape attribute, DiagnosticSpec? spec = null) =>
        attribute is null
            ? throw new ArgumentNullException(nameof(attribute))
            : attribute.AddTo(ShouldHaveAttribute(attribute.Name, spec));

    /// <summary>As <see cref="MustHaveAttribute(AttributeShape, DiagnosticSpec?)"/>, but a missing attribute is a suggestion.</summary>
    public TypeShape CouldHaveAttribute(AttributeShape attribute, DiagnosticSpec? spec = null) =>
        attribute is null
            ? throw new ArgumentNullException(nameof(attribute))
            : attribute.AddTo(CouldHaveAttribute(attribute.Name, spec));

    /// <summary>Look only at types that carry attribute <typeparamref name="T"/>.</summary>
    public TypeShape WithAttribute<T>()
        where T : Attribute
        => WithAttribute(MetadataName.Of(typeof(T)));

    /// <summary>
    ///     Look only at types whose name matches a regular expression, such as <c>Handler$</c>. Use
    ///     <see cref="MustBeNamed(string, DiagnosticSpec?)"/> to report the others.
    /// </summary>
    public TypeShape Named(string pattern)
    {
        var regex = ValidPattern(pattern);
        return WithFilter(SymbolFilter.Named(regex));
    }

    /// <summary>
    ///     Look only at types whose namespace matches a regular expression, such as
    ///     <c>^Shop\.Orders($|\.)</c>. The global namespace is an empty string. Use
    ///     <see cref="MustBeInNamespace(string, DiagnosticSpec?)"/> to report the others.
    /// </summary>
    public TypeShape InNamespace(string pattern)
    {
        var regex = ValidPattern(pattern);
        return WithFilter(SymbolFilter.InNamespace(regex));
    }

    /// <summary>
    ///     Look only at types of some kinds. When the kind is a requirement, use
    ///     <c>MustBeOfKind</c> instead, so that a marked type of the wrong kind is reported.
    /// </summary>
    public TypeShape OfKind(TypeKinds kinds) =>
        With(_rules with { Kinds = _rules.Kinds & ValidKinds(kinds) });

    /// <summary>
    ///     Look only at types that can have instances of their own. Interfaces, abstract classes
    ///     and static classes are skipped.
    /// </summary>
    public TypeShape Concrete() =>
        WithFilter(SymbolFilter.Where(
            static type => ((INamedTypeSymbol)type).TypeKind != TypeKind.Interface && !type.IsAbstract && !type.IsStatic));

    /// <summary>
    ///     Look only at types nested directly inside a match of <paramref name="owner"/>. Only its
    ///     filters count, not its rules. Use <c>MustBeNestedIn</c> to report the others.
    /// </summary>
    public TypeShape NestedIn(TypeShape owner) =>
        WithFilter(SymbolFilter.InsideOf(owner ?? throw new ArgumentNullException(nameof(owner))));

    /// <summary>
    ///     Look only at types that pass <paramref name="predicate"/>. Use <see cref="Check"/> to report
    ///     the others.
    /// </summary>
    public TypeShape Matching(Func<INamedTypeSymbol, bool> predicate) =>
        predicate is null
            ? throw new ArgumentNullException(nameof(predicate))
            : WithFilter(SymbolFilter.Where(type => predicate((INamedTypeSymbol)type)));

    /// <summary>
    ///     Look only at types that have the filters of at least one alternative.
    /// </summary>
    /// <example>
    ///     <code>
    ///         Stencil.Types().MatchingAnyOf(
    ///             type =&gt; type.Implementing("Shop.IWidget"),
    ///             type =&gt; type.WithAttribute("Shop.WidgetAttribute"))
    ///     </code>
    /// </example>
    /// <param name="alternatives">Each adds filters to an empty shape. Rules aren't allowed here.</param>
    public TypeShape MatchingAnyOf(params Func<TypeShape, TypeShape>[] alternatives)
    {
        if (alternatives is null || alternatives.Length == 0)
        {
            throw new ArgumentException("At least one alternative is needed.", nameof(alternatives));
        }

        var filters = alternatives.Select(alternative =>
        {
            var rules = alternative(new TypeShape(_rules.FirstRuleId))._rules;
            if (!rules.Checks.IsEmpty)
            {
                throw new ArgumentException(
                    "An alternative can only have filters. To choose between rules, use Stencil.OneOf.",
                    nameof(alternatives));
            }

            var kinds = rules.Kinds;
            return kinds == TypeKinds.All
                ? rules.Filters
                : rules.Filters.Add(SymbolFilter.Where(type => (kinds & TypeKindFacts.KindOf((INamedTypeSymbol)type)) != 0));
        });
        return WithFilter(SymbolFilter.AnyOf(filters.ToImmutableArray()));
    }

    /// <summary>
    ///     Also look at types in referenced projects and packages. Only models from a generator include
    ///     them: a project reports its own mistakes, so an analyzer still checks this project alone.
    /// </summary>
    /// <remarks>
    ///     Needs an <c>Implementing</c>, <c>DerivedFrom</c> or <c>WithAttribute</c> filter. Without one,
    ///     every type of the framework would have to be read.
    /// </remarks>
    public TypeShape IncludingReferences() => new(_rules, includesReferences: true, Label);

    /// <summary>
    ///     Every type that this shape looks at, for an analyzer of your own. Only filters count. After
    ///     <see cref="IncludingReferences"/>, types from references are in the list too.
    /// </summary>
    /// <param name="compilation">The compilation to search. That happens once for each compilation.</param>
    /// <param name="cancellationToken">Cancels the search.</param>
    public IReadOnlyList<INamedTypeSymbol> FindIn(Compilation compilation, CancellationToken cancellationToken = default) =>
        RelationIndex.For(compilation ?? throw new ArgumentNullException(nameof(compilation)))
            .MatchesOf(Definition, cancellationToken)
            .Cast<INamedTypeSymbol>()
            .ToList();

    // ───────────────────────────────────────────────────────────────
    //  Model and output
    // ───────────────────────────────────────────────────────────────

    /// <summary>
    ///     Build a model from every matching type, for a generator. An analyzer doesn't need one.
    /// </summary>
    /// <example>
    ///     <code>
    ///         Shape&lt;WidgetModel&gt; widgets = Stencil.Types()
    ///             .Implementing("Shop.IWidget")
    ///             .Select(type =&gt; new WidgetModel(type.Name, type.Fqn));
    ///     </code>
    /// </example>
    /// <typeparam name="TModel">
    ///     Has to compare by value. Hold strings and <see cref="EquatableArray{T}"/>, never a symbol or a
    ///     syntax node.
    /// </typeparam>
    public Shape<TModel> Select<TModel>(ModelSelector<INamedTypeSymbol, TModel> selector)
        where TModel : IEquatable<TModel> =>
        Shape<TModel>.From(Definition, selector);

    // ───────────────────────────────────────────────────────────────
    //  Kind as a rule
    // ───────────────────────────────────────────────────────────────

    /// <summary>
    ///     Require one of several kinds, such as <c>TypeKinds.Class | TypeKinds.Record</c>. For the
    ///     common cases there are shorter rules, such as <c>MustBeRecord</c>, which accepts both
    ///     kinds of record.
    /// </summary>
    public TypeShape MustBeOfKind(TypeKinds kinds, DiagnosticSpec? spec = null)
    {
        var expected = TypeKindFacts.Describe(ValidKinds(kinds));
        return AddCheck(
            defaultId: "SCRIBE039",
            defaultTitle: "Type must be of an allowed kind",
            defaultMessage: "Type '{0}' must be a {1}",
            defaultSeverity: DiagnosticSeverity.Error,
            defaultSquiggle: SquiggleAt.TypeKeyword,
            defaultFix: FixKind.None,
            predicate: (type, _, _) => (kinds & TypeKindFacts.KindOf(type)) != 0,
            messageArgs: type => EquatableArray.Create(type.Name, expected),
            spec: spec);
    }

    /// <summary>Warning-level variant of <c>MustBeOfKind</c>.</summary>
    public TypeShape ShouldBeOfKind(TypeKinds kinds, DiagnosticSpec? spec = null) =>
        MustBeOfKind(kinds, SeverityVariants.WithSeverity(spec, DiagnosticSeverity.Warning));

    /// <summary>Info-level variant of <c>MustBeOfKind</c>.</summary>
    public TypeShape CouldBeOfKind(TypeKinds kinds, DiagnosticSpec? spec = null) =>
        MustBeOfKind(kinds, SeverityVariants.WithSeverity(spec, DiagnosticSeverity.Info));

    /// <summary>
    ///     Require the type to be nested directly inside a match of <paramref name="owner"/>. Only the
    ///     filters of <paramref name="owner"/> count.
    /// </summary>
    public TypeShape MustBeNestedIn(TypeShape owner, DiagnosticSpec? spec = null)
    {
        var filter = SymbolFilter.InsideOf(owner ?? throw new ArgumentNullException(nameof(owner)));
        return AddCheck(
            defaultId: "SCRIBE038",
            defaultTitle: "Type must be nested in the right place",
            defaultMessage: "Type '{0}' must be nested in {1}",
            defaultSeverity: DiagnosticSeverity.Error,
            defaultSquiggle: SquiggleAt.Identifier,
            defaultFix: FixKind.None,
            predicate: (type, compilation, _) => filter.Passes(type, compilation),
            messageArgs: type => EquatableArray.Create(type.Name, owner.Definition.DescribeOne()),
            spec: spec);
    }

    /// <summary>Warning-level variant of <c>MustBeNestedIn</c>.</summary>
    public TypeShape ShouldBeNestedIn(TypeShape owner, DiagnosticSpec? spec = null) =>
        MustBeNestedIn(owner, SeverityVariants.WithSeverity(spec, DiagnosticSeverity.Warning));

    /// <summary>Info-level variant of <c>MustBeNestedIn</c>.</summary>
    public TypeShape CouldBeNestedIn(TypeShape owner, DiagnosticSpec? spec = null) =>
        MustBeNestedIn(owner, SeverityVariants.WithSeverity(spec, DiagnosticSeverity.Info));

    private TypeShape WithFilter(SymbolFilter filter) =>
        With(_rules with { Filters = _rules.Filters.Add(filter) });

    private static TypeKinds ValidKinds(TypeKinds kinds) =>
        (kinds & TypeKinds.All) == TypeKinds.None
            ? throw new ArgumentException("At least one kind is needed.", nameof(kinds))
            : kinds;
}
