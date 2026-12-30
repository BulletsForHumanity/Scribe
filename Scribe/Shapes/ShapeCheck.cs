using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Threading;
using Microsoft.CodeAnalysis;

namespace Scribe;

/// <summary>
///     One rule of a shape. <see cref="Find"/> returns what is wrong with a symbol, and
///     nothing when the symbol satisfies the rule. The rest is what it takes to report a
///     finding and to fix it.
///     <see cref="RequiredType"/> is the metadata name of a type the check can't work
///     without; the analyzer warns when the compilation doesn't have it.
/// </summary>
internal sealed record ShapeCheck(
    string Id,
    string Title,
    string MessageFormat,
    DiagnosticSeverity Severity,
    SquiggleAt SquiggleAt,
    FixKind FixKind,
    Func<ISymbol, Compilation, CancellationToken, IEnumerable<CheckFinding>> Find,
    string? CustomFixTag = null,
    string? RequiredType = null)
{
    /// <summary>Types that the symbol names, for a code fix that creates missing ones.</summary>
    public ImmutableArray<ExpectedType> Expects { get; init; } = ImmutableArray<ExpectedType>.Empty;

    /// <summary>
    ///     What the code of a type must not use, or <see langword="null"/> when the check doesn't read code. A check
    ///     that does also finds the code of nested types.
    /// </summary>
    public ShapeDefinition? Forbidden { get; init; }

    /// <summary>
    ///     When the rule holds, or <see langword="null"/> for always. <see cref="Find"/> looks at it by itself. It is
    ///     here for <see cref="CodeRules"/>, which doesn't use <see cref="Find"/>.
    /// </summary>
    public Func<ISymbol, Compilation, bool>? Condition { get; init; }

    /// <summary>The check before <see cref="CalledA"/>, by which two shapes can tell that they have the same rule.</summary>
    public ShapeCheck Unnamed => _unnamed ?? this;

    private ShapeCheck? _unnamed;

    /// <summary>The same check, whose message calls a match <paramref name="name"/> instead of a type or member.</summary>
    public ShapeCheck CalledA(string name)
    {
        foreach (var word in s_words)
        {
            if (Unnamed.MessageFormat.StartsWith(word, StringComparison.Ordinal))
            {
                // Not a copy, because that would have the old descriptor.
                return new ShapeCheck(
                    Id, Title, char.ToUpperInvariant(name[0]) + name.Substring(1) + Unnamed.MessageFormat.Substring(word.Length - Quoted.Length),
                    Severity, SquiggleAt, FixKind, Find, CustomFixTag, RequiredType)
                {
                    Expects = Expects,
                    Forbidden = Forbidden,
                    Condition = Condition,
                    _unnamed = Unnamed,
                };
            }
        }

        return this;
    }

    private const string Quoted = " '{0}'";

    private static readonly string[] s_words = ["Type" + Quoted, "Member" + Quoted];

    /// <summary>Descriptor this reports through.</summary>
    public DiagnosticDescriptor Descriptor { get; } =
        ShapeDescriptors.Create(Id, Title, MessageFormat, Severity);
}
