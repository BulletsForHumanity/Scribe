using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace Scribe.Ink;

/// <summary>
///     Writes the analyzer and the code fixes for each class marked <c>[ScribeRules]</c>, because Roslyn only
///     finds those through a class of their own.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class RulesGenerator : IIncrementalGenerator
{
    private const string AttributeName = "Scribe.Shapes.ScribeRulesAttribute";

    private static readonly DiagnosticDescriptor s_noRules = new(
        id: "SCRIBE403",
        title: "Class marked [ScribeRules] has no rules",
        messageFormat: "'{0}' has no static field or property with rules that isn't private, so no analyzer is generated",
        category: "Scribe",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    /// <inheritdoc/>
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var classes = context.SyntaxProvider.ForAttributeWithMetadataName(
            AttributeName, static (_, _) => true, static (ctx, ct) => Read(ctx, ct));

        context.RegisterSourceOutput(classes, static (output, rules) =>
        {
            if (rules.Sources.Length == 0)
            {
                output.ReportDiagnostic(Diagnostic.Create(s_noRules, rules.Location?.ToLocation(), rules.Name));
                return;
            }

            if (rules.WritesAnalyzer)
            {
                output.AddSource(rules.HintName + "Analyzer.g.cs", Write(
                    rules, "Analyzer", "global::Scribe.Shapes.ShapeAnalyzer",
                    "[global::Microsoft.CodeAnalysis.Diagnostics.DiagnosticAnalyzer(\"C#\")]"));
            }

            if (rules.WritesFixes)
            {
                output.AddSource(rules.HintName + "Fixes.g.cs", Write(
                    rules, "Fixes", "global::Scribe.Fixes.ShapeCodeFixProvider",
                    "[global::Microsoft.CodeAnalysis.CodeFixes.ExportCodeFixProvider(\"C#\"), global::System.Composition.Shared]"));
            }
        });
    }

    private static RulesClass Read(GeneratorAttributeSyntaxContext context, CancellationToken ct)
    {
        var type = (INamedTypeSymbol)context.TargetSymbol;
        var compilation = context.SemanticModel.Compilation;
        var ruleSource = compilation.GetTypeByMetadataName("Scribe.Shapes.RuleSource");
        var shape = compilation.GetTypeByMetadataName("Scribe.Shapes.Shape`1");
        var reference = type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

        var sources = type.GetMembers()
            .Where(member => member.IsStatic && !member.IsImplicitlyDeclared
                && compilation.IsSymbolAccessibleWithin(member, compilation.Assembly)
                && HoldsRules(member))
            .Select(member => reference + "." + member.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat
                .WithMemberOptions(SymbolDisplayMemberOptions.None)
                .WithKindOptions(SymbolDisplayKindOptions.None)))
            .ToList();
        ct.ThrowIfCancellationRequested();

        // A nested class gives its outer classes to the name, so that two nested `Rules` don't clash.
        var name = type.Name;
        for (var outer = type.ContainingType; outer is not null; outer = outer.ContainingType)
        {
            name = outer.Name + name;
        }

        var ns = type.ContainingNamespace.IsGlobalNamespace ? "" : type.ContainingNamespace.ToDisplayString();
        var writesFixes = compilation.GetTypeByMetadataName("Scribe.Fixes.ShapeCodeFixProvider") is not null;
        return new RulesClass(
            name,
            ns,
            string.Join(",\n    ", sources),
            WritesAnalyzer: !Exists("Analyzer"),
            WritesFixes: writesFixes && !Exists("Fixes"),
            // Only the warning needs a location, and it would run the output again whenever a line moves.
            Location: sources.Count == 0 ? Position.Of(type.Locations[0]) : null);

        bool Exists(string suffix) =>
            compilation.Assembly.GetTypeByMetadataName((ns.Length == 0 ? "" : ns + ".") + name + suffix) is not null;

        bool HoldsRules(ISymbol member)
        {
            var held = member switch
            {
                IFieldSymbol field => field.Type,
                IPropertySymbol { GetMethod: not null } property => property.Type,
                _ => null,
            };
            for (var current = held as INamedTypeSymbol; current is not null; current = current.BaseType)
            {
                if (SymbolEqualityComparer.Default.Equals(current, ruleSource)
                    || SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, shape))
                {
                    return true;
                }
            }

            return false;
        }
    }

    private static string Write(RulesClass rules, string suffix, string baseType, string attributes)
    {
        var ns = rules.Namespace.Length == 0 ? "" : $"namespace {rules.Namespace};\n\n";
        return $"""
            // <auto-generated/>
            #nullable enable

            {ns}{attributes}
            public sealed class {rules.Name}{suffix}() : {baseType}(new global::Scribe.Shapes.ShapeSet(
                {rules.Sources}));

            """.Replace("\r\n", "\n");
    }

    private sealed record RulesClass(
        string Name,
        string Namespace,
        string Sources,
        bool WritesAnalyzer,
        bool WritesFixes,
        Position? Location)
    {
        public string HintName => Namespace.Length == 0 ? Name : Namespace + "." + Name;
    }

    private sealed record Position(string Path, TextSpan Span, LinePositionSpan Lines)
    {
        public static Position Of(Location location) =>
            new(location.SourceTree?.FilePath ?? "", location.SourceSpan, location.GetLineSpan().Span);

        public Location ToLocation() => Microsoft.CodeAnalysis.Location.Create(Path, Span, Lines);
    }
}
