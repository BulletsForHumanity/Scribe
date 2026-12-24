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
}
```

`[ScribeRules]` makes Scribe write `OrderRulesAnalyzer`, and `OrderRulesFixes` if the project references `BulletsForHumanity.Scribe.Fixes`.

1. **Start:** `Stencil.Types()`, `Methods()`, `Properties()`, `Fields()`, `Parameters()` and others. For code inside methods: `Calls()`, `Creations()`, `Reads()`, `Writes()`, `Throws()`, `Awaits()`, `Lambdas()`.
2. **Marker**, says which ones you mean and skips the rest silently: `WithAttribute`, `Implementing`, `DerivedFrom`, `Named`, `InNamespace`, `Matching`.
3. **Rule**, reports: `Must…` is an error, `Should…` a warning, `Could…` a suggestion.

- **Never put a requirement in a marker.** `OfKind(TypeKinds.Record)` skips a class that should have been a record. Use `MustBeRecord()`.
- **Name types by metadata name:** ``Shop.Handler`1`` for a generic type, `Shop.Outer+Inner` for a nested one. A misspelled name matches nothing and reports nothing, so test every rule with code that breaks it.
- `CalledA` changes only the word in messages. For your own text, pass it after the ID: `.MustBeSealed("SHOP001", "'{0}' is an order, so seal it")`.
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
            .MustHaveExactly(1, "SHOP010", Stencil.Methods().Named("^Handle(Async)?$"));

    public static readonly Relation Handles =
        Handler.RelatedTo(Command, via => via.BaseType("Shop.Handler`1").TypeArgument(0));

    public static readonly TypeShape HandledCommand =
        Command.MustHaveExactly(1, "SHOP011", Handles);
}
```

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
- Use `found.FileName` for the file and `found.Fqn` for the type's name in code.
- `WithAttribute` is the fastest marker.
- **Don't write these yourself:** `context.Implement(shape, ValueFeatures.All)` for parsing, formatting, comparison and JSON of a type that wraps a value, `context.FillMarkedMethods(…)` for registrations in a partial method, and `provider.OnlyWhen(context, condition)` for output that depends on a package or a project setting.

## Tests

With `BulletsForHumanity.Scribe.Testing`:

- `new TestProject("class {|SHOP001:Gear|} : IOrder;").AssertDiagnosticsAsync(new OrderRulesAnalyzer())`. The marks are where the rule must report, and the rest must be clean.
- `project.FixAsync(new OrderRulesFixes(), new OrderRulesAnalyzer())` returns the fixed project.
- `project.Generate(new OrderGenerator()).AssertCompiles()`, and `project.AssertCached(new OrderGenerator())` for every generator.

## Project

- Start with `dotnet new install BulletsForHumanity.Scribe.Templates`, then `dotnet new scribe -n Shop.Rules --prefix SHOP`. Add `--local` for rules that only the current solution uses.
- Keep `Microsoft.CodeAnalysis.CSharp` at 4.8.0. A newer one shuts out users with an older .NET SDK.
- `<ScribeRuleIds>SHOP9000</ScribeRuleIds>` shows built-in rules as `SHOP9005` instead of `SCRIBE005`.

## More

- [The Shape DSL](https://github.com/BulletsForHumanity/Scribe/blob/master/docs/dsl.md): every marker, rule and relation
- [Writing Generators](https://github.com/BulletsForHumanity/Scribe/blob/master/docs/writing-generators.md)
- [Gallery](https://github.com/BulletsForHumanity/Scribe/blob/master/docs/gallery.md): well-known generators and analyzers in a few lines
