using System.Diagnostics.CodeAnalysis;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Scribe.Testing;
using Shouldly;
using Xunit;

namespace Scribe.Tests.Shapes;

/// <summary>Shapes of what types and methods contain.</summary>
public class MemberShapeTests
{
    private const string Contracts = """
        using System;
        namespace Shop
        {
            [AttributeUsage(AttributeTargets.All)] public class MarkAttribute : Attribute { }
            [AttributeUsage(AttributeTargets.All)] public class MarkAttribute<T> : Attribute { }
        }

        """;

    // One of each kind, with every declaration form that has its own syntax.
    private const string Everything = Contracts + """
        [Shop.Mark] partial record Row([property: Shop.Mark] int Positional)
        {
            [Shop.Mark] int Property { get; set; }
            [Shop.Mark] int this[int index] => index;
            [Shop.Mark] int _field, _second;
            [Shop.Mark] const int Constant = 1;
            [Shop.Mark] event Action Changed, Moved;
            [Shop.Mark] event Action Custom { add { } remove { } }
            [Shop.Mark] Row() : this(1) { }
            [Shop.Mark] static Row() { }
            [Shop.Mark] void Method([Shop.Mark] int parameter) { void Local([Shop.Mark] int inner) { } }
            [Shop.Mark] partial void Split();
            partial void Split() { }
            void Unmarked<[Shop.Mark] T>() { }
            [Shop.Mark] public static Row operator +(Row a, Row b) => a;
            [Shop.Mark] public static implicit operator int(Row a) => 1;
        }
        enum Color { [Shop.Mark] Red, Green }
        delegate void Handler<[Shop.Mark] T>([Shop.Mark] int argument);
        """;

    public static TheoryData<string, Func<(Shape Shape, Shape<Name> Model)>, string> Subjects => new()
    {
        { "methods", () => Marked(Stencil.Methods()), "Method, Split" },
        { "constructors", () => Marked(Stencil.Constructors()), ".cctor, .ctor" },
        { "operators", () => Marked(Stencil.Operators()), "op_Addition" },
        { "conversions", () => Marked(Stencil.Conversions()), "op_Implicit" },
        { "properties", () => Marked(Stencil.Properties()), "Positional, Property" },
        { "indexers", () => Marked(Stencil.Indexers()), "this[]" },
        { "fields", () => Marked(Stencil.Fields()), "Constant, _field, _second" },
        { "enum members", () => Marked(Stencil.EnumMembers()), "Red" },
        { "events", () => Marked(Stencil.Events()), "Changed, Custom, Moved" },
        { "parameters", () => Marked(Stencil.Parameters()), "argument, parameter" },
        { "type parameters", () => Marked(Stencil.TypeParameters()), "T, T" },
        {
            "members", () => Marked(Stencil.Members()),
            ".cctor, .ctor, Changed, Constant, Custom, Method, Moved, Positional, Property, Red, Split, "
            + "_field, _second, op_Addition, op_Implicit, this[]"
        },
    };

    [Theory]
    [MemberData(nameof(Subjects))]
    [SuppressMessage("Usage", "xUnit1026", Justification = "Names the case.")]
    public async Task A_generator_and_an_analyzer_find_the_same_symbols(
        string subject, Func<(Shape Shape, Shape<Name> Model)> create, string expected)
    {
        var project = new TestProject(Everything).AllowingCompilerErrors();
        var (shape, model) = create();

        var output = project.Generate(new NamesGenerator(model));
        output.SingleFile().ShouldBe("// " + expected);

        var diagnostics = await project.AnalyzeAsync(shape.ToAnalyzer());
        string.Join(", ", diagnostics.Select(d => d.Properties["memberName"]!).Order(StringComparer.Ordinal))
            .ShouldBe(expected);
        diagnostics.ShouldAllBe(d => d.Location.SourceSpan.Length < 12, "each one points at a name");
    }

