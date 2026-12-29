using System.Globalization;
using Microsoft.CodeAnalysis;
using Scribe.Testing;
using Shouldly;
using Xunit;

namespace Scribe.Tests.Shapes;

/// <summary>Attributes on the whole project.</summary>
public class AssemblyShapeTests
{
    private const string Contracts = """
        namespace Shop
        {
            public interface IKey { }
            [System.AttributeUsage(System.AttributeTargets.All, AllowMultiple = true)]
            public class ConvertersAttribute(string name = "none") : System.Attribute { public string Name => name; public string Namespace { get; set; } }
            [System.AttributeUsage(System.AttributeTargets.All, AllowMultiple = true)]
            public class RegisterAttribute(System.Type type) : System.Attribute { public System.Type Type => type; }
        }

        """;

    private static readonly AssemblyShape s_marked = Stencil.Assembly().WithAttribute("Shop.ConvertersAttribute");

    private static readonly Shape<string> s_settings = s_marked.Select<string>(static project =>
        $"{project.Name}|{project.Fqn}|{project.FileName}|{project.Attribute.Ctor<string>(0)}|{project.Attribute.Named("Namespace", "-")}");

    [Theory]
    [InlineData("""[assembly: Shop.Converters("a", Namespace = "Shop.Json")]""", "My-App|My-App|My-App|a|Shop.Json")]
    [InlineData("[assembly: Shop.Converters]", "My-App|My-App|My-App|none|-")]
    [InlineData("""using C = Shop.ConvertersAttribute; [assembly: C("b")]""", "My-App|My-App|My-App|b|-")]
    [InlineData("""[assembly: Shop.Converters("a"), Shop.Converters("b")]""", "My-App|My-App|My-App|a|-")]
    [InlineData("[module: Shop.Converters]", "")]
    [InlineData("[Shop.Converters] class A { }", "")]
    [InlineData("class A { }", "")]
    public void A_generator_reads_the_arguments(string source, string expected) =>
        Generate(s_settings, new TestProject(Contracts).WithFile("Settings.cs", source).WithAssemblyName("My-App")).ShouldBe(expected);

    [Fact]
    public void Two_files_with_the_attribute_are_one_match() =>
        new TestProject(Contracts)
            .WithFile("A.cs", """[assembly: Shop.Converters("a")]""")
            .WithFile("B.cs", """[assembly: Shop.Converters("b")]""")
            .Generate(new EachGenerator(s_marked.Select<string>(static project => project.Attribute.Ctor<string>(0)!)))
            .Files.Keys.ShouldBe(["a.g.cs"]);

    [Fact]
    public void Without_an_attribute_there_is_always_a_match()
    {
        var project = new TestProject("class A { }").WithAssemblyName("App");

        Generate(Stencil.Assembly().Select<string>(static found => found.Name), project).ShouldBe("App");
        Generate(Stencil.Assembly().Matching(static found => found.Name == "Other").Select<string>(static found => found.Name), project)
            .ShouldBe("");
    }

    [Fact]
    public void It_stays_cached()
    {
        var project = new TestProject("[assembly: Shop.Converters]\n" + Contracts);
        foreach (var shape in new[] { s_settings, Stencil.Assembly().Select<string>(static found => found.Name) })
        {
            project.AssertCached(new ListGenerator(shape));
            project.AssertCachedWhenMoved(new ListGenerator(shape));
        }
    }

    [Fact]
    public void References_are_read_only_when_asked_for()
    {
        var contracts = new TestProject(Contracts).WithAssemblyName("Contracts");
        var library = new TestProject("""[assembly: Shop.Converters("lib")]""").WithAssemblyName("Lib").WithReference(contracts);
        var project = new TestProject("""[assembly: Shop.Converters("own")]""").WithAssemblyName("App")
            .WithReference(contracts).WithReference(library);

        Generate(s_marked.Select<string>(static found => found.Name), project).ShouldBe("App");
        Generate(s_marked.IncludingReferences().Select<string>(static found => found.Name), project).ShouldBe("Lib, App");
    }

    [Theory]
    [InlineData("""[assembly: Shop.Converters({|T1:""|})] [assembly: Shop.Converters("a"), Shop.Converters({|T1:""|})]""")]
    [InlineData("""[Shop.Converters({|T1:""|})] class A { }""")]
    public Task An_attribute_is_checked_wherever_it_is(string source) =>
        new TestProject(Contracts).WithFile("Settings.cs", source).AssertDiagnosticsAsync(
            Stencil.Attribute("Shop.ConvertersAttribute").ArgumentMustNotBeEmpty(0, "T1").ToAnalyzer());

