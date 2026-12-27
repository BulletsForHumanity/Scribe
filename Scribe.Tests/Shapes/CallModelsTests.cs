using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;
using Scribe.Testing;
using Shouldly;

namespace Scribe.Tests.Shapes;

/// <summary>Calls as the input of a generator.</summary>
public sealed class CallModelsTests
{
    private const string Contracts = """
        using System;
        using Shop;
        namespace Shop
        {
            class Router { public Router Map(string path, Delegate handler) => this; public void Skip(string path) { } }
            static class Extensions { public static Router MapAll(this Router router, string path) => router; }
        }

        """;

    private static readonly CallShape s_map = Stencil.Calls().On("Shop.Router").Named("^Map");

    [Theory]
    [InlineData("class C { void M(Router r) { r.Map(\"a\", () => 1).Map(\"b\", M); r.Skip(\"c\"); } }", "M:a", "M:b")]
    [InlineData("class C { void M(Router? r) { r?.Map(\"a\", () => 1); r!.MapAll(\"b\"); Extensions.MapAll(r, \"c\"); } }", "M:a", "M:b", "M:c")]
    [InlineData("class C { object _a = new Router().Map(\"a\", () => 1); object B => new Router().Map(\"b\", () => 1); }", "_a:a", "get_B:b")]
    [InlineData("class C { void M(Router? r) { (r!.Map(\"a\", M)!).MapAll(\"b\")?.Map(\"c\", () => r.MapAll(\"d\").MapAll(\"e\")).ToString()!.Trim(); } }", "M:a", "M:b", "M:c", "M:d", "M:e")]
    [InlineData("class C { void M(Router r) { (r = r.Map(\"a\", M)).MapAll(\"b\"); (r.Map(\"c\", M) ?? r).MapAll(\"d\"); } }", "M:a", "M:b", "M:c", "M:d")]
    [InlineData("class C { void M(Router? r) { (r?.Map(\"a\", M) ?? r!.MapAll(\"b\"))?.Map(\"c\", M); (r == null ? r!.MapAll(\"d\") : r.MapAll(\"e\")).Map(\"f\", M); } }", "M:a", "M:b", "M:c", "M:d", "M:e", "M:f")]
    [InlineData("class C { void M(Router? r) { ((r ??= r!.MapAll(\"a\"))?.MapAll(\"b\") as Router)!.MapAll(\"c\"); r = r.MapAll(\"d\"); } }", "M:a", "M:b", "M:c", "M:d")]
    [InlineData("class C { void M(Router r) => (r.ToString() switch { \"x\" => r.Map(\"a\", M), _ => r.MapAll(\"b\") }).MapAll(\"c\"); }", "M:a", "M:b", "M:c")]
    [InlineData("class C { object A { get; } = new Router().Map(\"a\", () => 1); }", "A:a")]
    [InlineData("class C { void M(Router r) { Action a = () => { L(); void L() => r.Map(\"a\", () => 1); }; } }", "M:a")]
    [InlineData("class C { void M(Other o) => o.Map(\"a\"); } class Other { public void Map(string path) { } }")]
    [InlineData("partial class C { void M(Router r) => r.Map(\"a\", () => 1); } partial class C { void N(Router r) => r.Map(\"a\", () => 1); }", "M:a", "N:a")]
    public void Every_matching_call_has_a_model(string code, params string[] expected) =>
        Models(s_map, code).ShouldBe(expected);

    [Fact]
    public void Calling_a_delegate_is_a_call_of_invoke() =>
        Models(Stencil.Calls().Named("^Invoke$"), "class C { void M(Action<string> save) { save(\"a\"); save.Invoke(\"b\"); } }")
            .ShouldBe(["M:a", "M:b"]);

    [Fact]
    public void The_place_counts() =>
        Models(
                s_map.Inside(Stencil.Types().Named("^Api$")).Matching(static call => call.Arguments.Length == 2),
                "class Api { void M(Router r) { r.Map(\"a\", () => 1); r.Map(\"b\", null!); r.MapAll(\"c\"); } } class C { void N(Router r) => r.Map(\"d\", () => 1); }")
            .ShouldBe(["M:a", "M:b", "M:c"]);

    [Fact]
    public async Task The_analyzer_and_the_generator_find_the_same_calls()
    {
        const string code = """
            class C : Router
            {
                C() { Map("a", () => 1); base.Map("b", () => 1); }
                void M(Router? r) { r?.Map("c", () => 1)?.Map("d", () => r.MapAll("e")); Func<string, Delegate, Router> f = r!.Map; f("f", M); }
            }
            """;

        var reported = await new TestProject(Contracts + code).AnalyzeAsync(s_map.MustNotExist().ToAnalyzer());

        reported.Length.ShouldBe(5);
        Models(s_map, code).ShouldBe([".ctor:a", ".ctor:b", "M:c", "M:d", "M:e"], ignoreOrder: true);
    }

    [Fact]
    public void The_list_has_every_model_once() =>
        Collected(new CallGenerator(s_map, collected: true), "class C { void M(Router r) => r.Map(\"b\", () => 1).Map(\"a\", () => 1).Map(\"b\", () => 1); }")
            .ShouldBe(["M:b", "M:a"]);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_output_is_cached(bool collected)
    {
        var project = new TestProject(Contracts + "class C { void M(Router r) => r.Map(\"a\", () => 1).MapAll(\"b\"); }");

        project.AssertCached(new CallGenerator(s_map, collected), CallGenerator.Step);
        project.AssertCachedWhenMoved(new CallGenerator(s_map, collected), CallGenerator.Step);
    }

    private static string[] Models(CallShape calls, string code) => Collected(new CallGenerator(calls, collected: false), code);

    private static string[] Collected(CallGenerator generator, string code) =>
        [.. new TestProject(Contracts + code).Generate(generator).Result.GeneratedTrees.SelectMany(static tree => tree.ToString()[3..].Split('|'))];

    private sealed class CallGenerator(CallShape calls, bool collected) : IIncrementalGenerator
    {
        public const string Step = "Calls";

        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            var models = calls.Select(static found => $"{found.Container.Name}:{Path(found.Call)}");
            var all = collected
                ? models.ToCollectedProvider(context)
                : models.ToProvider(context).Collect().Select(static (list, _) => EquatableArray.From(list));
            context.RegisterSourceOutput(all.WithTrackingName(Step), static (output, list) =>
            {
                if (list.Count > 0)
                {
                    output.AddSource("Calls.g.cs", "// " + string.Join("|", list));
                }
            });
        }

        private static object? Path(IInvocationOperation call) =>
            call.Arguments.Select(static argument => argument.Value.ConstantValue).First(static value => value.HasValue).Value;
    }
}
