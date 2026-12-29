using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Scribe.Testing;
using Xunit;

namespace Scribe.Tests.Output;

public class ValueRulesTests
{
    private const string Declarations = """
        #nullable enable
        using System;
        class ThingAttribute : Attribute;
        class InvariantAttribute : Attribute;
        class RangeAttribute(int min, int max) : Attribute { public int Min => min; public int Max => max; }
        class MinAttribute(double limit) : Attribute { public double Limit => limit; }
        class MaxAttribute(double limit) : Attribute { public double Limit => limit; public bool IsExclusive { get; set; } }
        class AllowDefaultAttribute : Attribute;
        enum Color { None, Red }
        [Thing] readonly partial record struct Code(string Value) { public Code Next() => new(Value + "1"); public static Code Of(string text) => new(text); public string Text() => Value; public void Print() { } }
        [Thing, AllowDefault] readonly partial record struct Note(string Value);
        [Thing] readonly partial record struct Flag(bool Value);
        [Thing] readonly partial record struct Tint(Color Value);
        [Thing] readonly partial record struct Percent([Range(0, 100)] int Value);
        [Thing] readonly partial record struct Part([Range(0, 100)] int Value) { public Part(string text) : this(int.Parse(text)) { } }
        [Thing] readonly partial record struct Pair2([Range(0, 100)] int Value, int Other) { public Pair2(int value) : this(value, 1) { } }
        [Thing] readonly partial record struct Grade([Range(1, 6)] int Value);
        [Thing, Min(1)] readonly partial record struct Page(int Value);
        [Thing, Min(-1), Max(0)] readonly partial record struct Floor(int Value);
        [Thing, Max(0, IsExclusive = true)] readonly partial record struct Depth(double Value);
        [Thing] sealed partial record Name(string Value) { public Name Longer() => new(Value + "x"); }
        readonly record struct Other(int Value) { public Other Next() => new(Value + 1); }

        """;

    [Theory]
    [InlineData("Code M() => {|SCRIBE407:default|};")]
    [InlineData("Code M() => {|SCRIBE407:default(Code)|};")]
    [InlineData("Code M() => new {|SCRIBE407:Code|}();")]
    [InlineData("Code M() => {|SCRIBE407:new|}();")]
    [InlineData("Grade M() => {|SCRIBE407:default|};")]
    [InlineData("Page M() => {|SCRIBE407:default|};")]
    [InlineData("Depth M() => {|SCRIBE407:default|};")]
    [InlineData("Floor M() => default;")]
    [InlineData("Pair2 M() => {|SCRIBE407:default|};")]
    [InlineData("Note M() => default; Flag F() => default; Tint T() => new(); Percent P() => default; Part Q() => default; Other O() => default; Name? N() => default; Code? C() => default;")]
    [InlineData("bool M(Code code) => code == default || code.Equals(default) || default != code;")]
    [InlineData("bool M(out Code code) { code = default; return false; }")]
    [InlineData("void M(Code code) { code.{|SCRIBE409:Next|}(); _ = code.Next(); var next = code.Next(); code.Text(); code.Print(); Code.Of(\"a\"); }")]
    [InlineData("void M(Name? name) { name?.{|SCRIBE409:Longer|}(); Action a = () => name!.{|SCRIBE409:Longer|}(); Func<Name> f = () => name!.Longer(); }")]
    [InlineData("void M(Other other) { other.Next(); }")]
    public Task Uses_that_generated_code_cannot_prevent_are_reported(string member) =>
        new TestProject(Declarations + "class Test { " + member + " }").AssertDiagnosticsAsync(s_rules.ToAnalyzer());

    [Fact]
    public Task With_is_reported_where_it_skips_an_invariant() =>
        new TestProject(Declarations + """
            [Thing] readonly partial record struct Span(int From, int To)
            {
                [Invariant] string? Ends() => To < From ? "Ends too early." : null;
                public Span Bad(int to) => {|SCRIBE408:this with { To = to }|};
                public Span Same() => this with { };
                public Span Good(int to) => new(From, to);
            }
            [Thing] readonly partial record struct Pair(int A, int B) { public Pair Fine(int b) => this with { B = b }; }
            """).AssertDiagnosticsAsync(s_rules.ToAnalyzer());

    // The rule in docs/writing-generators.md.
    [Fact]
    public Task A_json_context_in_the_same_project_can_be_reported() =>
        new TestProject(Declarations + """
            [System.Text.Json.Serialization.JsonSerializable(typeof({|SHOP1001:Code|})), System.Text.Json.Serialization.JsonSerializable(typeof(Other))]
            partial class Context { Type M() => typeof(Code); }
            """).AssertDiagnosticsAsync(Stencil.TypeOfs().Of(Stencil.Types().WithAttribute("ThingAttribute"))
            .Matching(static use =>
                use.Syntax.FirstAncestorOrSelf<AttributeSyntax>()?.Name.ToString().EndsWith("JsonSerializable", StringComparison.Ordinal) == true
                && SymbolEqualityComparer.Default.Equals(use.TypeOperand.ContainingAssembly, use.SemanticModel!.Compilation.Assembly))
            .ShouldNotExist("SHOP1001", "Pass the converter of '{0}' to this context, which can't see it").ToAnalyzer());

    private static readonly ShapeSet s_rules =
        new ValueChecks { Invariant = "InvariantAttribute", AllowDefault = "AllowDefaultAttribute", Range = "RangeAttribute", Min = "MinAttribute", Max = "MaxAttribute" }
            .RulesFor(Stencil.Types().WithAttribute("ThingAttribute"));
}
