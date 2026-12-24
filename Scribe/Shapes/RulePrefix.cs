using System;
using System.Linq;
using System.Reflection;
using Scribe.Cache;
using Microsoft.CodeAnalysis;

namespace Scribe.Shapes;

/// <summary>Finds and applies the <see cref="RulePrefixAttribute"/> of the assembly that starts a shape.</summary>
internal static class RulePrefix
{
    private const string Default = "SCRIBE";

    /// <summary>The prefix that <paramref name="author"/> asks for, or <see langword="null"/>.</summary>
    public static string? Of(Assembly author)
    {
        if (author.GetCustomAttribute<RulePrefixAttribute>()?.Prefix is not { } prefix)
        {
            return null;
        }

        // Roslyn throws for an ID that isn't an identifier, but only once a rule reports something.
        return prefix.Length > 0 && char.IsLetter(prefix[0]) && prefix.All(static c => char.IsLetterOrDigit(c) || c == '_')
            ? prefix
            : throw new InvalidOperationException(
                $"The rule prefix '{prefix}' of {author.GetName().Name} must start with a letter and contain only letters, digits and underscores.");
    }

    public static string Apply(string? prefix, string id) =>
        prefix is not null && IsDefault(id) ? InternPool.Intern(prefix + id.Substring(Default.Length)) : id;

    public static ShapeCheck Apply(string? prefix, ShapeCheck check) =>
        prefix is null || !IsDefault(check.Id)
            ? check
            : new ShapeCheck(
                Apply(prefix, check.Id), check.Title, check.MessageFormat, check.Severity, check.SquiggleAt,
                check.FixKind, check.Find, check.CustomFixTag, check.RequiredType) { Expects = check.Expects };

    /// <summary>
    ///     A rule's own diagnostic with the author's changes. The default text says "must", so it follows the
    ///     severity: "should" for a warning, "could" for a suggestion.
    /// </summary>
    public static DiagnosticSpec Resolve(DiagnosticSpec? spec, DiagnosticSpec defaults, DiagnosticSeverity severity)
    {
        severity = spec?.Severity ?? severity;
        var isOurs = IsDefault(defaults.Id!);
        return new DiagnosticSpec(
            InternPool.Intern(Shape.ValidName(spec?.Id ?? defaults.Id!)),
            spec?.Title ?? (isOurs ? Say(defaults.Title!, severity) : defaults.Title),
            spec?.Message ?? (isOurs ? Say(defaults.Message!, severity) : defaults.Message),
            severity,
            spec?.Target ?? defaults.Target,
            spec?.Fix);
    }

    private static string Say(string text, DiagnosticSeverity severity)
    {
        const string must = "must ";
        var at = text.IndexOf(must, StringComparison.OrdinalIgnoreCase);
        if (at < 0 || severity == DiagnosticSeverity.Error)
        {
            return text;
        }

        // "Could not" would mean something else.
        var isNegative = string.CompareOrdinal(text, at + must.Length, "not ", 0, 4) == 0;
        var word = severity == DiagnosticSeverity.Warning || isNegative ? "should " : "could ";
        return text.Substring(0, at)
            + (text[at] == 'M' ? char.ToUpperInvariant(word[0]) + word.Substring(1) : word)
            + text.Substring(at + must.Length);
    }

    private static bool IsDefault(string id) => id.StartsWith(Default, StringComparison.Ordinal);
}
