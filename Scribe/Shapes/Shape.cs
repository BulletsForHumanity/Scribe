using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;

namespace Scribe;

/// <summary>
///     Describes symbols of one kind, such as types or methods: markers say which ones the shape looks
///     at, and rules say what must be true of them. <see cref="Stencil"/> starts one.
/// </summary>
/// <remarks>
///     A shape is immutable. Every call returns a new one, and a call whose result is dropped has
///     no effect.
/// </remarks>
public abstract class Shape : RuleSource
{
    private ShapeDefinition? _definition;

    private protected Shape(ShapeLabel label) => Label = label;

    internal ShapeDefinition Definition => _definition ??= CreateDefinition();

    internal ShapeLabel Label { get; }

    private protected abstract ShapeDefinition CreateDefinition();

    /// <summary>
    ///     Whether this shape looks at <paramref name="symbol"/>, for an analyzer of your own. Only markers
    ///     count: a symbol that breaks a rule still matches.
    /// </summary>
    /// <param name="symbol">Any symbol. One of another kind doesn't match.</param>
    /// <param name="compilation">The compilation that <paramref name="symbol"/> is from.</param>
    public bool IsMatch(ISymbol symbol, Compilation compilation) =>
        Definition.AppliesTo(
            symbol ?? throw new ArgumentNullException(nameof(symbol)),
            compilation ?? throw new ArgumentNullException(nameof(compilation)));

    /// <summary>Whether a match of this shape can declare a match of <paramref name="part"/>.</summary>
    internal bool CanContain(Shape part) =>
        this is TypeShape
        || (this is MethodShape && part is ParameterShape or TypeParameterShape)
        || (this is PropertyShape && part is ParameterShape);

    internal abstract Shape WithRule(ShapeCheck check);

    internal abstract Shape WithLabel(ShapeLabel label);

    /// <summary>The same markers and name, without rules.</summary>
    internal abstract Shape WithoutRules();

    internal abstract Shape WithMarker(SymbolFilter marker);

    /// <summary>
    ///     Whether this and <paramref name="other"/> were built from the same markers. Adding a rule or a
    ///     name keeps them the same.
    /// </summary>
    internal abstract bool HasMarkersOf(Shape other);

    internal sealed override IEnumerable<ShapeDefinition> Definitions => [Definition];

    internal static string ValidName(string metadataName) =>
        string.IsNullOrEmpty(metadataName)
            ? throw new ArgumentException("Metadata name must not be empty.", nameof(metadataName))
            : InternPool.Intern(metadataName);

    internal static Regex ValidPattern(string pattern) =>
        string.IsNullOrEmpty(pattern)
            ? throw new ArgumentException("Pattern must not be empty.", nameof(pattern))
            : new Regex(pattern, RegexOptions.CultureInvariant);
}
