using System.Diagnostics;
using System.Globalization;
using Microsoft.CodeAnalysis.CSharp;
using Scribe.Testing;
using Shouldly;
using Xunit;

namespace Scribe.Tests.Shapes;

/// <summary>Rules about calls and <c>new</c>.</summary>
public class UsageShapeTests
{
    private const string Contracts = """
        using System;
        using Shop;
        namespace Shop
        {
            interface IStore { void Append(object e); void Load(); }
            class Store : IStore { public void Append(object e) { } public void Load() { } }
            static class Extensions { public static void AppendAll(this IStore store) { } }
            interface ICommand { }
            interface IEvent { }
            abstract class Handler<T> { }
            [AttributeUsage(AttributeTargets.All, AllowMultiple = true)] class RaisesAttribute<T> : Attribute { }
            class Added : IEvent { }
            class Gone : IEvent { }
        }

        """;

    private static readonly TypeShape s_command = Stencil.Types().Implementing("Shop.ICommand").CalledA("command");
    private static readonly TypeShape s_event = Stencil.Types().Implementing("Shop.IEvent").CalledA("event");
    private static readonly TypeShape s_handler = Stencil.Types().DerivedFrom("Shop.Handler`1").CalledA("handler");
    private static readonly CallShape s_append = Stencil.Calls().On("Shop.IStore").Named("^Append");

    [Fact]
    public Task Only_members_that_the_named_type_has_count() =>
        Check(
            new ShapeSet(
                Stencil.Calls().On("System.IDisposable").MustNotExist("T1"),
                Stencil.Calls().On("Base").MustNotExist("T2")),
            """
            class Base { public virtual void Run() { } public void Stay() { } }
            class Special : Base { public override void Run() { } public void Extra() { } }
            class Resource : IDisposable { public virtual void Dispose() { } public void Reset() { } }
            class Better : Resource { public override void Dispose() { } }
            interface ILease : IDisposable { void Extend(); }
            class C
            {
                void M(Special s, Better b, ILease l)
                {
                    s.{|T2:Run|}(); s.{|T2:Stay|}(); s.Extra();
                    b.{|T1:Dispose|}(); b.Reset();
                    l.{|T1:Dispose|}(); l.Extend();
                }
            }
            """);

    [Fact]
    public Task Calls_can_be_forbidden() =>
        Check(
            s_append.MustNotExist("T1"),
            """
            class A
            {
                void M(IStore i, Store s)
                {
                    i.{|T1:Append|}(1); s.{|T1:Append|}(2); s?.{|T1:Append|}(3); i.{|T1:AppendAll|}();
                    i.Load(); Append(4); Action a = () => i.{|T1:Append|}(5);
                }
                void Append(int x) { }
            }
            """);

    [Fact]
    public Task Calls_can_be_on_every_type_of_a_shape() =>
        Check(
            Stencil.Calls().On(Stencil.Types().Implementing("System.IDisposable")).MustNotExist("T1"),
            """
            class Resource : IDisposable { public void Dispose() { } public void Reset() { } public static Resource Create() => new(); }
            class C { void M(Resource r, object o) { r.{|T1:Reset|}(); r.{|T1:Dispose|}(); Resource.{|T1:Create|}(); o.ToString(); } }
            """);

    [Fact]
    public Task Calls_can_be_on_one_of_several_types() =>
        Check(
            Stencil.Calls().On("Shop.IStore", "Shop.ICache").Named("^(Load|Clear)$").MustNotExist("T1"),
            """
            namespace Shop { interface ICache { void Clear(); } }
            class A { void M(IStore i, ICache c) { i.{|T1:Load|}(); c.{|T1:Clear|}(); Clear(); } void Clear() { } }
            """);

    [Fact]
    public Task Calls_can_have_an_ignored_result() =>
        Check(
            Stencil.Calls().Named("^Next$").Ignored().MustNotExist("T1"),
            """
            class A
            {
                int Next() => 1; void Next(int x) { }
                void M(A? a) { {|T1:Next|}(); a?.{|T1:Next|}(); Next(1); _ = Next(); Next(Next()); Action b = () => {|T1:Next|}(); }
                int N() => Next();
                void O() => {|T1:Next|}();
            }
            """);

