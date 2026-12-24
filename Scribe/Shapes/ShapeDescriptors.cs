using System.Reflection;
using Microsoft.CodeAnalysis;

namespace Scribe;

/// <summary>Builds the descriptors that shapes report through.</summary>
/// <remarks>
///     Each check owns its descriptor. Two checks may share an ID, for example two
///     <c>MustImplement</c> calls, and still keep their own message and severity.
/// </remarks>
internal static class ShapeDescriptors
{
    private const string Category = "Scribe.Shape";

    // RS2008 asks for release-tracking files. Consumers ship these rules in their own
    // analyzers, so the tracking belongs there.
#pragma warning disable RS2008
    /// <summary>Names a <c>OneOf</c> alternative whose kind filter didn't match.</summary>
    public static DiagnosticDescriptor KindMismatch(string? firstId) => Create(
        RuleIds.Apply(firstId, "SCRIBE492"),
        "OneOf branch kind mismatch",
        "Branch expected type-kind filter '{0}', which the symbol does not match",
        DiagnosticSeverity.Info);

    /// <summary>A required interface or base class doesn't exist in the compilation.</summary>
    public static DiagnosticDescriptor UnresolvedType(string? firstId) => new(
        id: RuleIds.Apply(firstId, "SCRIBE493"),
        title: "Type required by a check can't be found",
        messageFormat: "Check {0} needs the type '{1}', but no type with that metadata name exists in this compilation, so the check is skipped",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        customTags: WellKnownDiagnosticTags.CompilationEnd);

    /// <summary>A type needs <c>partial</c> only because of a type inside it, which the rule's own message doesn't say.</summary>
    public static DiagnosticDescriptor AroundPartial(DiagnosticDescriptor rule) => new(
        id: rule.Id,
        title: rule.Title,
        messageFormat: "Type '{0}' must be declared 'partial' as well, because code is generated for a type inside it",
        category: rule.Category,
        defaultSeverity: rule.DefaultSeverity,
        isEnabledByDefault: true,
        helpLinkUri: rule.HelpLinkUri);

    /// <summary>The author's rules threw while they were created. Scribe.Settings.targets looks for the message.</summary>
    public static DiagnosticDescriptor RulesNotCreated(Assembly author) => new(
        id: RuleIds.Apply(RuleIds.OfOrDefault(author), "SCRIBE908"),
        title: "Rules can't be created",
        messageFormat: "None of the rules in '{0}' are checked, because they can't be created: {1}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        customTags: WellKnownDiagnosticTags.CompilationEnd);
#pragma warning restore RS2008

    public static DiagnosticDescriptor Create(
        string id, string title, string messageFormat, DiagnosticSeverity severity) =>
        new(
            id: id,
            title: title,
            messageFormat: messageFormat,
            category: Category,
            defaultSeverity: severity,
            isEnabledByDefault: true);
}
