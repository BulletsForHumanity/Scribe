using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Scribe.Shapes;

/// <summary>
///     Triple-lowering: project the same declarative shape into a
///     <see cref="DiagnosticAnalyzer"/>. Each registered check becomes a
///     <see cref="DiagnosticDescriptor"/>; on each <see cref="SymbolKind.NamedType"/>
///     the analyser runs the same evaluation the generator pipeline runs and emits
///     <see cref="Diagnostic"/>s at each check's <see cref="SquiggleAt"/>.
/// </summary>
public sealed partial class Shape<TModel>
{
    private DiagnosticAnalyzer? _cachedAnalyzer;
    private ImmutableArray<DiagnosticDescriptor> _cachedDescriptors;

    /// <summary>
    ///     Return a <see cref="DiagnosticAnalyzer"/> that reports this shape's checks
    ///     against every matching type in a compilation. Package the returned instance
    ///     inside a concrete <c>[DiagnosticAnalyzer]</c>-attributed wrapper class for
    ///     deployment as an analyzer.
    /// </summary>
    /// <remarks>
    ///     A <c>MustImplement</c> or <c>MustExtend</c> check whose type doesn't exist in the
    ///     compilation can't run. The analyzer reports that once, as <c>SCRIBE036</c>, if the
    ///     shape matched any type.
    /// </remarks>
    public DiagnosticAnalyzer ToAnalyzer() =>
        _cachedAnalyzer ??= new ShapeDiagnosticAnalyzer(this);

    internal ImmutableArray<DiagnosticDescriptor> SupportedDescriptors
    {
        get
        {
            if (_cachedDescriptors.IsDefault)
            {
                _cachedDescriptors = CollectDescriptors().Distinct().ToImmutableArray();
            }

            return _cachedDescriptors;
        }
    }

    /// <summary>IDs of the checks that can carry fix data.</summary>
    internal IEnumerable<string> CheckIds =>
        _fusionSpec is not null
            ? []
            : _alternatives[0].Checks.Select(static c => c.Id)
                .Concat(_alternatives[0].MemberChecks.Select(static c => c.Id));

    private IEnumerable<DiagnosticDescriptor> CollectDescriptors()
    {
        if (_fusionSpec is not null)
        {
            // Only the fused diagnostic is reported. The alternatives' own descriptors are
            // listed too, so rulesets and suppressions can name their IDs.
            yield return _fusionSpec.Descriptor;
            yield return ShapeDescriptors.KindMismatch;
        }

        foreach (var descriptor in _alternatives.SelectMany(static rules => rules.CollectDescriptors()))
        {
            yield return descriptor;
        }

        if (RequiredTypes().Any())
        {
            yield return ShapeDescriptors.UnresolvedType;
        }
    }

    private IEnumerable<(string CheckId, string TypeName)> RequiredTypes() =>
        _alternatives
            .SelectMany(static rules => rules.Checks)
            .Where(static check => check.RequiredType is not null)
            .Select(static check => (check.Id, check.RequiredType!))
            .Distinct();

    // RS1001 flags DiagnosticAnalyzer subclasses missing [DiagnosticAnalyzer]. This nested
    // class is intentionally unattributed: as a nested type of an open generic it would
    // throw CS8032 at consumer analyzer load if Roslyn tried to Activator.CreateInstance
    // it. Consumers are expected to wrap the ToAnalyzer() instance in their own concrete,
    // attributed subclass (see class-level XML doc).
#pragma warning disable RS1001
    private sealed class ShapeDiagnosticAnalyzer : DiagnosticAnalyzer
#pragma warning restore RS1001
    {
        private readonly Shape<TModel> _shape;

        public ShapeDiagnosticAnalyzer(Shape<TModel> shape) => _shape = shape;

        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics
            => _shape.SupportedDescriptors;

        public override void Initialize(AnalysisContext context)
        {
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.EnableConcurrentExecution();
            context.RegisterSymbolAction(Analyze, SymbolKind.NamedType);

            if (_shape.RequiredTypes().Any())
            {
                context.RegisterCompilationStartAction(ReportUnresolvedTypes);
            }
        }

        private void ReportUnresolvedTypes(CompilationStartAnalysisContext context)
        {
            var unresolved = _shape.RequiredTypes()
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
                        && _shape.AppliesTo((INamedTypeSymbol)ctx.Symbol, ctx.Compilation))
                    {
                        Volatile.Write(ref matched, 1);
                    }
                },
                SymbolKind.NamedType);
            context.RegisterCompilationEndAction(ctx =>
            {
                if (Volatile.Read(ref matched) == 0)
                {
                    return;
                }

                foreach (var (checkId, typeName) in unresolved)
                {
                    ctx.ReportDiagnostic(Diagnostic.Create(
                        ShapeDescriptors.UnresolvedType, Location.None, checkId, typeName));
                }
            });
        }

        private void Analyze(SymbolAnalysisContext ctx)
        {
            var type = (INamedTypeSymbol)ctx.Symbol;
            if (!_shape.AppliesTo(type, ctx.Compilation))
            {
                return;
            }

            var focus = FocusOn(type);
            foreach (var violation in _shape.Evaluate(focus, ctx.Compilation, ctx.CancellationToken))
            {
                ctx.ReportDiagnostic(ToDiagnostic(violation, focus, ctx.Compilation, ctx.CancellationToken));
            }
        }

        private static Diagnostic ToDiagnostic(
            ShapeViolation violation, TypeFocus type, Compilation compilation, CancellationToken ct)
        {
            Location? location;
            ImmutableDictionary<string, string?> properties;
            if (violation.Check is { } check)
            {
                location = violation.Finding.Location
                    ?? SquiggleLocator.Resolve(type.Symbol, check.SquiggleAt, ct);
                properties = FixProperties(
                        violation.Finding.Properties, check.FixKind, check.CustomFixTag)
                    .SetItem("squiggleAt", check.SquiggleAt.ToString());
            }
            else if (violation.MemberCheck is { } memberCheck)
            {
                var member = violation.Member!;
                location = violation.Finding.Location
                    ?? MemberSquiggleLocator.Resolve(member, memberCheck.SquiggleAt, ct);
                properties = FixProperties(
                        violation.Finding.Properties,
                        memberCheck.FixKind,
                        memberCheck.CustomFixTag)
                    .SetItem("memberSquiggleAt", memberCheck.SquiggleAt.ToString())
                    .SetItem("memberName", member.Name);
            }
            else if (violation.FocusPath is null)
            {
                location = DeterministicLocations.PrimaryLocation(type.Symbol);
                properties = ImmutableDictionary<string, string?>.Empty;
            }
            else
            {
                // Lens violations already point at the offender and carry no fix.
                // The type's own trees come first, in case several trees share a path.
                var trees = type.Symbol.DeclaringSyntaxReferences
                    .Select(static reference => reference.SyntaxTree)
                    .Concat(compilation.SyntaxTrees);
                return violation.ToInfo().Materialize(
                    violation.Descriptor, violation.Location?.ToLocation(trees));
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
            var result = (properties ?? ImmutableDictionary<string, string?>.Empty)
                .SetItem("fixKind", fix.ToString());
            return fix == FixKind.Custom && !string.IsNullOrEmpty(customFixTag)
                ? result.SetItem("customFixTag", customFixTag)
                : result;
        }
    }
}
