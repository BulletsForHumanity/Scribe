using System;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;

namespace Scribe;

/// <summary>Finds and applies the <see cref="RuleIdsAttribute"/> of the assembly that starts a shape.</summary>
internal static class RuleIds
{
    private const string Default = "SCRIBE";

    // Scribe owns the 1000 IDs that start here, so built-in rules always have three digits.
    private static readonly Regex s_pattern = new("^([A-Za-z][A-Za-z0-9_]*?)([0-9]{0,5}000)$", RegexOptions.CultureInvariant);

    /// <summary>The first ID that <paramref name="author"/> gives to the built-in rules, or <see langword="null"/>.</summary>
    public static string? Of(Assembly author)
    {
        if (author.GetCustomAttribute<RuleIdsAttribute>()?.First is not { } first)
        {
            return null;
        }

        return s_pattern.IsMatch(first)
            ? first
            : throw new InvalidOperationException(
                $"The first rule ID '{first}' of {author.GetName().Name} must be a name and a number that ends in 000, such as SHOP9000 or SHOP000.");
    }

    /// <summary>Like <see cref="Of"/>, for a message about a mistake, which may be the setting itself.</summary>
    public static string? OfOrDefault(Assembly author) =>
        author.GetCustomAttribute<RuleIdsAttribute>()?.First is { } first && s_pattern.IsMatch(first) ? first : null;

    public static string Apply(string? first, string id) =>
        first is not null && IsDefault(id)
            ? InternPool.Intern(Format(s_pattern.Match(first), int.Parse(id.Substring(Default.Length), CultureInfo.InvariantCulture)))
            : id;

    public static ShapeCheck Apply(string? first, ShapeCheck check) =>
        first is null || !IsDefault(check.Id)
            ? check
            : new ShapeCheck(
                Apply(first, check.Id), check.Title, check.MessageFormat, check.Severity, check.SquiggleAt,
                check.FixKind, check.Find, check.CustomFixTag, check.RequiredType)
                {
                    Expects = check.Expects,
                    Forbidden = check.Forbidden,
                    Condition = check.Condition,
                };

    // The lazy first group leaves all trailing digits to the number, so its length is the width.
    private static string Format(Match first, int number)
    {
        var digits = first.Groups[2].Value;
        return first.Groups[1].Value
            + (int.Parse(digits, CultureInfo.InvariantCulture) + number).ToString("D" + digits.Length, CultureInfo.InvariantCulture);
    }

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

    private static bool IsDefault(string id) => id.Length == Default.Length + 3
        && id.StartsWith(Default, StringComparison.Ordinal)
        && id.Skip(Default.Length).All(static c => c is >= '0' and <= '9');
}
