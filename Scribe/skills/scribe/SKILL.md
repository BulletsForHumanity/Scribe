---
name: scribe
description: Write C# analyzers, code fixes and source generators with the BulletsForHumanity.Scribe package. Use when a project references Scribe, or to enforce a code convention in a .NET solution with it.
---

# Write rules and generators with Scribe

One **shape** describes which code you mean and what must be true of it. It drives the analyzer, the code fixes and the generator. Don't write a `DiagnosticAnalyzer` or `CodeFixProvider` by hand unless a shape can't express the rule.

Everything is in the namespace `Scribe`.

## Rules

```csharp
[ScribeRules]
public static class OrderRules
{
    public static readonly TypeShape Order =
        Stencil.Types()
            .Implementing("Shop.IOrder")
            .Concrete()
            .MustBeSealed("SHOP001")
            .ShouldBePartial("SHOP002")
            .CalledA("order");

    public static readonly CallShape Output =
        Stencil.Calls().On("System.Console").MustNotExist("SHOP003", "Use the logger instead of the console");
}
```

`[ScribeRules]` makes Scribe write `OrderRulesAnalyzer`, and `OrderRulesFixes` if the project references `BulletsForHumanity.Scribe.Fixes`.

1. **Start:** `Stencil.Types()`, `Methods()`, `Properties()`, `Fields()`, `Parameters()` and others. For code inside methods: `Calls()`, `Creations()`, `Reads()`, `Writes()`, `Throws()`, `Awaits()`, `Lambdas()`. For every place that names a type: `TypeUses()`. For `[assembly: …]` attributes: `Assembly()`.
2. **Filter**, says which ones you mean and skips the rest silently: `WithAttribute`, `Implementing`, `DerivedFrom`, `InheritingFrom(shape)`, `Named`, `InNamespace`, `Matching`.
3. **Rule**, reports: `Must…` is an error, `Should…` a warning, `Could…` a suggestion.

- **Never put a requirement in a filter.** `OfKind(TypeKinds.Record)` skips a class that should have been a record. Use `MustBeRecord()`.
- **Name types by metadata name:** ``Shop.Handler`1`` for a generic type, `Shop.Outer+Inner` for a nested one. A misspelled name matches nothing and reports nothing, so test every rule with code that breaks it.
- `CalledA` changes only the word in messages. For your own text, pass it after the ID: `.MustBeSealed("SHOP001", "'{0}' is an order, so seal it")`.
- **The ID or your own diagnostic is always the last argument.**
- For anything without a built-in rule, use `Check`.

What a type contains, and how types belong together:

```csharp
[ScribeRules]
public static class CommandRules
{
    public static readonly TypeShape Command =
        Stencil.Types().Implementing("Shop.ICommand").Concrete();

    public static readonly TypeShape Handler =
        Stencil.Types().DerivedFrom("Shop.Handler`1").Concrete()
            .MustHaveExactly(1, Stencil.Methods().Named("^Handle(Async)?$"), "SHOP010");

    public static readonly Relation Handles =
        Handler.RelatedTo(Command, via => via.BaseType("Shop.Handler`1").TypeArgument(0));

    public static readonly TypeShape HandledCommand =
        Command.MustHaveExactly(1, Handles, "SHOP011");
}
```

Count with `MustHaveExactly`, `MustHaveAtLeast`, `MustHaveAtMost`, `MustHaveBetween` and `MustNotHave`. Several shapes are alternatives: `MustHaveExactly(1, Handle, HandleAsync, "SHOP010")`. `MustNotRepeat` on a relation allows each target once.

To find all subtypes of types with an attribute, use `Stencil.Types().RelatedTo(Marked, via => via.AnyBaseType())`. Its `ToProvider` gives a generator each subtype with its marked base.

`MustBeAccompaniedBy(Key, named: static type => type.Name + "Key", "SHOP012")` asks for another type in the same namespace, and its code fix creates it.

For layers and other architecture rules, `Domain.MustNotUse(Infrastructure, "SHOP013")` finds every place that names a type of the other shape or uses one of its members. The gallery has more rules of this kind.

For code inside methods, `Always()` and `Sometimes()` separate what an `if`, `switch`, early `return` or other branch can leave out from the rest.

If you do need an analyzer of your own, for example for cycles, let it find its types with `Command.FindIn(compilation)`, `Command.IsMatch(symbol, compilation)` and `Handles.TargetsOf(handler, compilation)`.

## Generators

```csharp
public sealed record OrderModel(string Name, string FileName);