    [Fact]
    public Task Your_own_rules_point_at_the_attribute() =>
        new TestProject(Contracts).WithFile("Settings.cs", """
            using Shop;
            [assembly: {|T1:Converters("a")|}]
            [assembly: Register(typeof(int)), {|T2:Register(typeof(string))|}]
            """).AssertDiagnosticsAsync(new ShapeSet(
                s_marked.Check((_, _, _) => false, "T1", "Any", "{0}"),
                Stencil.Assembly().WithAttribute("Shop.RegisterAttribute").CheckEach(
                    static (project, _, _) => project.GetAttributes().Where(static attribute =>
                        attribute.AttributeClass!.Name == "RegisterAttribute"
                        && attribute.ConstructorArguments[0].Value is ITypeSymbol { SpecialType: SpecialType.System_String }),
                    "T2", "Text", "{1}",
                    static (project, _) => EquatableArray.Create(project.Name, "text"),
                    location: static attribute => attribute.ApplicationSyntaxReference!.GetSyntax().GetLocation())).ToAnalyzer());

    [Fact]
    public async Task A_rule_without_a_place_belongs_to_the_project()
    {
        var rule = Stencil.Assembly()
            .Check(static (project, _, _) => project.Name.StartsWith("Shop", StringComparison.Ordinal), "T1", "Name", "'{0}' must start with Shop");

        // Files with other assembly attributes don't repeat it.
        var project = new TestProject(Contracts).WithFile("Other.cs", "[assembly: Shop.Converters]").WithAssemblyName("App");
        var diagnostic = (await project.AnalyzeAsync(rule.ToAnalyzer())).ShouldHaveSingleItem();
        diagnostic.Location.ShouldBe(Location.None);
        diagnostic.GetMessage(CultureInfo.InvariantCulture).ShouldBe("'App' must start with Shop");
        (await project.WithAssemblyName("Shop.App").AnalyzeAsync(rule.ToAnalyzer())).ShouldBeEmpty();
    }

    [Fact]
    public Task A_finding_outside_of_a_file_with_assembly_attributes_is_reported_too() =>
        new TestProject(Contracts + "class {|T1:A|} { }").WithFile("Settings.cs", "[assembly: Shop.Converters]").AssertDiagnosticsAsync(
            s_marked.CheckEach(
                static (_, compilation, _) => compilation.GetTypeByMetadataName("A")!.Locations,
                "T1", "Any", "{0}", static (project, _) => EquatableArray.Create(project.Name), location: static place => place).ToAnalyzer());

    [Fact]
    public async Task Many_files_share_one_search()
    {
        var searches = 0;
        var rule = s_marked.CheckEach(
            (project, _, _) =>
            {
                Interlocked.Increment(ref searches);
                return project.GetAttributes().Where(static attribute => attribute.AttributeClass!.Name == "ConvertersAttribute");
            },
            "T1", "Any", "{0}", static (project, _) => EquatableArray.Create(project.Name),
            location: static attribute => attribute.ApplicationSyntaxReference!.GetSyntax().GetLocation());
        var project = Enumerable.Range(0, 20).Aggregate(
            new TestProject(Contracts), static (all, i) => all.WithFile(i + ".cs", "[assembly: Shop.Converters]"));

        (await project.AnalyzeAsync(rule.ToAnalyzer())).Select(static found => found.Location.SourceTree!.FilePath).Distinct().Count().ShouldBe(20);
        searches.ShouldBe(1);
    }

    [Fact]
    public Task An_attribute_can_link_the_project_to_types()
    {
        var key = Stencil.Types().Implementing("Shop.IKey").CalledA("key");
        var registers = Stencil.Assembly().RelatedTo(key, via => via.Attribute("Shop.RegisterAttribute").Argument(0));
        return new TestProject(Contracts + "class A : Shop.IKey { } class {|T1:B|} : Shop.IKey { } class C { }")
            .WithFile("Settings.cs", """
                using Shop;
                [assembly: Register(typeof(A)), {|T2:Register(typeof(C))|}]
                """)
            .AssertDiagnosticsAsync(new ShapeSet(
                key.MustHaveExactly(1, registers, "T1"), registers.TargetMustMatch("T2")).ToAnalyzer());
    }

    [Fact]
    public Task When_works_on_the_project() =>
        new TestProject(Contracts).WithFile("Settings.cs", "[assembly: {|T1:Shop.Converters|}]").AssertDiagnosticsAsync(
            s_marked.When(
                static it => it.Matching(static project => project.GetAttributes().Length > 0),
                static then => then.Check((_, _, _) => false, "T1", "Any", "{0}")).ToAnalyzer());

    private static string Generate(Shape<string> shape, TestProject project) =>
        project.Generate(new ListGenerator(shape)).SingleFile();

#pragma warning disable RS1036, RS1041, RS1042, RS1038 // For these tests only, never shipped.
    [Generator]
    private sealed class ListGenerator(Shape<string> shape) : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context) =>
            context.RegisterSourceOutput(
                shape.ToCollectedProvider(context),
                static (output, found) => output.AddSource("List.g.cs", string.Join(", ", found)));
    }

    [Generator]
    private sealed class EachGenerator(Shape<string> shape) : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context) =>
            context.RegisterSourceOutput(
                shape.ToProvider(context), static (output, found) => output.AddSource(found + ".g.cs", ""));
    }
}