    [Theory]
    [MemberData(nameof(Subjects))]
    [SuppressMessage("Usage", "xUnit1026", Justification = "Names the case.")]
    public void Models_stay_cached(
        string subject, Func<(Shape Shape, Shape<Name> Model)> create, string expected) =>
        new TestProject(Everything).AllowingCompilerErrors().AssertCached(new NamesGenerator(create().Model));

    [Fact]
    public Task Filters_narrow_the_search() =>
        new TestProject(Contracts + """
            [Shop.Mark] class Marked
            {
                static int {|T1:LoadAll|}() => 1;
                static string LoadText() => "";
                int LoadOne() => 1;
                static int Save() => 1;
            }
            class Other { static int LoadAll() => 1; }
            """)
        .AssertDiagnosticsAsync(Stencil.Methods()
            .Named("^Load").Static().Returning("int").WithVisibility(Accessibility.Private)
            .DeclaredIn(Stencil.Types().WithAttribute("Shop.MarkAttribute"))
            .MustBeNamed("^$", "T1").ToAnalyzer());

    [Fact]
    public Task Method_rules() =>
        new TestProject("""
            using System.Threading.Tasks;
            partial class A
            {
                partial void {|T4:{|T6:Good|}|}<T>();
                async {|T5:Task|} {|T1:{|T2:{|T6:Slow|}|}|}() { await Task.Yield(); }
                void {|T1:{|T2:{|T4:Pair|}|}|}(string text, int[] numbers) { }
            }
            """)
        .AllowingCompilerErrors()
        .AssertDiagnosticsAsync(Stencil.Methods()
            .MustBePartial("T1")
            .MustBeGeneric("T2")
            .MustBeAsync("T4")
            .MustReturn("void", "T5")
            .MustHaveParameters("T6", ["string", "int[]"])
            .ToAnalyzer());

    [Fact]
    public Task Property_and_field_rules() =>
        new TestProject("""
            class A
            {
                public required int Good { get; init; }
                public {|T1:string|} {|T2:{|T3:Bad|}|} { get; set; } = "";
            }
            """)
        .AssertDiagnosticsAsync(Stencil.Properties()
            .MustBeOfType("System.Int32", "T1").MustBeReadOnly("T2").MustBeRequired("T3").ToAnalyzer());

    [Fact]
    public Task Parameter_and_type_parameter_rules() =>
        new TestProject("""
            interface IKey { }
            class A<{|T9:T|}, TKey> where TKey : IKey
            {
                void M({|T1:string|} text, int count = 1) { }
            }
            """)
        .AssertDiagnosticsAsync(
            Stencil.Parameters().MustBeOfType("int", "T1").ToAnalyzer(),
            Stencil.TypeParameters().MustBeConstrainedTo("IKey", "T9").ToAnalyzer());

    [Fact]
    public Task A_member_in_the_wrong_place_is_reported() =>
        new TestProject(Contracts + """
            [Shop.Mark] class Right { [Shop.Mark<int>] void Apply() { } }
            class Wrong { [Shop.Mark<int>] void {|SCRIBE115:Apply|}() { } }
            """)
        .AssertDiagnosticsAsync(Stencil.Methods().WithAttribute("Shop.MarkAttribute`1")
            .MustBeDeclaredIn(Stencil.Types().WithAttribute("Shop.MarkAttribute")).ToAnalyzer());

    [Fact]
    public async Task Messages_name_the_kind_of_symbol()
    {
        var project = new TestProject("class A { A() { } int this[int i] => i; }");

        (await Messages(project, Stencil.Constructors().MustBePublic()))
            .ShouldBe(["Constructor 'A' must be declared 'public'"]);
        (await Messages(project, Stencil.Indexers().MustBeDeclaredIn(Stencil.Types().Named("^B").OfKind(TypeKinds.Record))))
            .ShouldBe(["Indexer 'this[]' must be declared in a record named like '^B'"]);
    }

    [Fact]
    public void Severity_comes_from_the_name()
    {
        Stencil.Methods().ShouldBePublic().Definition.Descriptors.Single().DefaultSeverity
            .ShouldBe(DiagnosticSeverity.Warning);
        Stencil.Methods().CouldBePublic().Definition.Descriptors.Single().DefaultSeverity
            .ShouldBe(DiagnosticSeverity.Info);
    }