    [Fact]
    public Task Awaiting_a_call_does_not_use_its_result() =>
        Check(
            Stencil.Calls().On("Shop.Api").Ignored().MustNotExist("T1"),
            """
            namespace Shop
            {
                class Api
                {
                    public Api Next => this; public bool Save() => true;
                    public System.Threading.Tasks.Task<bool> SaveAsync() => null!; public System.Threading.Tasks.Task RunAsync() => null!;
                }
            }
            class A
            {
                async System.Threading.Tasks.Task M(Shop.Api a)
                {
                    await a.{|T1:SaveAsync|}();
                    await a.{|T1:SaveAsync|}().ConfigureAwait(false);
                    a.{|T1:SaveAsync|}();
                    a.{|T1:SaveAsync|}().ConfigureAwait(false);
                    a?.Next?.{|T1:Save|}();
                    await a!.RunAsync();
                    await a.RunAsync().ConfigureAwait(false);
                    _ = await a.SaveAsync();
                    if (await a.SaveAsync().ConfigureAwait(false)) { }
                    a.Next.Save().ToString();
                }
            }
            """);

    [Fact]
    public Task Defaults_can_be_forbidden() =>
        Check(
            Stencil.Defaults().Of("Shop.Money").MustNotExist("T1"),
            """
            namespace Shop { struct Money { public int Value; } struct Price { public Price() { } } }
            class A
            {
                Shop.Money _a = {|T1:default|}, _b = {|T1:default(Shop.Money)|}, _c = new {|T1:Shop.Money|}(), _d = new() { Value = 1 };
                Shop.Price _e = default, _f = new();
                bool M(out Shop.Money money) { money = default; return money.Equals(default(Shop.Money)); }
                void N(Shop.Money x = {|T1:default|}) { }
            }
            """);

    [Fact]
    public Task With_can_be_forbidden() =>
        Check(
            Stencil.Withs().Of("Shop.Money").MustNotExist("T1"),
            """
            namespace Shop { record Money(int Value); record Other(int Value); }
            class A { object M(Shop.Money a, Shop.Other b) => ({|T1:a with { Value = 1 }|}, b with { Value = 2 }); }
            """);

    [Theory]
    [InlineData("void M(Store s) => s.Append(1);", "Append on Store")]
    [InlineData("void M(IStore s) => s.AppendAll();", "AppendAll on IStore")]
    [InlineData("void M() => Extensions.AppendAll(null);", "AppendAll on IStore")]
    public async Task Messages_can_name_what_it_is_called_on(string code, string expected)
    {
        var project = new TestProject(Contracts + "class A { " + code + " }");

        string[] messages =
        [
            .. await MessagesAsync(s_append.MustNotExist("T1", "{0} on {1}")),
            .. await MessagesAsync(s_append.MustBeInside(s_handler, "T1", "{0} on {2}")),
            .. await MessagesAsync(s_append.Check(static (_, _) => false, "T1", "Title", "{0} on {2}")),
        ];

        messages.ShouldBe([expected, expected, expected]);

        async Task<IEnumerable<string>> MessagesAsync(CallShape rules) =>
            (await project.AnalyzeAsync(rules.ToAnalyzer())).Select(static found => found.GetMessage(CultureInfo.InvariantCulture));
    }

    [Fact]
    public Task Code_has_its_place() =>
        Check(
            s_append.MustBeInside(s_handler, "T1"),
            """
            class H : Handler<int> { void M(IStore s) => s.Append(1); class Inner { void M(IStore s) => s.Append(1); } }
            class A { void M(IStore s) => s.{|T1:Append|}(1); }
            """);

    [Fact]
    public Task Places_choose_what_to_look_at() =>
        Check(
            new ShapeSet(
                Stencil.Creations().Of(s_event).Inside(s_handler).MustNotExist("T1"),
                Stencil.Creations().Of(s_event).NotInside(s_handler, Stencil.Methods().Named("^Test")).MustNotExist("T2")),
            """
            class H : Handler<int> { object M() => new {|T1:Added|}(); }
            class A { Added _added = {|T2:new|}(); object M() => new {|T2:Gone|}(); object TestM() => new Gone(); object N() => new A(); }
            """);

