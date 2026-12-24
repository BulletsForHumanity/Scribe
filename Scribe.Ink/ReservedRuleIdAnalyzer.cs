using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Scribe.Ink;

/// <summary>
///     SCRIBE906 — flags a <c>ScribeRuleIds</c> or a rule ID that would fail only in the projects that use
///     the rules.
///     SCRIBE905 — flags an ID that an author gives a rule, when it is in the range that Scribe reserves for
///     built-in rules, whether or not a rule uses it yet.
///     Two rules with one ID can't be configured apart.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ReservedRuleIdAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "SCRIBE905";
    public const string InvalidId = "SCRIBE906";

    private const int Reserved = 1000;

    private static readonly Regex s_id = new("^([A-Za-z][A-Za-z0-9_]*?)([0-9]{3,8})$", RegexOptions.CultureInvariant);

    private static readonly DiagnosticDescriptor Descriptor = new(
        id: DiagnosticId,
        title: "Rule ID is reserved for built-in rules",
        messageFormat: "'{0}' is in the range that is reserved for built-in rules, {1} to {2}. Use another ID, or give the built-in rules another range with ScribeRuleIds.",
        category: "Scribe.Shape",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor Invalid = new(
        id: InvalidId,
        title: "Rule ID isn't valid",
        messageFormat: "'{0}' {1}. The rules would fail to load in every project that uses them.",
        category: "Scribe.Shape",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        customTags: WellKnownDiagnosticTags.CompilationEnd);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; }
        = ImmutableArray.Create(Descriptor, Invalid);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(static start =>
        {
            if (start.Compilation.GetTypeByMetadataName("Scribe.Shapes.DiagnosticSpec") is not { } spec)
            {
                return;
            }

            var attribute = start.Compilation.GetTypeByMetadataName("Scribe.RuleIdsAttribute");
            var setting = start.Compilation.Assembly.GetAttributes()
                .Where(data => SymbolEqualityComparer.Default.Equals(data.AttributeClass, attribute))
                .Select(static data => data.ConstructorArguments.FirstOrDefault().Value as string)
                .FirstOrDefault() ?? "SCRIBE000";
            var first = s_id.Match(setting);
            if (!first.Success || NumberOf(first) % Reserved != 0)
            {
                // The project setting ends up in a generated file, so there is no place to point at.
                start.RegisterCompilationEndAction(end => end.ReportDiagnostic(Diagnostic.Create(
                    Invalid, Location.None, setting, "can't be used as ScribeRuleIds. It has to be a name and a number that ends in 000, such as SHOP9000 or SHOP000")));
            }

            start.RegisterOperationAction(ctx => Analyze(ctx, spec, first), OperationKind.Argument);
        });
    }

    private static void Analyze(OperationAnalysisContext context, INamedTypeSymbol spec, Match first)
    {
        var argument = (IArgumentOperation)context.Operation;
        if (argument.Parameter is not { } parameter
            || !SymbolEqualityComparer.Default.Equals(parameter.ContainingNamespace, spec.ContainingNamespace))
        {
            return;
        }

        var value = argument.Value;
        var isSpec = false;
        while (value is IConversionOperation conversion)
        {
            isSpec |= SymbolEqualityComparer.Default.Equals(conversion.OperatorMethod?.ContainingType, spec);
            value = conversion.Operand;
        }

        if ((isSpec || string.Equals(parameter.Name, "id", System.StringComparison.OrdinalIgnoreCase))
            && value.ConstantValue is { HasValue: true, Value: string id })
        {
            if (!SyntaxFacts.IsValidIdentifier(id))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    Invalid, value.Syntax.GetLocation(), id, "can't be used as a rule ID. Use letters and digits, such as SHOP100"));
            }
            else if (first.Success
                && s_id.Match(id) is { Success: true } match
                && id.Length == first.Length
                && match.Groups[1].Value == first.Groups[1].Value
                && NumberOf(match) - NumberOf(first) is >= 0 and < Reserved)
            {
                var last = (NumberOf(first) + Reserved - 1).ToString("D" + first.Groups[2].Length, CultureInfo.InvariantCulture);
                context.ReportDiagnostic(Diagnostic.Create(
                    Descriptor, value.Syntax.GetLocation(), id, first.Value, first.Groups[1].Value + last));
            }
        }
    }

    private static int NumberOf(Match id) => int.Parse(id.Groups[2].Value, CultureInfo.InvariantCulture);
}