    [Fact]
    public void Members_of_referenced_projects_are_found()
    {
        var contracts = new TestProject(Contracts).WithAssemblyName("Contracts");
        var library = new TestProject("""
            public class Library { [Shop.Mark] public void Open() { } [Shop.Mark] internal void Hidden() { } }
            """).WithAssemblyName("Library").WithReference(contracts);

        new TestProject("class Own { [Shop.Mark] void Mine() { } }")
            .WithReference(contracts).WithReference(library)
            .Generate(new NamesGenerator(Marked(Stencil.Methods().IncludingReferences()).Model))
            .SingleFile().ShouldBe("// Mine, Open");
    }

    private static async Task<IEnumerable<string>> Messages(TestProject project, Shape shape) =>
        (await project.AnalyzeAsync(shape.ToAnalyzer())).Select(static d =>
            d.GetMessage(System.Globalization.CultureInfo.InvariantCulture));

    private static (Shape Shape, Shape<Name> Model) Marked<TSymbol, TSelf>(SymbolShape<TSymbol, TSelf> shape)
        where TSymbol : class, ISymbol
        where TSelf : SymbolShape<TSymbol, TSelf>
    {
        var marked = shape.WithAttribute("Shop.MarkAttribute");
        return (marked.MustBeNamed("^$"), marked.Select(static match => new Name(match.Name)));
    }

    public sealed record Name(string Value);

