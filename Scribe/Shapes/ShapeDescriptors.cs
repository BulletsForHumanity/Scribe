using Microsoft.CodeAnalysis;

namespace Scribe.Shapes;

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
    public static DiagnosticDescriptor KindMismatch(string? prefix) => Create(
        RulePrefix.Apply(prefix, "SCRIBE101"),
        "OneOf branch kind mismatch",
        "Branch expected type-kind filter '{0}', which the symbol does not match",
        DiagnosticSeverity.Info);

    /// <summary>A required interface or base class doesn't exist in the compilation.</summary>
    public static DiagnosticDescriptor UnresolvedType(string? prefix) => new(
        id: RulePrefix.Apply(prefix, "SCRIBE036"),
        title: "Type required by a check can't be found",
        messageFormat: "Check {0} needs the type '{1}', but no type with that metadata name exists in this compilation, so the check is skipped",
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
