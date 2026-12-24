using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace Scribe.Ink;

/// <summary>
///     Writes the analyzer and the code fixes for each class marked <c>[ScribeRules]</c>, because Roslyn only
///     finds those through a class of their own. The code fixes can also be in a project that references the rules.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class RulesGenerator : IIncrementalGenerator
{
    private const string AttributeName = "Scribe.ScribeRulesAttribute";

    private static readonly DiagnosticDescriptor s_noRules = new(
        id: "SCRIBE904",
        title: "Class marked [ScribeRules] has no rules",
        messageFormat: "'{0}' has no static field or property with rules that isn't private, so no analyzer is generated",
        category: "Scribe",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    /// <inheritdoc/>
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var classes = context.SyntaxProvider.ForAttributeWithMetadataName(
            AttributeName, static (_, _) => true, static (ctx, ct) =>
                Read((INamedTypeSymbol)ctx.TargetSymbol, ctx.SemanticModel.Compilation, ct));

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
                    rules, "Analyzer", "global::Scribe.ShapeAnalyzer",
                    "[global::Microsoft.CodeAnalysis.Diagnostics.DiagnosticAnalyzer(\"C#\")]",
                    // The analyzer can then report that the rules can't be created.
                    creation: "static () => "));
            }

            WriteFixes(output, rules);
        });

        // Rules in one project and their fixes in another, which is how to keep Workspaces out of the analyzer.
        var referenced = context.CompilationProvider.SelectMany(static (compilation, ct) => ReadReferences(compilation, ct));
        context.RegisterSourceOutput(referenced, static (output, rules) => WriteFixes(output, rules));
    }

    private static void WriteFixes(SourceProductionContext output, RulesClass rules)
    {
        if (rules.WritesFixes)
        {
            output.AddSource(rules.HintName + "Fixes.g.cs", Write(
                rules, "Fixes", "global::Scribe.Fixes.ShapeCodeFixProvider",
                "[global::Microsoft.CodeAnalysis.CodeFixes.ExportCodeFixProvider(\"C#\"), global::System.Composition.Shared]"));
        }
    }

    private static ImmutableArray<RulesClass> ReadReferences(Compilation compilation, CancellationToken ct)
    {
        if (compilation.GetTypeByMetadataName(AttributeName) is not { } attribute
            || compilation.GetTypeByMetadataName("Scribe.Fixes.ShapeCodeFixProvider") is null)
        {
            return ImmutableArray<RulesClass>.Empty;
        }

        // This runs after every edit, so look only into the few assemblies that use Scribe.
        return compilation.SourceModule.ReferencedAssemblySymbols
            .Where(assembly => assembly.Modules.Any(module => module.ReferencedAssemblies.Contains(attribute.ContainingAssembly.Identity)))
            .SelectMany(static assembly => TypesIn(assembly.GlobalNamespace))
            .Where(type => type.GetAttributes().Any(data => SymbolEqualityComparer.Default.Equals(data.AttributeClass, attribute)))
            .Select(type => Read(type, compilation, ct))
            .Where(static rules => rules.Sources.Length > 0)
            .ToImmutableArray();
    }

    private static IEnumerable<INamedTypeSymbol> TypesIn(INamespaceOrTypeSymbol container) =>
        container.GetMembers().OfType<INamespaceOrTypeSymbol>().SelectMany(static member =>
            member is INamedTypeSymbol type ? TypesIn(type).Prepend(type) : TypesIn(member));

    private static RulesClass Read(INamedTypeSymbol type, Compilation compilation, CancellationToken ct)
    {
        var ruleSource = compilation.GetTypeByMetadataName("Scribe.RuleSource");
        var shape = compilation.GetTypeByMetadataName("Scribe.Shape`1");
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
            Location: sources.Count == 0 && type.Locations[0].IsInSource ? Position.Of(type.Locations[0]) : null);

        bool Exists(string suffix) =>
            new[] { compilation.Assembly, type.ContainingAssembly }.Any(assembly =>
                assembly.GetTypeByMetadataName((ns.Length == 0 ? "" : ns + ".") + name + suffix) is not null);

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

    private static string Write(RulesClass rules, string suffix, string baseType, string attributes, string creation = "")
    {
        var ns = rules.Namespace.Length == 0 ? "" : $"namespace {rules.Namespace};\n\n";
        return $"""
            // <auto-generated/>
            #nullable enable

            {ns}{attributes}
            public sealed class {rules.Name}{suffix}() : {baseType}({creation}new global::Scribe.ShapeSet(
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
