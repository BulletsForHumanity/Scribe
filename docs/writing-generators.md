# Writing Generators with Quill

This guide covers how to write a Roslyn incremental source generator using Scribe's Quill builder and the recommended **Transform -> Register -> Render** architecture.

To find the types with a shape instead of a transform of your own, see [The Shape DSL](dsl.md#generating-code). The Render phase and everything after it are the same.

For project setup and .csproj configuration, see [Project Setup & Infrastructure](project-setup.md).
For the complete Quill API, see [Quill Feature Reference](quill-reference.md).

---

## The Three-Phase Pattern

Scribe encourages splitting every generator into three clean phases:

1. **Transform** — Extract an equatable record ("target") from the Roslyn semantic model
2. **Register** — Wire the syntax provider, transform, and output in `Initialize()`
3. **Render** — Use Quill to produce the final source string

This separation keeps the generator thin, the transform testable, and the renderer easy to iterate on.

---

## Phase 1: Transform

The transform extracts everything the renderer needs from Roslyn's semantic model into a plain record. The record must be equatable so Roslyn's incremental pipeline can cache unchanged types.

```csharp
internal sealed record WidgetTarget(
    string Name,
    string Namespace,
    string UnderlyingFqn,
    bool EmitCreateFactory,
    bool EmitParsable
);

private static WidgetTarget? TransformWidget(GeneratorSyntaxContext ctx, CancellationToken ct)
{
    var symbol = ctx.SemanticModel.GetDeclaredSymbol((RecordDeclarationSyntax)ctx.Node, ct);
    if (symbol is null || !symbol.AllInterfaces.Any(i => i.Name == "IWidget"))
        return null;

    var underlying = symbol.AllInterfaces
        .First(i => i.Name == "IWidget")
        .TypeArguments[0];

    var hasUserCreate = symbol.GetMembers("Create")
        .OfType<IMethodSymbol>()
        .Any(m => m.IsStatic);

    return new WidgetTarget(
        symbol.Name,
        symbol.ContainingNamespace.ToDisplayString(),
        underlying.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
        EmitCreateFactory: !hasUserCreate,
        EmitParsable: !symbol.AllInterfaces.Any(i => i.Name == "IParsable")
    );
}
```

**Key principles:**

- Capture **emit flags** that encode what the user already defined — the renderer checks these to avoid generating duplicate members.
- Use `SymbolDisplayFormat.FullyQualifiedFormat` for type names — they come out as `global::Namespace.Type`, which always compiles in the generated file.
- Return `null` for non-matching nodes — the pipeline's `.Where(t => t is not null)` filter handles it.

---

## Phase 2: Register

Wire everything together in the generator's `Initialize()` method. Use `SyntaxPredicates` for the fast syntactic filter:

```csharp
[Generator(LanguageNames.CSharp)]
public sealed class WidgetGenerator : IIncrementalGenerator
{
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var widgets = context.SyntaxProvider
            .CreateSyntaxProvider(
                static (node, _) => SyntaxPredicates.IsPartialRecord(node),
                static (ctx, ct) => TransformWidget(ctx, ct))
            .Where(static t => t is not null);

        context.RegisterSourceOutput(
            widgets.Collect(),
            static (spc, targets) =>
            {
                foreach (var t in targets)
                {
                    if (t is not null)
                        spc.AddSource($"{t.Name}.g.cs", new WidgetRenderer(t).Render());
                }
            });
    }
}
```

**Tips:**

- The syntactic predicate (`IsPartialRecord`) runs on every keystroke — keep it fast and allocation-free.
- The semantic transform runs for every node that passes the predicate, and again after every edit, because an edit anywhere can change what a type means. Make the predicate as narrow as you can.
- `.Collect()` batches all targets for a single source-output callback. Use this when you need to see all targets at once (e.g. for a registration class). For per-type output, register directly on the unbatched pipeline, so that a change to one type doesn't render the others again.

---

## Keeping It Fast

The editor runs generators again as code changes, so a slow one is felt while typing. Three things decide how fast yours is.

**Find types by attribute.** Roslyn keeps an index of attributes, which `ForAttributeWithMetadataName` and a shape's `WithAttribute` use. There is no index for interfaces or base classes, so a transform of your own looks at every type in the project after every edit. A shape with `Implementing` or `DerivedFrom` compares names in the source first and looks up only the likely types.

**Return models that compare by value.** Roslyn compares the new model with the last one and stops when they are equal. Two mistakes make every comparison fail, and nothing visibly breaks, so Scribe reports them:

| ID | Reports | Instead |
| --- | --- | --- |
| `SCRIBE901` | A model that holds a Roslyn object, such as an `ISymbol` or a `Location`, in a shape or in a hand-written pipeline | Copy out the strings you need; use `LocationInfo` for a position |
| `SCRIBE902` | A model that contains a `List`, an array, an `ImmutableArray` or a class without `Equals` | `EquatableArray`, or make the class a record |

A step followed by `WithComparer` is not checked, and neither is a record with its own `Equals`.

**Write fast code.** `SCRIBE903` reports code written to a Quill that is slow for the users of your generator or doesn't work with AOT:

| Reports | Instead |
| --- | --- |
| `dynamic` | The concrete type |
| `Activator.CreateInstance`, `MakeGenericType`, `MakeGenericMethod` | The constructor call or the closed generic type |
| Reflection, such as `typeof(X).GetProperties()` or `GetCustomAttribute` | Read it in the generator and write out the result |
| `new Regex(…)` or `new JsonSerializerOptions(…)` outside a static field | A `static readonly` field |

It reads only text that stands directly in the `Line`, `Lines`, `Block` or similar call. Code from a variable or a helper method isn't checked, so treat it as a reminder, not a guarantee.

---

## Phase 3: Render

The renderer is a plain class that takes the target and uses Quill to produce source:

```csharp
internal sealed class WidgetRenderer(WidgetTarget target)
{
    public string Render()
    {
        var q = new Quill();
        q.FileNamespace(target.Namespace);

        var interfaces = new List<string>();
        if (target.EmitParsable)
            interfaces.Add($"global::System.@IParsable<{target.Name}>");

        var declaration = interfaces.Count > 0
            ? $"public partial record {target.Name} : {string.Join(", ", interfaces)}"
            : $"public partial record {target.Name}";

        using (q.Block(declaration))
        {
            if (target.EmitCreateFactory)
                EmitCreate(q);

            if (target.EmitParsable)
                EmitParsable(q);
        }

        return q.Inscribe();
    }

    private void EmitCreate(Quill q)
    {
        using (q.Block($"public static {target.Name} Create({target.UnderlyingFqn} value)")
                .Summary($"Creates a new {target.Name}."))
        {
            q.Lines($$"""
                if (value == default)
                    throw new global::System.@ArgumentException("bad", nameof(value));
                return new {{target.Name}}(value);
                """);
        }
    }

    private void EmitParsable(Quill q)
    {
        using (q.Block($"public static {target.Name} Parse(string s, global::System.@IFormatProvider? provider)")
                .Summary("Parses a string into a widget value."))
        {
            q.Line($"return Create({target.UnderlyingFqn}.Parse(s, provider));");
        }
    }
}
```

**Key principles:**

- Each concern gets its own `private void Emit*(Quill q)` method.
- Write types you emit as `global::Namespace.@Type`. `Inscribe()` shortens them and adds the usings. See [Type References](#type-references).
- The renderer is easy to test: construct a target, call `Render()`, assert on the returned string.

---

## Using Quill Effectively

### Type References

Write the full name and put an `@` before the type. `Inscribe()` shortens it and adds the using:

```csharp
q.Line("throw new global::System.@ArgumentException(\"bad\");");
// Output: throw new ArgumentException("bad");
//         using System;
```

References without the marker stay as they are. Leave type names that come from the consumer's code unmarked, so that they can't clash. `FillMarkedMethods` and `Implement` do the same with the user's types.

When two marked types share a short name, Quill leaves both qualified. For shorter output, register each with `q.Alias`:

```csharp
var fw = q.Alias("Foo", "Widget");   // returns "FooWidget"
var bw = q.Alias("Bar", "Widget");   // returns "BarWidget"
q.Line($"{fw} a = default;");
q.Line($"{bw} b = default;");
// Output:
// using FooWidget = Foo.Widget;
// using BarWidget = Bar.Widget;
// FooWidget a = default;
// BarWidget b = default;
```

See [Quill Reference: Type References](quill-reference.md#type-references) for the details.

### XML Documentation

**Post-decoration** on blocks (inserted before the header):

```csharp
using (q.Block("public static Amount Parse(string s)")
        .Summary("Parses a string.")
        .Param("s", "The input string.")
        .Returns("The parsed amount.")
        .Exception("FormatException", "Invalid input."))
{
    q.Line("// ...");
}
```

**Standalone** for one-liner members:

```csharp
q.Summary("The underlying value.");
q.Line("public decimal Value { get; }");
```

### Multi-line Raw Strings

Use `Lines("""...""")` to emit dedented multi-line content. The raw string is stripped of common indentation and re-indented to the current Quill level:

```csharp
using (q.Block("public static Widget Parse(string s, IFormatProvider? provider)"))
{
    q.Lines("""
        if (string.IsNullOrWhiteSpace(s))
            throw new FormatException("Empty input.");
        return new Widget(int.Parse(s, provider));
        """);
}
```

### Collection Iteration

Use `LinesFor()` to emit one line per item:

```csharp
q.LinesFor(fields, f => $"options.Converters.Add(new {f.TypeName}JsonConverter());")
 .Padded();
```

Use `ListInit()` for collection initializers:

```csharp
q.ListInit("var items", "new List<string>", names, n => $"\"{n}\"");
```

---

## Newlines

Scribe uses hardcoded `\n` (LF) for all output. This is deliberate:

- `Environment.NewLine` is banned by RS1035 in analyzer assemblies and produces platform-dependent output.
- `StringBuilder.AppendLine()` silently uses `Environment.NewLine`.
- The C# compiler accepts both `\n` and `\r\n`.

When building strings outside Quill (e.g. for `AppendRaw`), use `Quill.NewLine` or `Quill.NewLineString`.

---

## Filling a Marked Method

Registration code often goes into a method that the user declares, so that they decide its name and when it runs:

```csharp
public static partial class Setup
{
    [AddWidgets] public static partial void AddWidgets(this List<Type> types);
}
```

`FillMarkedMethods` finds these methods and writes everything but the statements:

```csharp
using Scribe;

[Generator(LanguageNames.CSharp)]
public sealed class WidgetRegistrationGenerator : IIncrementalGenerator
{
    private static readonly Shape<WidgetModel> s_widgets =
        Stencil.Types().Implementing("Shop.IWidget").Concrete().IncludingReferences()
            .Select<WidgetModel>(static found => new WidgetModel(found.Name, found.Fqn));

    public void Initialize(IncrementalGeneratorInitializationContext context) =>
        context.FillMarkedMethods(
            "Shop.AddWidgetsAttribute",
            s_widgets.ToCollectedProvider(context),
            static (quill, method, widgets) =>
                quill.LinesFor(widgets, widget => $"{method.Parameters[0].Name}.Add(typeof({widget.Fqn}));"));
}
```

`method` describes the signature. `method.Takes("Some.Type")` asks about the first parameter, for an attribute that works on more than one type. The body is also written when there is nothing to register, because the user's project doesn't compile without it.

When the attribute has settings, read them first. The body gets the result:

```csharp
// [AddWidgets(Lifetime = "Scoped")]
context.FillMarkedMethods(
    "Shop.AddWidgetsAttribute",
    static (ref attribute) => attribute.Named("Lifetime", "Singleton"),
    s_widgets.ToCollectedProvider(context),
    static (quill, method, lifetime, widgets) =>
        quill.LinesFor(widgets, widget => $"{method.Parameters[0].Name}.Add{lifetime}<{widget.Fqn}>();"));
```

`ToMarkedMethods` returns the methods instead, for anything that needs all of them at once.

---

## Output That Depends on the Project

A `Condition` decides whether a file is written:

```csharp
var signalR = Condition.AssemblyReferenced("Microsoft.AspNetCore.SignalR.Core");

context.RegisterSourceOutput(
    widgets.OnlyWhen(context, signalR & !Condition.ProjectProperty("ShopWithoutHubs")),
    static (output, widget) => output.AddSource($"{widget.Name}Hub.g.cs", RenderHub(widget)));
```

| Condition | Holds when |
| --- | --- |
| `AssemblyReferenced(name)` | The project references the assembly, directly or through a package |
| `TypeExists(name)` | The project or a reference has the type |
| `ProjectProperty(name)` | The project file sets the property to anything but `false`. [`ScribeProjectProperty`](project-setup.md#settings) makes it readable |
| `AssemblyHas(attribute)` | The project has the assembly attribute |
| `Any(shape)` | The project has a match of the shape |

Combine them with `&`, `|` and `!`. To tell the user why something is missing, use `context.ReportUnless(signalR, "SHOP010", "Hubs need SignalR", "Reference Microsoft.AspNetCore.SignalR.Core to get hubs")`.

---

## Ready-Made Implementations

A type that wraps a value usually needs the same code: parse it, format it, compare it, write it as JSON. `Implement` writes that for every match of a shape:

```csharp
context.Implement(Stencil.Types().WithAttribute("Shop.KeyAttribute"), ValueFeatures.All);
```

Your user writes one line:

```csharp
[Key] public readonly partial record struct OrderId(int Value);
```

| Feature | What the type gets |
| --- | --- |
| `Equality` | `IEquatable<T>`, `Equals`, `GetHashCode`, `==`, `!=`. Skipped for records, which have it already |
| `Comparison` | `IComparable<T>`, `IComparable`, `<`, `>`, `<=`, `>=`. Text is compared by character code |
| `Parsing` | `IParsable<T>`, `ISpanParsable<T>` and `IUtf8SpanParsable<T>`, as far as the framework and the value have them. Needs .NET 7 |
| `Formatting` | `IFormattable`, `ISpanFormattable`, `IUtf8SpanFormattable`, and a `ToString()` that is the same in every culture |
| `Json` | A `System.Text.Json` converter that writes the value alone, also as the key of a dictionary. Needs System.Text.Json 7 |

The values are the type's fields and automatic properties. `Equality` and `Comparison` take any number of them, in the order they are declared. The other three need exactly one.

A value can't always do everything. An `enum`, a `char`, an `int?` or another type that gets its code from a generator lacks some of the interfaces. By default the user gets an error, so nothing is missing without anyone noticing. `ValueFeatures.All | ValueFeatures.WherePossible` leaves out what can't be written instead.

- **What the user writes stays.** If the type has its own `CompareTo` or `ToString()`, that one is used.
- **Validation:** add `static bool IsValid(int value)` to the type. Parsing and JSON then refuse other values. A constructor that throws would make `TryParse` throw too.
- **It is fast:** no reflection, no boxing, and it reads and writes text and UTF-8 without an extra string where the value can do that. It works with trimming, AOT and JSON source generation.
- **When something can't be written,** the type gets the error `SCRIBE494`, which says why. For example, it isn't partial, or has two values and should be parsed.

The matched types have to be in the project itself, and can't have a base class. The project needs C# 10, and C# 11 for parsing.

---

## Testing Generators

A renderer needs no compiler to test:

```csharp
[Fact]
public void Widget_EmitsCreateFactory()
{
    var target = new WidgetTarget("Amount", "MyApp", "global::System.Decimal",
        EmitCreateFactory: true, EmitParsable: false);
    var source = new WidgetRenderer(target).Render();

    source.ShouldContain("public static Amount Create(global::System.Decimal value)");
}
```

For the whole generator, use [`Scribe.Testing`](../Scribe.Testing/README.md). It checks that the output compiles, and that an unrelated edit doesn't run the generator again:

```csharp
var project = new TestProject(source).WithReference(typeof(IWidget<>));

project.Generate(new WidgetGenerator()).AssertCompiles();
project.AssertCached(new WidgetGenerator());
```
