using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Scribe.Cache;

namespace Scribe.Shapes;

/// <summary>One thing a check found wrong. A check can report several for the same type or member.</summary>
/// <param name="MessageArgs">Arguments for the check's message.</param>
/// <param name="Properties">Data for the code fix, or <see langword="null"/> for none.</param>
/// <param name="Location">Where to report it, or <see langword="null"/> for the check's usual anchor.</param>
internal readonly record struct CheckFinding(
    EquatableArray<string> MessageArgs,
    ImmutableDictionary<string, string?>? Properties = null,
    Location? Location = null)
{
    /// <summary>Adapt a search for <typeparamref name="TFinding"/> to the form checks store.</summary>
    public static IEnumerable<CheckFinding> From<TFinding>(
        IEnumerable<TFinding> findings,
        Func<TFinding, EquatableArray<string>> messageArgs,
        Func<TFinding, ImmutableDictionary<string, string?>>? properties,
        Func<TFinding, Location?>? location) =>
        findings.Select(finding => new CheckFinding(
            messageArgs(finding), properties?.Invoke(finding), location?.Invoke(finding)));
}
