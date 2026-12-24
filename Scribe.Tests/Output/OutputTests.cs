using Microsoft.CodeAnalysis;
using Scribe.Testing;
using Shouldly;
using Xunit;

namespace Scribe.Tests.Output;

public class OutputTests
{
    private const string Marker = "class FillAttribute : System.Attribute { } class ThingAttribute : System.Attribute { }\n";

    [Fact]
    public void A_marked_method_gets_a_body_with_its_exact_signature()
    {
        var project = new TestProject(Marker).WithFile("Setup.cs", """
            using System.Collections.Generic;
            namespace Shop.App;

            public static partial class Setup<TKey> where TKey : class
            {
                internal partial record struct Inner
                {
                    [Fill] public static partial List<string?> Add<T>(List<string?> names, in int count, T[]? more = null, params object[] rest)
                        where T : class, new();
                    [Fill] public static partial List<string?> Add(List<string?> names);
                }
            }

            static partial class Extensions
            {
                [Fill] internal static partial List<string?> AddAll(this List<string?> names);
                [Fill] static partial void Quiet(List<string?> names);
            }

            [Thing] class One; [Thing] class Two;
            """);

        var output = project.Generate(new Filler()).AssertCompiles();

        output.Files.Count.ShouldBe(4);
        output.Files.Single(static file => file.Key.StartsWith("Extensions.AddAll", StringComparison.Ordinal)).Value
            .ShouldContain("""
                namespace Shop.App;

                partial class Extensions
                {
                    internal static partial global::System.Collections.Generic.List<string?> AddAll(this global::System.Collections.Generic.List<string?> names)
                    {
                        names.Add("One");
                        names.Add("Two");
                        return names;
                    }
                }
                """);
        project.AssertCached(new Filler());
    }

    [Fact]
    public void A_filled_method_keeps_to_the_meaning_that_names_have_in_the_project()
    {
        var project = new TestProject("""
            global using System; global using System.Threading; global using System.Timers;
            class FillAttribute : Attribute;
            namespace Shop
            {
                class List; class Type;
                static partial class Setup
                {
                    static string Console => "";
                    [Fill] public static partial void Add(System.Timers.Timer? timer, System.Collections.Generic.List<System.Type> types, Type own);
                }
            }
            """);

        var code = project.Generate(new Writer("""
            var list = new global::System.Collections.Generic.@List<int>();
            global::System.@Console.WriteLine(new global::System.Timers.@Timer(1).Interval);
            global::System.@GC.Collect();
            """)).AssertCompiles().SingleFile();

        code.ShouldContain("""
            namespace Shop;

            using global::System;
            using global::System.Timers;

            """);
        code.ShouldContain("new Timer(1)");
        code.ShouldContain("new global::System.Collections.Generic.List<int>()");
        code.ShouldContain("global::System.Console.Write");
        code.ShouldContain("    GC.Collect");
    }

    [Fact]
    public void Without_a_namespace_a_filled_method_has_complete_names() =>
        new TestProject("""
            global using System.Threading; global using System.Timers;
            class FillAttribute : System.Attribute;
            static partial class Setup { [Fill] public static partial void Add(); }
            """).Generate(new Writer("_ = new global::System.Timers.@Timer(1);")).AssertCompiles().SingleFile()
            .ShouldContain("new global::System.Timers.Timer(1)");

    [Fact]
    public void A_method_without_matches_or_with_a_body_still_compiles() =>
        new TestProject(Marker + """
            partial class C
            {
                [Fill] public static partial void Empty(System.Collections.Generic.List<string?> names);
                [Fill] public static void Ordinary() { }
                [Fill] public static partial void Written();
                public static partial void Written() { }
            }
            """).Generate(new Filler()).AssertCompiles().Files.Count.ShouldBe(1);

    public static TheoryData<Condition, bool> Conditions => new()
    {
        { Condition.TypeExists("System.Uri"), true },
        { Condition.TypeExists("Shop.Missing"), false },
        { Condition.AssemblyReferenced("system.runtime"), true },
        { Condition.AssemblyReferenced("Shop.Missing"), false },
        { Condition.AssemblyHas("ThingAttribute"), true },
        { Condition.AssemblyHas("FillAttribute"), false },
        { Condition.ProjectProperty("On"), true },
        { Condition.ProjectProperty("Off"), false },
        { Condition.ProjectProperty("Missing"), false },
        { Condition.ProjectProperty("Mode", "fast"), true },
        { Condition.ProjectProperty("Mode", "slow"), false },
        { Condition.Any(Stencil.Types().Named("^FillAttribute$")), true },
        { Condition.Any(Stencil.Types().Named("^Missing$")), false },
        { !Condition.ProjectProperty("On"), false },
        { Condition.ProjectProperty("On") & Condition.ProjectProperty("Off"), false },
        { Condition.ProjectProperty("On") | Condition.ProjectProperty("Off"), true },
    };

    [Theory]
    [MemberData(nameof(Conditions))]
    public void Output_depends_on_the_project(Condition condition, bool holds)
    {
        var project = new TestProject("[assembly: Thing]\n" + Marker)
            .WithProperty("On", "true").WithProperty("Off", "False").WithProperty("Mode", "Fast");

        var output = project.Generate(new Conditional(condition));

        output.Files.Count.ShouldBe(holds ? 2 : 0);
        output.Result.Diagnostics.Select(static diagnostic => diagnostic.GetMessage(null))
            .ShouldBe(holds ? [] : ["Add {this} first"]);
        if (holds)
        {
            project.AssertCached(new Conditional(condition));
        }
    }