[Generator]
public sealed class OrderGenerator : IIncrementalGenerator
{
    private static readonly Shape<OrderModel> s_orders =
        OrderRules.Order.Select<OrderModel>(static found => new OrderModel(found.Name, found.FileName));

    public void Initialize(IncrementalGeneratorInitializationContext context) =>
        context.RegisterSourceOutput(s_orders.ToProvider(context), static (output, order) =>
        {
            var quill = new Quill();
            using (quill.Block($"internal static class {order.Name}Factory"))
            {
                quill.Line($"public static global::System.@Func<string> Name => () => \"{order.Name}\";");
            }

            output.AddSource(order.FileName + ".g.cs", quill.Inscribe());
        });
}
```

- **The model holds only values:** strings, numbers, records and `EquatableArray`. Never a symbol, syntax node, location, `List` or array. Otherwise the generator runs again on every key press.
- **Quill:** write full type names with `@` before the type, as in `global::System.@Func<string>`. Quill shortens them and adds the using. Leave names from the user's code unmarked.
- **Generate for types that break a rule too.** Missing code causes errors that hide the real one. When you add to a user's type, use `MustBePartial` and call `s_orders.ReportMissingPartial(context)`: the compiler hides an analyzer's error about a missing `partial`.
- **Search referenced projects** with `IncludingReferences()` on the shape.
- Use `found.FileName` for the file and `found.Fqn` for the type's name in code.
- `WithAttribute` is the fastest filter.
- **Don't write these yourself:** `context.Implement(shape, ValueFeatures.All)` for parsing, formatting, comparison and JSON of a type that wraps a value (add `| ValueFeatures.WherePossible` when values such as enums can't do everything, and `new ValueChecks { Rule = "Shop.RuleAttribute" }` to check values in `new`, `with`, parsing and JSON, `RefuseMissingJson = true` so that a missing `bool` or enum isn't read as its default, with `checks.RulesFor(shape)` in a `[ScribeRules]` class to report `default` and ignored results), `context.FillMarkedMethods(…)` for registrations in a partial method, and `provider.OnlyWhen(context, condition)` for output that depends on a package or a project setting.

## Tests

With `BulletsForHumanity.Scribe.Testing`:

- `new TestProject("class {|SHOP001:Gear|} : IOrder;").AssertDiagnosticsAsync(new OrderRulesAnalyzer())`. The marks are where the rule must report, and the rest must be clean.
- `project.FixAsync(new OrderRulesFixes(), new OrderRulesAnalyzer())` returns the fixed project.
- `project.Generate(new OrderGenerator()).AssertCompiles()`, and `project.AssertCached(new OrderGenerator())` for every generator.
- The test kit names a type in your rules that doesn't exist in the test project. Check the spelling before you add the type.

## Project

- Start with `dotnet new install BulletsForHumanity.Scribe.Templates`, then `dotnet new scribe -n Shop.Rules --prefix SHOP`. Add `--local` for rules that only the current solution uses.
- Keep `Microsoft.CodeAnalysis.CSharp` at 4.8.0. A newer one shuts out users with an older .NET SDK.
- `<ScribeRuleIds>SHOP9000</ScribeRuleIds>` shows built-in rules as `SHOP9005` instead of `SCRIBE005`.

## When something goes wrong

- **`SCRIBE9xx` in your own build** is about your rules or generator: a model that breaks caching (901, 902), slow generated code (903), a reserved or invalid ID (905, 906), or a broken pattern, name or count (907). Fix it, because your users would only see that rules are missing.
- **CS8032 in a user's build:** the rules class failed to load, so none of its rules run. The library's own build normally stops first, with `SCRIBE908` and the reason.
- **CS8785 in a user's build:** the generator failed and wrote nothing. Two files with the same name are the usual cause, so use `found.FileName`.
- **A rule reports nothing:** check the metadata name first, then whether a filter skips the type.

## More

- [The Shape DSL](https://github.com/BulletsForHumanity/Scribe/blob/master/docs/dsl.md): every filter, rule and relation
- [Writing Generators](https://github.com/BulletsForHumanity/Scribe/blob/master/docs/writing-generators.md)
- [Gallery](https://github.com/BulletsForHumanity/Scribe/blob/master/docs/gallery.md): well-known generators and analyzers in a few lines