    [Fact]
    public Task What_is_created_has_to_be_declared()
    {
        var handles = s_handler.RelatedTo(s_command, via => via.BaseType("Shop.Handler`1").TypeArgument(0));
        var raises = s_command.RelatedTo(s_event, via => via.Attribute("Shop.RaisesAttribute`1").TypeArgument(0));

        return Check(
            Stencil.Creations().Of(s_event).MustBeDeclaredThrough([handles, raises], "T1"),
            """
            [Raises<Added>] class Add : ICommand { }
            class AddHandler : Handler<Add> { object M() => new Added(); object N() => new {|T1:Gone|}(); }
            class Outside { object M() => new Gone(); }
            """);
    }

    [Fact]
    public Task A_method_shape_chooses_calls() =>
        Check(
            Stencil.Calls().Of(Stencil.Methods().Static().WithAttribute<ObsoleteAttribute>()).MustNotExist("T1"),
            "class A { [Obsolete] static void Old<T>() { } static void New() { } void M() { {|T1:Old<int>|}(); New(); } }");

    [Fact]
    public Task Your_own_rule_gets_the_operation() =>
        Check(
            Stencil.Calls().Matching(call => call.Arguments.Length == 1)
                .Check((call, member) => member.Name == "Fine", "T1", "Title", "{0} in {1}"),
            "class A { void One(int a) { } void Fine() => One(1); void Other() => {|T1:One|}(1); }");

    [Fact]
    public Task Properties_and_fields_are_read() =>
        Check(
            new ShapeSet(
                Stencil.Reads().On("System.DateTime").Named("^(Utc)?Now$").MustNotExist("T1"),
                Stencil.Reads().On("Counter").MustNotExist("T2")),
            """
            class Counter { public int Count { get; set; } public int Field; }
            class A
            {
                DateTime M() => DateTime.{|T1:Now|};
                string Name => nameof(DateTime.Now);
                void N(Counter c, Counter? d)
                {
                    c.Count = 1; c.{|T2:Count|} += 1; c.{|T2:Field|}++; (c.Count, c.Field) = (1, 2);
                    int x = c.{|T2:Count|}; x = d?.{|T2:Count|} ?? 0; Out(out c.Field); Ref(ref c.{|T2:Field|});
                    if (c is { {|T2:Count|}: 1 }) { }
                    _ = new Counter { Count = 1 };
                }
                void Out(out int x) => x = 1;
                void Ref(ref int x) { }
            }
            """);

    [Fact]
    public Task Properties_and_fields_are_written()
    {
        var counter = Stencil.Types().Named("^Counter$");
        return Check(
            new ShapeSet(
                Stencil.Writes().Of(Stencil.Properties().DeclaredIn(counter)).MustBeInside(counter, "T1"),
                Stencil.Writes().Of(Stencil.Fields().DeclaredIn(counter)).MustBeInside(counter, "T2")),
            """
            class Counter { public int Count { get; set; } public int Field; void M() { Count = 1; Field = 1; } }
            class A
            {
                void N(Counter c)
                {
                    c.{|T1:Count|} = 1; c.{|T1:Count|} += 1; c.{|T2:Field|}++; (c.{|T1:Count|}, c.{|T2:Field|}) = (1, 2);
                    int x = c.Count; Out(out c.{|T2:Field|}); Ref(ref c.{|T2:Field|});
                    _ = new Counter { {|T1:Count|} = 1 };
                }
                void Out(out int x) => x = 1;
                void Ref(ref int x) { }
            }
            """);
    }

    [Fact]
    public Task Methods_are_passed_on() =>
        Check(
            Stencil.MethodReferences().On("Shop.IStore").MustNotExist("T1"),
            "class A { void M(Store s) { Action a = s.{|T1:Load|}; s.Load(); a = N; } void N() { } }");

