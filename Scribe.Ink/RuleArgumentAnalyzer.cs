using System;
using System.Collections.Immutable;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Scribe.Ink;

/// <summary>
///     SCRIBE907 — flags a constant that a rule throws on: a pattern that isn't a regular expression, an empty
///     name, or an impossible count. The class with the rules would fail to load in the projects that use it,
///     and take its other rules along.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class RuleArgumentAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "SCRIBE907";

    private static readonly DiagnosticDescriptor Descriptor = new(
        id: DiagnosticId,
        title: "Rule can't be created",
        messageFormat: "{0}. The rules would fail to load in every project that uses them.",
        category: "Scribe.Shape",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(Descriptor);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(static start =>
        {
            if (start.Compilation.GetTypeByMetadataName("Scribe.DiagnosticSpec") is { ContainingNamespace: var scribe })
            {
                start.RegisterOperationAction(ctx => Analyze(ctx, scribe), OperationKind.Invocation);
            }
        });
    }

    private static void Analyze(OperationAnalysisContext context, INamespaceSymbol scribe)
    {
        var call = (IInvocationOperation)context.Operation;
        if (!SymbolEqualityComparer.Default.Equals(call.TargetMethod.ContainingNamespace, scribe))
        {
            return;
        }

        int? minimum = null;
        foreach (var argument in call.Arguments.OrderBy(static argument => argument.Parameter?.Ordinal))
        {
            var value = argument.Value;
            if (value.ConstantValue is not { HasValue: true, Value: { } constant } || argument.Parameter is not { } parameter)
            {
                continue;
            }

            var problem = (parameter.Name, constant) switch
            {
                ("pattern", string pattern) => ProblemWith(pattern),
                ("typeName" or "metadataName" or "typeFqn", "") => "A name must not be empty",
                ("count" or "min" or "max" or "index", int number and < 0) => $"{number} must not be negative",
                ("max", int maximum) when maximum < minimum => $"The maximum of {maximum} is below the minimum of {minimum}",
                _ => null,
            };
            if (parameter.Name == "min" && constant is int found)
            {
                minimum = found;
            }

            if (problem is not null)
            {
                context.ReportDiagnostic(Diagnostic.Create(Descriptor, value.Syntax.GetLocation(), problem));
            }
        }
    }

    private static string? ProblemWith(string pattern)
    {
        if (pattern.Length == 0)
        {
            return "A pattern must not be empty";
        }

        try
        {
            _ = new Regex(pattern, RegexOptions.CultureInvariant);
            return null;
        }
        catch (ArgumentException e)
        {
            return $"'{pattern}' isn't a regular expression: {e.Message.TrimEnd('.')}";
        }
    }
}
