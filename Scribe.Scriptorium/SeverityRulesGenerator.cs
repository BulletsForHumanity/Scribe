using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;

namespace Scribe.Scriptorium;

/// <summary>Emits every severity of the rules on relations, attribute shapes and code.</summary>
/// <remarks>Runs only while Scribe itself is built. Consumers get the compiled methods.</remarks>
[Generator(LanguageNames.CSharp)]
public sealed class SeverityRulesGenerator : IIncrementalGenerator
{
    private static readonly (string Class, string Name, string Parameters, string Call, string Arguments, string Doc)[] s_rules =
    [
        ("TypeShape", "{0}BeAccompaniedBy", "TypeShape companion, System.Func<INamedTypeSymbol, string?> named", "Accompanied", "companion, named", "Require another type in the same namespace, with a name that depends on this one: <c>order => \"I\" + order.Name + \"Command\"</c>. It has to match the filters of <paramref name=\"companion\"/>, and the code fix creates it. Where <paramref name=\"named\"/> returns null, nothing is needed."),
        ("TypeShape", "{0}NotUse", "TypeShape type", "Avoids", "type", "Forbid the code of this type to use a match of <paramref name=\"type\"/>: to name it anywhere, such as in a signature, a base list, an attribute or a method body, or to use one of its members, also when the type isn't written there. Only the filters of <paramref name=\"type\"/> count. A value that is only passed on doesn't count."),
        ("Relation", "Target{0}Match", "", "TargetMatches", "null", "Require every type that is named to match the relation's target. Without this rule, other types are ignored. The reference is reported, also when it names something unrelated."),
        ("Relation", "Target{0}Match", "TypeShape shape", "TargetMatches", "shape", "Require every type that is named to match <paramref name=\"shape\"/>. The reference is reported."),
        ("Relation", "Source{0}BeNestedInTarget", "", "SourceNested", "", "Require the source to sit inside the type it points at, at any depth."),
        ("Relation", "Target{0}BeNestedInSource", "", "TargetNested", "", "Require the target to sit inside the type that points at it, at any depth."),
        ("Relation", "Target{0}PointBack", "Relation other", "PointsBack", "other", "Require the target to point back at the source through <paramref name=\"other\"/>. The reference without an answer is reported."),
        ("Relation", "{0}NotRepeat", "", "Unique", "", "Forbid a source to point at the same target twice."),
        ("Relation", "{0}BeNamed", "System.Func<INamedTypeSymbol, string> name", "NamedAfter", "name", "Require a name that depends on the target, such as <c>event => \"Apply\" + event.Name</c>. With <c>Through</c>, it is what points that needs the name. If it points at several, any of their names will do."),
        ("Relation", "{0}NotLoop", "", "NoLoop", "", "Forbid links that lead back to where they started. Each link of a loop is reported."),
        ("UsageShape<TUse, TSelf>", "{0}NotExist", "", "Forbidden", "", "Forbid this code."),
        ("UsageShape<TUse, TSelf>", "{0}BeInside", "Shape place", "OnlyInside", "place", "Require this code to be inside a match of <paramref name=\"place\"/>, at any depth."),
        ("UsageShape<TUse, TSelf>", "{0}BeDeclaredThrough", "Relation[] path", "Declared", "path", "Require what is used to be declared by the match that the code is in. The relations lead from there to the declared type, one after the other: <c>[Handles, Raises]</c> goes from a handler to its command, and from there to its events. Code outside of any match is left alone."),
        ("UsageShape<TUse, TSelf>", "{0}NotBeDeclaredThrough", "Relation[] path", "NotDeclared", "path", "Forbid what is used to be declared this way by the match that the code is in. The relations work as in <c>MustBeDeclaredThrough</c>."),
        ("FunctionShape<TOperation, TSelf>", "{0}BeStatic", "", "Static", "", "Require <c>static</c>, which forbids to capture variables and so avoids allocations."),
        ("FunctionShape<TOperation, TSelf>", "{0}NotBeAsync", "", "NotAsync", "", "Forbid the <c>async</c> modifier."),
        ("AttributeShape", "TypeArgument{0}Be", "int index, TypeShape shape", "TypeArgumentIs", "new(index), shape", "Require a type argument to match <paramref name=\"shape\"/>. Only its filters count."),
        ("AttributeShape", "Argument{0}Be", "int index, TypeShape shape", "ArgumentIs", "new(index), shape", "Require a <c>typeof</c> in a constructor argument to match <paramref name=\"shape\"/>. Only its filters count."),
        ("AttributeShape", "Argument{0}Be", "string name, TypeShape shape", "ArgumentIs", "new(name), shape", "Require a <c>typeof</c> in a named argument to match <paramref name=\"shape\"/>. Only its filters count."),
        ("AttributeShape", "Argument{0}Match", "int index, string pattern", "ArgumentMatches", "new(index), pattern", "Require a string in a constructor argument to match a regular expression."),
        ("AttributeShape", "Argument{0}Match", "string name, string pattern", "ArgumentMatches", "new(name), pattern", "Require a string in a named argument to match a regular expression."),
        ("AttributeShape", "Argument{0}NotBeEmpty", "int index", "ArgumentNotEmpty", "new(index)", "Forbid a constructor argument to be null, empty or only spaces."),
        ("AttributeShape", "Argument{0}NotBeEmpty", "string name", "ArgumentNotEmpty", "new(name)", "Forbid a named argument to be null, empty or only spaces."),
    ];

    private static readonly (string Word, string Severity, string Level)[] s_severities =
    [
        ("Must", "Error", ""),
        ("Should", "Warning", " Reported as a warning."),
        ("Could", "Info", " Reported as a suggestion."),
    ];

    /// <inheritdoc />
    public void Initialize(IncrementalGeneratorInitializationContext context) =>
        context.RegisterPostInitializationOutput(static ctx =>
            ctx.AddSource("SeverityRules.g.cs", BuildSource()));

    private static string BuildSource()
    {
        var sb = new StringBuilder();
        sb.Append(
            """
            // <auto-generated by Scribe.Scriptorium — do not edit />
            #nullable enable
            using Microsoft.CodeAnalysis;

            namespace Scribe;


            """);
        foreach (var group in s_rules.GroupBy(static rule => rule.Class))
        {
            sb.Append($"partial class {group.Key}\n{{\n");
            foreach (var (_, pattern, parameters, call, arguments, doc) in group)
            {
                foreach (var (word, severity, level) in s_severities)
                {
                    if (word == "Could" && pattern.Contains("{0}Not"))
                    {
                        continue;
                    }

                    sb.Append(
                        $$"""
                            /// <summary>{{doc}}{{level}}</summary>
                            public {{(group.Key.Contains("TSelf") ? "TSelf" : group.Key)}} {{string.Format(pattern, word)}}({{parameters}}{{(parameters.Length > 0 ? ", " : "")}}DiagnosticSpec? spec = null) =>
                                {{call}}(spec, DiagnosticSeverity.{{severity}}{{(arguments.Length > 0 ? ", " : "")}}{{arguments}});


                        """);
                }
            }

            sb.Append("}\n\n");
        }

        return sb.ToString().Replace("\r\n", "\n");
    }
}