    [Fact]
    public Task Exceptions_are_thrown() =>
        Check(
            new ShapeSet(
                Stencil.Throws().Of("System.Exception").MustNotExist("T1"),
                Stencil.Throws().Of(Stencil.Types().DerivedFrom("System.ArgumentException")).MustNotExist("T2")),
            """
            class A
            {
                void M(object? o)
                {
                    try { throw {|T1:new Exception()|}; } catch { throw; }
                }
                object N(object? o) => o ?? throw {|T2:new ArgumentNullException()|};
                void O() => throw new InvalidOperationException();
            }
            """);

    [Fact]
    public Task Types_are_named_in_typeof() =>
        Check(
            new ShapeSet(
                Stencil.TypeOfs().Of(s_event).MustNotExist("T1"),
                Stencil.TypeOfs().Of("Shop.Handler`1").MustNotExist("T2")),
            "class A { Type _a = typeof({|T1:Added|}), _b = typeof({|T2:Handler<>|}), _c = typeof({|T2:Handler<int>|}), _d = typeof(int[]); }");

    [Fact]
    public async Task Code_waits()
    {
        var rules = Stencil.Awaits().Inside(Stencil.Methods().Named("^M$")).MustNotExist();
        const string code = """
            using System; using System.Collections.Generic; using System.Threading.Tasks;
            class A
            {
                async Task M(IAsyncEnumerable<int> many, IAsyncDisposable one)
                {
                    {|SCRIBE401:await|} Run();
                    {|SCRIBE401:await|} foreach (var x in many) { }
                    {|SCRIBE401:await|} using (one) { }
                    {|SCRIBE401:await|} using var y = one;
                    foreach (var z in new int[0]) { }
                }
                async Task Run() => await Task.Yield();
            }
            """;

        await new TestProject(code).AssertDiagnosticsAsync(rules.ToAnalyzer());
        (await new TestProject("class A { async System.Threading.Tasks.Task M() => await M(); }").AnalyzeAsync(rules.ToAnalyzer()))
            .Single().GetMessage(CultureInfo.InvariantCulture).ShouldBe("'M' must not be awaited here");
    }

    [Fact]
    public Task Lambdas_and_local_functions_have_rules_too() =>
        Check(
            new ShapeSet(
                Stencil.Lambdas().PassedTo(Stencil.Calls().Named("^Fast$")).MustBeStatic("T1"),
                Stencil.Lambdas().Async().ReturningVoid().MustNotExist("T2"),
                Stencil.LocalFunctions().Named("^Local").MustBeStatic("T3"),
                Stencil.LocalFunctions().MustNotBeAsync("T4")),
            """
            class A
            {
                void Fast(Action a) { }
                void Slow(Func<System.Threading.Tasks.Task> a) { }
                void M()
                {
                    Fast({|T1:() =>|} { }); Fast(static () => { }); Fast({|T1:delegate|} { });
                    Fast({|T2:static async () =>|} await System.Threading.Tasks.Task.Yield());
                    Slow(async () => await System.Threading.Tasks.Task.Yield());
                    void {|T3:Local|}() { }
                    static void Local2() { }
                    async void {|T4:Other|}() => await System.Threading.Tasks.Task.Yield();
                }
            }
            """);

    [Fact]
    public async Task Messages_say_what_and_where()
    {
        var project = new TestProject(Contracts + "class A { object M(IStore s) { s.Append(1); return new Added(); } }");
        var rules = new ShapeSet(
            s_append.MustBeInside(s_handler),
            Stencil.Creations().Of(s_event).ShouldNotExist());

        (await project.AnalyzeAsync(rules.ToAnalyzer()))
            .Select(diagnostic => diagnostic.GetMessage(CultureInfo.InvariantCulture))
            .ShouldBe(["'Append' must only be called in a handler", "'Added' should not be created here"], ignoreOrder: true);
    }