    private sealed class NamesGenerator(Shape<Name> shape) : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context) =>
            context.RegisterSourceOutput(
                shape.ToProvider(context).Collect(),
                static (output, names) => output.AddSource(
                    "Names.g.cs",
                    "// " + string.Join(", ", names.Select(static name => name.Value).Order(StringComparer.Ordinal))));
    }

    /// <summary>Scribe is built against a Roslyn that doesn't know these yet, so it has to recognise them itself.</summary>
    [Fact]
    public async Task Partial_properties_and_events_are_checked_once()
    {
        Assert.SkipUnless(Enum.IsDefined(typeof(LanguageVersion), 1400), "Needs a compiler with C# 14");
        var types = Stencil.Types().OfKind(TypeKinds.Class).WithAttribute("Shop.MarkAttribute");
        var rules = new ShapeSet(
            Stencil.Properties().DeclaredIn(types).MustBeStatic("P1"),
            Stencil.Properties().DeclaredIn(types).MustBePartial("P2"),
            Stencil.Indexers().DeclaredIn(types).MustBePartial("P3"),
            Stencil.Events().DeclaredIn(types).MustBeStatic("P4"),
            Stencil.Parameters().Matching(static p => p.ContainingSymbol is IPropertySymbol).MustBeNamed("^good$", "P5"));

        await new TestProject(Contracts + """
            [Shop.Mark] partial class A
            {
                private int _value;
                partial int {|P1:Split|} { get; set; }
                partial int Split { get => _value; set => _value = value; }
                int {|P1:{|P2:Whole|}|} { get; set; }
                partial int this[int {|P5:first|}] { get; }
                partial int this[int first] => first;
                partial int this[string good] { get; }
                partial int this[string good] => 1;
                partial event Action {|P4:Changed|};
                partial event Action Changed { add { } remove { } }
            }
            """).AssertDiagnosticsAsync(rules.ToAnalyzer());
    }

    public static TheoryData<string, Func<RuleSource>> ModifierRules => new()
    {
        {
            "class A { public virtual void V() { } public abstract class B { public abstract int P { get; } } public void {|T1:N|}() { } private void X() { } static void S() { } }"
            + " sealed class C { public void M() { } } interface I { void M(); }",
            () => Stencil.Members().Named("^[A-Z]$").MustBeVirtual("T1")
        },
        { "class A { {|T1:public virtual|} int P => 1; public int Q => 1; }", () => Stencil.Properties().MustNotBeVirtual("T1") },
        { "class A { public override string ToString() => \"\"; public int {|T1:Size|}() => 1; }", () => Stencil.Methods().MustOverride("T1") },
        { "class A { {|T1:public override|} string ToString() => \"\"; }", () => Stencil.Methods().MustNotOverride("T1") },
        { "class A { protected void M() { } {|T1:protected internal|} void N() { } }", () => Stencil.Methods().MustBeProtected("T1") },
        { "static class A { public static void M(this int x) { } public static void {|T1:N|}(int x) { } }", () => Stencil.Methods().MustBeExtensionMethod("T1") },
        { "static class A { public static void {|T1:M|}(this int x) { } }", () => Stencil.Methods().MustNotBeExtensionMethod("T1") },
        { "class A { public int P { get; init; } public int {|T1:Q|} { get; set; } public int {|T1:R|} => 1; }", () => Stencil.Properties().MustBeInitOnly("T1") },
        { "class A { {|T1:public required|} int P { get; set; } }", () => Stencil.Properties().MustNotBeRequired("T1") },
        { "class A { volatile int _a; int {|T1:_b|}; }", () => Stencil.Fields().MustBeVolatile("T1") },
        { "class A { public required int B; public int {|T1:C|}; }", () => Stencil.Fields().MustBeRequired("T1") },
        { "class A { void M(ref int a, int {|T1:b|}) { } }", () => Stencil.Parameters().MustBeRef("T1") },
        { "class A { void M(ref int {|T1:a|}, int b) { } }", () => Stencil.Parameters().MustNotBeRef("T1") },
        { "class A { void M(out int a, int {|T1:b|}) => a = 1; }", () => Stencil.Parameters().MustBeOut("T1") },
        { "class A { void M(out int {|T1:a|}, int b) => a = 1; }", () => Stencil.Parameters().MustNotBeOut("T1") },
        { "class A { void M(in int a, int {|T1:b|}) { } }", () => Stencil.Parameters().MustBeIn("T1") },
        { "class A { void M(in int {|T1:a|}, int b) { } }", () => Stencil.Parameters().MustNotBeIn("T1") },
        { "class A { void M(int {|T1:a|}, params int[] b) { } }", () => Stencil.Parameters().MustBeParams("T1") },
        { "class A { void M(int a, params int[] {|T1:b|}) { } }", () => Stencil.Parameters().MustNotBeParams("T1") },
        { "class A<T, {|T1:U|}> where T : unmanaged { }", () => Stencil.TypeParameters().MustBeUnmanaged("T1") },
        { "class A<T, {|T1:U|}> where T : notnull { }", () => Stencil.TypeParameters().MustBeNotNull("T1") },
        { "class A<T, {|T1:U|}> where T : new() { }", () => Stencil.TypeParameters().MustHaveParameterlessConstructor("T1") },
        { "ref struct A { } {|T1:struct|} B { }", () => Stencil.Types().MustBeRefStruct("T1") },
        { "ref {|T1:struct|} A { } struct B { }", () => Stencil.Types().MustNotBeRefStruct("T1") },
        { "file class A { } class {|T1:B|} { }", () => Stencil.Types().MustBeFileLocal("T1") },
        { "{|T1:file|} class A { } class B { }", () => Stencil.Types().MustNotBeFileLocal("T1") },
        { "class A { protected class B { } {|T1:public|} class C { } }", () => Stencil.Types().MustBeProtected("T1") },
    };

    [Theory]
    [MemberData(nameof(ModifierRules))]
    public Task Every_modifier_has_a_rule(string code, Func<RuleSource> rules) =>
        new TestProject(code).AssertDiagnosticsAsync(rules().ToAnalyzer());

    [Fact]
    public Task Overrides_can_be_selected() =>
        new TestProject("class A { public override string {|T1:ToString|}() => \"\"; public int Size() => 1; }")
            .AssertDiagnosticsAsync(Stencil.Methods().Overriding().MustBeNamed("^Size$", "T1").ToAnalyzer());
}
