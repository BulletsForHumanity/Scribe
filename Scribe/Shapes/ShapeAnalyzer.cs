using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Scribe;

/// <summary>
///     Reports what is wrong with every match of the rules it is given. Derive from it to ship an analyzer.
/// </summary>
/// <example>
///     <code>
///         [DiagnosticAnalyzer(LanguageNames.CSharp)]
///         public sealed class WidgetAnalyzer() : ShapeAnalyzer(WidgetRules.All);
///     </code>
/// </example>
#pragma warning disable RS1001 // The derived class has the attribute. Roslyn can't create this one, for lack of rules.
public class ShapeAnalyzer : DiagnosticAnalyzer
#pragma warning restore RS1001
{
    private readonly ShapeDefinition[] _shapes;

    private readonly UsageRules[] _usages;

    // What went wrong when the rules were created, if anything.
    private readonly Diagnostic? _failure;

    /// <summary>Create an analyzer.</summary>
    /// <param name="rules">Shapes, relations, rules about calls, or sets of them.</param>
    public ShapeAnalyzer(params RuleSource[] rules)
    {
        if (rules is null || rules.Length == 0 || rules.Contains(null!))
        {
            throw new ArgumentException("At least one rule source is needed, and none may be null.", nameof(rules));
        }

        (_shapes, _usages) = Read(rules);
        SupportedDiagnostics = DescriptorsOf(_shapes, _usages);
    }

    /// <summary>
    ///     Create an analyzer that says so when its rules can't be created. The other constructor gets them too
    ///     late for that: the compiler would leave out the whole analyzer with a warning that doesn't say why.
    /// </summary>
    /// <param name="rules">Returns the rules. Generated analyzers for <c>[ScribeRules]</c> use this.</param>
    public ShapeAnalyzer(Func<RuleSource> rules)
    {
        if (rules is null)
        {
            throw new ArgumentNullException(nameof(rules));
        }

        try
        {
            (_shapes, _usages) = Read([rules()]);
            SupportedDiagnostics = DescriptorsOf(_shapes, _usages);
        }
#pragma warning disable CA1031 // Any mistake in the author's rules can end up here.
        catch (Exception e)
#pragma warning restore CA1031
        {
            (_shapes, _usages) = ([], []);
            var descriptor = ShapeDescriptors.RulesNotCreated(GetType().Assembly);
            _failure = Diagnostic.Create(descriptor, Location.None, GetType().FullName, ReasonOf(e));
            SupportedDiagnostics = ImmutableArray.Create(descriptor);
        }
    }

    private static (ShapeDefinition[] Shapes, UsageRules[] Usages) Read(RuleSource[] rules) =>
        (ShapeDefinition.WithoutRepeatedChecks(rules.SelectMany(static source => source.Definitions)),
            rules.SelectMany(static source => source.Usages).ToArray());

    private static ImmutableArray<DiagnosticDescriptor> DescriptorsOf(ShapeDefinition[] shapes, UsageRules[] usages) =>
        shapes.SelectMany(static shape => shape.Descriptors)
            .Concat(usages.SelectMany(static usage => usage.Checks).Select(static check => check.Descriptor))
            .Distinct()
            .ToImmutableArray();

    private static string ReasonOf(Exception e)
    {
        var isField = false;
        while (e is TypeInitializationException { InnerException: { } inner })
        {
            (e, isField) = (inner, true);
        }

        // Static fields are set from top to bottom.
        var hint = isField && (e is NullReferenceException || (e is ArgumentException && e.Message.Contains("null")))
            ? " Does a rule use a field that is declared further down?"
            : "";
        return e.Message.Replace("\r", "").Replace('\n', ' ') + hint;
    }

    /// <inheritdoc/>
    public sealed override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; }

    /// <summary>
    ///     Metadata names of the types that the filters look for. A filter with a type that doesn't exist
    ///     matches nothing and reports nothing. The test kit reads this to say so when a diagnostic is missing.
    /// </summary>
    public ImmutableArray<string> FilterTypes =>
        _shapes.SelectMany(static shape => shape.NamedTypes)
            .Concat(_shapes.SelectMany(static shape => shape.Checks).SelectMany(static check => check.Forbidden?.NamedTypes ?? []))
            .Concat(_usages.SelectMany(static usage => usage.NamedTypes))
            .Distinct()
            .ToImmutableArray();

    /// <inheritdoc/>
    public sealed override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        if (_failure is { } failure)
        {
            context.RegisterCompilationAction(ctx => ctx.ReportDiagnostic(failure));
        }

        UsageRules.Register(_usages, context);
        CodeRules.Register(_shapes, context);
        foreach (var shape in _shapes)
        {
            if (shape is AssemblyDefinition)
            {
                RegisterForAssembly(shape, context);
                continue;
            }

            var declared = shape.WithoutCodeChecks();
            if (declared == shape || declared.Checks.Any())
            {
                context.RegisterSymbolAction(ctx => Analyze(declared, ctx), shape.RegisteredKinds);
            }

            if (shape.RequiredTypes().Any())
            {
                context.RegisterCompilationStartAction(ctx => ReportUnresolvedTypes(shape, ctx));
            }
        }
    }

    // The compiler has no action for the assembly. What is wrong in a file with assembly attributes is reported with
    // that file, so that an editor shows it while the user types. The rest has to wait for the whole project.
    private static void RegisterForAssembly(ShapeDefinition shape, AnalysisContext context) =>
        context.RegisterCompilationStartAction(start =>
        {
            // The files share one search, or a project with many assembly attributes would read all of them for each.
            var gate = new object();
            ILookup<SyntaxTree?, Diagnostic>? found = null;

            start.RegisterSemanticModelAction(ctx =>
            {
                if (HasAssemblyAttributes(ctx.SemanticModel.SyntaxTree, ctx.CancellationToken))
                {
                    foreach (var diagnostic in Find(ctx.CancellationToken)[ctx.SemanticModel.SyntaxTree])
                    {
                        ctx.ReportDiagnostic(diagnostic);
                    }
                }
            });
            start.RegisterCompilationEndAction(ctx =>
            {
                foreach (var diagnostic in Find(ctx.CancellationToken)
                    .Where(file => file.Key is null || !HasAssemblyAttributes(file.Key, ctx.CancellationToken))
                    .SelectMany(static file => file))
                {
                    ctx.ReportDiagnostic(diagnostic);
                }
            });

            // Not a Lazy, which would keep the exception of a cancelled search.
            ILookup<SyntaxTree?, Diagnostic> Find(CancellationToken ct)
            {
                lock (gate)
                {
                    var assembly = start.Compilation.Assembly;
                    return found ??= (shape.AppliesTo(assembly, start.Compilation)
                            ? shape.Evaluate(assembly, start.Compilation, ct)
                            : [])
                        .Select(violation => ToDiagnostic(violation, assembly, ct))
                        .ToLookup(static diagnostic => diagnostic.Location.SourceTree);
                }
            }

            static bool HasAssemblyAttributes(SyntaxTree tree, CancellationToken ct) =>
                tree.GetRoot(ct) is CompilationUnitSyntax { AttributeLists.Count: > 0 };
        });

    private static void ReportUnresolvedTypes(ShapeDefinition shape, CompilationStartAnalysisContext context)
    {
        var unresolved = shape.RequiredTypes()
            .Where(required => MetadataName.Resolve(context.Compilation, required.TypeName).IsEmpty)
            .ToList();
        if (unresolved.Count == 0)
        {
            return;
        }

        var matched = 0;
        context.RegisterSymbolAction(
            ctx =>
            {
                if (Volatile.Read(ref matched) == 0
                    && shape.SymbolsIn(ctx.Symbol).Any(symbol => shape.AppliesTo(symbol, ctx.Compilation)))
                {
                    Volatile.Write(ref matched, 1);
                }
            },
            shape.RegisteredKinds);
        context.RegisterCompilationEndAction(ctx =>
        {
            if (Volatile.Read(ref matched) == 0)
            {
                return;
            }

            foreach (var (checkId, typeName) in unresolved)
            {
                ctx.ReportDiagnostic(Diagnostic.Create(
                    ShapeDescriptors.UnresolvedType(shape.FirstRuleId), Location.None, checkId, typeName));
            }
        });
    }

    private static void Analyze(ShapeDefinition shape, SymbolAnalysisContext ctx)
    {
        foreach (var symbol in shape.SymbolsIn(ctx.Symbol))
        {
            if (!shape.AppliesTo(symbol, ctx.Compilation))
            {
                continue;
            }

            foreach (var violation in shape.Evaluate(symbol, ctx.Compilation, ctx.CancellationToken))
            {
                ctx.ReportDiagnostic(ToDiagnostic(violation, symbol, ctx.CancellationToken));
            }
        }
    }

    /// <summary>A violation with everything that places and fixes it.</summary>
    internal static Diagnostic ToDiagnostic(
        ShapeViolation violation, ISymbol symbol, CancellationToken ct)
    {
        var location = violation.Finding.Location ?? DeterministicLocations.PrimaryLocation(symbol);
        var properties = ImmutableDictionary<string, string?>.Empty;
        if (violation is { Check: { } check, Offender: { } offender })
        {
            location = violation.Finding.Location ?? SquiggleLocator.Resolve(offender, check.SquiggleAt, ct);
            properties = FixProperties(violation.Finding.Properties, check.FixKind, check.CustomFixTag)
                .SetItem("squiggleAt", check.SquiggleAt.ToString());
            if (offender is not INamedTypeSymbol)
            {
                properties = properties.SetItem("memberName", offender.Name);
            }
        }

        return Diagnostic.Create(
            violation.Descriptor,
            location,
            properties,
            violation.MessageArgs.Cast<object?>().ToArray());
    }

    private static ImmutableDictionary<string, string?> FixProperties(
        ImmutableDictionary<string, string?>? properties, FixKind fix, string? customFixTag)
    {
        // A finding knows its own fix, unless the rule asked for another one.
        var result = properties ?? ImmutableDictionary<string, string?>.Empty;
        if (fix != FixKind.None || !result.ContainsKey("fixKind"))
        {
            result = result.SetItem("fixKind", fix.ToString());
        }

        return fix == FixKind.Custom && !string.IsNullOrEmpty(customFixTag)
            ? result.SetItem("customFixTag", customFixTag)
            : result;
    }
}