    [Theory]
    [InlineData("new {|T1:Added|}();")]
    [InlineData("if (yes) { new {|T2:Added|}(); }")]
    [InlineData("if (yes) { } else { new {|T2:Added|}(); }")]
    [InlineData("if (new {|T1:Added|}() is null) { }")]
    [InlineData("if (yes) { new {|T1:Added|}(); } new {|T1:Added|}();")]
    [InlineData("if (yes) { new {|T1:Added|}(); } else { new {|T1:Added|}(); }")]
    [InlineData("if (yes) { new {|T2:Added|}(); } else if (other is null) { new {|T2:Added|}(); }")]
    [InlineData("if (yes) { new {|T1:Added|}(); } else { throw new System.Exception(); }")]
    [InlineData("if (yes) { new {|T1:Added|}(); } else { if (other is null) { new {|T1:Added|}(); } else { new {|T1:Added|}(); } }")]
    [InlineData("switch (yes) { case true: new {|T1:Added|}(); break; default: new {|T1:Added|}(); break; }")]
    [InlineData("switch (yes) { case true: new {|T1:Added|}(); break; default: throw new System.Exception(); }")]
    [InlineData("_ = yes switch { true => new {|T1:Added|}(), false => new {|T1:Added|}() };")]
    [InlineData("_ = yes switch { true => new {|T1:Added|}(), _ => throw new System.Exception() };")]
    [InlineData("_ = yes ? new {|T1:Added|}() : new {|T1:Added|}();")]
    [InlineData("_ = yes ? new {|T1:Added|}() : throw new System.Exception();")]
    [InlineData("Add(); void Add() { new {|T1:Added|}(); }")]
    [InlineData("if (yes) { Add(); } void Add() { new {|T2:Added|}(); }")]
    [InlineData("if (yes) { Add(); } else { Add(); } void Add() { new {|T1:Added|}(); }")]
    [InlineData("Add(); void Add() { if (yes) { new {|T2:Added|}(); Add(); } }")]
    [InlineData("void Add() { new {|T2:Added|}(); }")]
    [InlineData("Run(Add); void Add() { new {|T1:Added|}(); } void Run(System.Action run) { }")]
    [InlineData("System.Action add = Add; void Add() { new {|T1:Added|}(); }")]
    [InlineData("if (yes) { System.Action add = Add; } void Add() { new {|T2:Added|}(); }")]
    [InlineData("switch (yes) { case true: new {|T1:Added|}(); break; case false: new {|T1:Added|}(); break; }")]
    [InlineData("bool? maybe = yes; switch (maybe) { case true: new {|T2:Added|}(); break; case false: new {|T2:Added|}(); break; }")]
    [InlineData("switch (yes) { case true: goto default; default: new {|T1:Added|}(); break; }")]
    [InlineData("switch (yes) { case true: goto case false; case false: goto case true; default: new {|T1:Added|}(); break; }")]
    [InlineData("if (yes) { new {|T1:Added|}(); } else { if (other is null) { throw new System.Exception(); } else { throw new System.Exception(); } }")]
    [InlineData("System.Action add = () => new {|T1:Added|}();")]
    [InlineData("if (yes) { new {|T2:Added|}(); } new {|T1:Gone|}();")]
    [InlineData("switch (yes) { case true: new {|T2:Added|}(); break; }")]
    [InlineData("_ = yes switch { true => new {|T2:Added|}(), _ => null };")]
    [InlineData("_ = new {|T1:Added|}() switch { null => 1, _ => 2 };")]
    [InlineData("_ = yes ? new {|T2:Added|}() : null;")]
    [InlineData("other = other ?? new {|T2:Added|}();")]
    [InlineData("other ??= new {|T2:Added|}();")]
    [InlineData("_ = yes && new {|T2:Added|}() != null;")]
    [InlineData("_ = other?.Equals(new {|T2:Added|}());")]
    [InlineData("try { new {|T1:Gone|}(); } catch { new {|T2:Added|}(); }")]
    [InlineData("while (yes) { new {|T1:Added|}(); }")]
    [InlineData("if (yes) { return; } new {|T2:Added|}();")]
    [InlineData("if (yes) { new {|T1:Added|}(); return; } new {|T1:Added|}();")]
    [InlineData("if (yes) { throw new System.Exception(); } new {|T1:Added|}();")]
    [InlineData("new {|T1:Added|}(); if (yes) { return; }")]
    [InlineData("if (yes) { { return; } } else { } new {|T2:Added|}();")]
    [InlineData("switch (yes) { case true: return; } new {|T2:Added|}();")]
    [InlineData("switch (yes) { case true: return; default: break; } new {|T2:Added|}();")]
    [InlineData("while (yes) { if (other is null) { break; } new {|T2:Added|}(); }")]
    [InlineData("foreach (var c in \"ab\") { if (yes) { continue; } new {|T2:Added|}(); }")]
    [InlineData("while (yes) { while (yes) { break; } new {|T1:Added|}(); }")]
    [InlineData("while (true) { if (yes) { new {|T1:Added|}(); return; } }")]
    [InlineData("for (;;) { if (yes) { new {|T1:Added|}(); break; } }")]
    [InlineData("while (true) { if (yes) { break; } new {|T2:Added|}(); }")]
    [InlineData("do { if (yes) { continue; } new {|T2:Added|}(); } while (yes);")]
    [InlineData("if (yes) { goto end; } new {|T2:Added|}(); end: return;")]
    [InlineData("if (yes) { goto end; } return; end: new {|T2:Added|}();")]
    [InlineData("if (yes) { goto end; } end: new {|T1:Added|}();")]
    [InlineData("try { if (yes) { return; } } finally { new {|T1:Added|}(); }")]
    [InlineData("try { if (yes) { return; } new {|T2:Added|}(); } finally { }")]
    [InlineData("try { if (yes) { return; } } finally { } new {|T2:Added|}();")]
    [InlineData("try { new {|T1:Added|}(); } catch { return; }")]
    [InlineData("try { G(); } catch { return; } new {|T2:Added|}(); void G() { }")]
    [InlineData("try { G(); } catch { return; } finally { } new {|T2:Added|}(); void G() { }")]
    [InlineData("while (yes) { try { G(); } catch { continue; } new {|T2:Added|}(); } void G() { }")]
    [InlineData("try { G(); } catch { throw; } new {|T1:Added|}(); void G() { }")]
    [InlineData("try { G(); } catch { G(); } new {|T1:Added|}(); void G() { }")]
    [InlineData("switch (yes) { default: F(); break; void F() => new {|T1:Added|}(); }")]
    [InlineData("System.Action add = () => { if (yes) { return; } new {|T2:Added|}(); };")]
    [InlineData("System.Action add = () => { return; }; new {|T1:Added|}();")]
    [InlineData("Add(); void Add() { if (yes) { return; } new {|T2:Added|}(); }")]
    [InlineData("Check(); new {|T1:Added|}(); void Check() { if (yes) { return; } }")]
    [InlineData("Fail(); new {|T1:Added|}(); void Fail() { if (yes) { throw new System.Exception(); } }")]
    [InlineData("Add(yes); void Add(bool again) { new {|T1:Added|}(); if (again) { Add(false); } }")]
    [InlineData("switch (yes) { case true: goto case false; case false: new {|T1:Added|}(); break; }")]
    [InlineData("switch (yes) { case false: new {|T1:Added|}(); break; case true: goto case false; }")]
    [InlineData("if (yes) { new {|T2:Added|}(); throw new System.Exception(); } throw new System.Exception();")]
    public Task Always_and_sometimes_divide_what_a_method_does(string body) =>
        Check(
            new ShapeSet(
                Stencil.Creations().Of(s_event).Always().MustNotExist("T1"),
                Stencil.Creations().Of(s_event).Sometimes().MustNotExist("T2")),
            $$"""class C { void M(bool yes, object? other) { {{body}} } void N() { } }""");