    [Fact]
    public void A_filled_method_uses_the_header_setting_of_the_generator()
    {
        using var image = new MemoryStream();
        new TestProject("""
            using Microsoft.CodeAnalysis; using Scribe;
            [assembly: Scribe.NoScribeHeader]
            public class Filler : IIncrementalGenerator
            {
                public void Initialize(IncrementalGeneratorInitializationContext context) =>
                    context.FillMarkedMethods(
                        "FillAttribute", context.CompilationProvider, static (quill, _, _) => quill.Line("return;"));
            }
            """).WithReference(typeof(Quill)).WithReference(typeof(IIncrementalGenerator)).ToCompilation()
            .Emit(image, cancellationToken: TestContext.Current.CancellationToken).Success.ShouldBeTrue();
        var filler = (IIncrementalGenerator)Activator.CreateInstance(
            System.Reflection.Assembly.Load(image.ToArray()).GetType("Filler")!)!;

        var file = new TestProject("""
            class FillAttribute : System.Attribute;
            partial class Setup { [Fill] partial void Add(); }
            """).Generate(filler).AssertCompiles().Files.Values.ShouldHaveSingleItem();

        file.ShouldStartWith("// <auto-generated/>");
        file.ShouldNotContain("SPOKEN");
    }

    [Fact]
    public void A_filled_method_gets_the_settings_of_its_attribute()
    {
        var files = new TestProject("""
            class FillAttribute<T> : System.Attribute { public string Prefix { get; set; } }
            partial class Setup
            {
                [Fill<int>(Prefix = "a")] partial void First();
                [Fill<string>] partial void Second();
            }
            """).Generate(new SettingsReader()).AssertCompiles().Files.Values.ToList();

        files.Count.ShouldBe(2);
        files.ShouldContain(static file => file.Contains("void First()") && file.Contains("_ = \"a Int32\";"));
        files.ShouldContain(static file => file.Contains("void Second()") && file.Contains("_ = \"none String\";"));
    }

    [Fact]
    public void Settings_are_cached() =>
        new TestProject("""
            class FillAttribute<T> : System.Attribute { public string Prefix { get; set; } }
            partial class Setup { [Fill<int>] partial void First(); }
            """).AssertCached(new SettingsReader());

    private sealed class SettingsReader : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context) =>
            context.FillMarkedMethods(
                "FillAttribute`1",
                static (ref attribute) => attribute.Named("Prefix", "none") + " " + attribute.TypeArg(0)?.Name,
                context.CompilationProvider.Select(static (compilation, _) => compilation.AssemblyName),
                static (quill, _, settings, _) => quill.Line($"_ = \"{settings}\";"));
    }

    private sealed class Filler : IIncrementalGenerator
    {
        private static readonly Shape<string> s_things =
            Stencil.Types().WithAttribute("ThingAttribute").Select(static found => found.Symbol.Name);

        public void Initialize(IncrementalGeneratorInitializationContext context) =>
            context.FillMarkedMethods("FillAttribute", s_things.ToCollectedProvider(context), static (quill, method, things) =>
            {
                var names = method.Parameters[0];
                method.Takes("System.Collections.Generic.List<string?>").ShouldBeTrue();
                quill.LinesFor(things, thing => $"{names.Name}.Add(\"{thing}\");");
                if (method.ReturnType != "void")
                {
                    quill.Line($"return {names.Name};");
                }
            });
    }

    private sealed class Writer(string body) : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context) =>
            context.FillMarkedMethods("FillAttribute", context.CompilationProvider, (quill, _, _) => quill.Lines(body));
    }

    private sealed class Conditional(Condition condition) : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            var name = context.CompilationProvider.Select(static (compilation, _) => compilation.AssemblyName);
            context.RegisterSourceOutput(
                name.OnlyWhen(context, condition), static (output, _) => output.AddSource("One.g.cs", "class One;"));
            context.RegisterSourceOutput(
                Stencil.Types().Named("^FillAttribute$").Select(static found => found.Symbol.Name)
                    .ToProvider(context).OnlyWhen(context, condition),
                static (output, _) => output.AddSource("Many.g.cs", "class Many;"));
            context.ReportUnless(condition, "SHOP1", "Missing", "Add {this} first");
        }
    }
}

public class RuleListTests
{
    private static readonly RuleList s_rules = RuleList.Of(
        Stencil.Types().MustBeSealed("SHOP2").ShouldBePartial("SHOP1").ToAnalyzer());

    [Fact]
    public void Files_have_to_match_the_rules()
    {
        var directory = Directory.CreateTempSubdirectory("scribe-rules-");
        try
        {
            var docs = Path.Combine(directory.FullName, "rules.md");
            File.WriteAllText(docs, "# Rules\n<!-- rules:start -->\nold\n<!-- rules:end -->\nMore.\n");
            File.WriteAllText(
                Path.Combine(directory.FullName, "AnalyzerReleases.Shipped.md"), "## Release 1.0\nSHOP1 | X | Warning | Old\n");

            Should.Throw<TestFailedException>(() => s_rules.AssertDocumentedIn(docs)).Message.ShouldContain("- old");
            Should.Throw<TestFailedException>(() => s_rules.AssertReleaseNotes(directory.FullName))
                .Message.ShouldContain("+ SHOP2 | Scribe.Shape | Error | Type must be sealed");

            File.WriteAllText(docs, "# Rules\n<!-- rules:start -->\n\n" + s_rules.ToMarkdown() + "\n<!-- rules:end -->\nMore.\n");
            s_rules.AssertDocumentedIn(docs);
            s_rules.ToMarkdown().ShouldContain("| SHOP1 | Warning | Type '{0}' should be declared 'partial' |\n| SHOP2 | Error |");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