    [Fact]
    public async Task Long_methods_are_walked_through_once()
    {
        var uses = string.Concat(Enumerable.Repeat("if (yes) { new Added(); } ", 3000));
        var chain = string.Concat(Enumerable.Range(0, 40).Select(static i => $$"""void F{{i}}() { if (yes) { F{{i + 1}}(); } else { F{{i + 1}}(); } } """));
        var project = new TestProject(Contracts + $$"""class C { void M(bool yes) { {{uses}} F0(); {{chain}} void F40() { new Added(); } } }""");
        var watch = Stopwatch.StartNew();

        (await project.AnalyzeAsync(Stencil.Creations().Of(s_event).Always().MustNotExist().ToAnalyzer())).Length.ShouldBe(3001);

        // Walking through it once for each use takes far longer, and following each call of each branch never ends.
        watch.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(20));
    }

    [Fact]
    public async Task Very_long_expressions_do_not_crash()
    {
        var sum = string.Join(" + ", Enumerable.Repeat("text", 5000));
        var project = new TestProject(Contracts + $$"""class C { string M(string text) { new Added(); return {{sum}}; } }""");

        (await project.AnalyzeAsync(Stencil.Creations().Of(s_event).Always().MustNotExist().ToAnalyzer())).Length.ShouldBe(1);
    }

    [Fact]
    public Task Sometimes_works_for_calls_and_reads() =>
        Check(
            new ShapeSet(
                s_append.Sometimes().MustNotExist("T1"),
                Stencil.Reads().On("System.DateTime").Sometimes().MustNotExist("T2")),
            """
            class C
            {
                void M(IStore s, bool yes) { s.Load(); if (yes) { s.{|T1:Append|}(DateTime.{|T2:Now|}); } }
                void N(IStore s, bool yes) { s.Append(DateTime.UtcNow); if (yes) { s.Append(DateTime.{|T2:Now|}); } }
            }
            """);

    [Fact]
    public async Task Members_of_extension_blocks_belong_to_what_they_extend()
    {
        Assert.SkipUnless(Enum.IsDefined(typeof(LanguageVersion), 1400), "Needs a compiler with C# 14");

        await Check(
            new ShapeSet(
                Stencil.Calls().On("Shop.IStore").Named("^Extra").MustNotExist("T1"),
                Stencil.Reads().On("Shop.IStore").Named("^Extra").MustNotExist("T2")),
            """
            static class More
            {
                extension(IStore store)
                {
                    public void ExtraCall() { }
                    public int ExtraSize => 1;
                    public static void ExtraStatic() { }
                }

                extension(string text) { public void ExtraText() { } }
            }

            class C
            {
                void M(IStore s, string text)
                {
                    s.{|T1:ExtraCall|}();
                    s?.{|T1:ExtraCall|}();
                    _ = s!.{|T2:ExtraSize|};
                    IStore.{|T1:ExtraStatic|}();
                    text.ExtraText();
                }
            }
            """);
    }

    [Fact]
    public async Task A_declaration_can_be_the_wrong_one()
    {
        var handles = s_handler.RelatedTo(s_command, via => via.BaseType("Shop.Handler`1").TypeArgument(0));
        var raises = s_command.RelatedTo(s_event, via => via.Attribute("Shop.RaisesAttribute`1").TypeArgument(0));
        var rule = Stencil.Creations().Of(s_event).Sometimes().ShouldNotBeDeclaredThrough([handles, raises], "T1", "{0}, {1}, {3}");
        const string source = """
            [Raises<Added>] class Add : ICommand { }
            class AddHandler : Handler<Add> { void M(bool yes) { if (yes) { new {|T1:Added|}(); new Gone(); } } }
            class Outside { void M(bool yes) { if (yes) { new Added(); } } }
            """;

        await Check(rule, source);

        (await new TestProject(Contracts + source).AnalyzeAsync(rule.ToAnalyzer()))
            .ShouldHaveSingleItem().GetMessage(CultureInfo.InvariantCulture).ShouldBe("Added, AddHandler, Add");
    }

    [Fact]
    public void Relations_have_to_connect()
    {
        var handles = s_handler.RelatedTo(s_command, via => via.BaseType("Shop.Handler`1").TypeArgument(0));

        Should.Throw<ArgumentException>(() => Stencil.Creations().MustBeDeclaredThrough([handles, handles]));
        Should.Throw<ArgumentException>(() => Stencil.Creations().MustBeDeclaredThrough([]));
    }

    private static Task Check(RuleSource rules, string source) =>
        new TestProject(Contracts + source).AssertDiagnosticsAsync(rules.ToAnalyzer());
}
