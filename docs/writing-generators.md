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

**Find types by attribute.** Roslyn keeps an index of attributes, which `ForAttributeWithMetadataName` and a shape's `WithAttribute` use. There is no index for interfaces or base classes, so a transform of your own looks at every type in the project after every edit. A shape with `Implementing`, `DerivedFrom` or `InheritingFrom` compares names in the source first and looks up only the likely types.

**Return models that compare by value.** Roslyn compares the new model with the last one and stops when they are equal. Two mistakes make every comparison fail, and nothing visibly breaks, so Scribe reports them:

| ID | Reports | Instead |
| --- | --- | --- |
| `SCRIBE901` | A model that holds a Roslyn object, such as an `ISymbol`, a `SyntaxToken` or a `Location`, in a shape or in a hand-written pipeline | Copy out the strings you need; use `LocationInfo` for a position |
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

References without the `@` stay as they are. Leave type names that come from the consumer's code unmarked, so that they can't clash. `FillMarkedMethods` and `Implement` do the same with the user's types.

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
| `AssemblyHas(attribute)` | The project has the assembly attribute. To read its arguments, see [Settings from the project](dsl.md#settings-from-the-project) |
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
| `Json` | A `System.Text.Json` converter that writes the value alone, also as the key of a dictionary when it can be one. Needs System.Text.Json 7 |

The values are the type's fields and automatic properties. `Equality` and `Comparison` take any number of them, in the order they are declared. `Parsing` and `Formatting` need exactly one. So does `Json`, unless the values are [checked](#checked-values).

Some types have no parsing interface in .NET, or `System.Text.Json` writes them as an object. Generated code reads and writes these as text, so they work like the others:

| Type | Text |
| --- | --- |
| `char`, `Version`, `Rune`, `IPAddress` | `a`, `1.2.3`, `😀`, `10.0.0.1` |
| NodaTime's `LocalDate`, `LocalTime`, `LocalDateTime`, `Instant` | `2026-12-27`, `18:30:00`, `2026-12-27T18:30:00`, `2026-12-27T18:30:00Z` |
| `Offset`, `OffsetDate`, `OffsetTime`, `OffsetDateTime` | `+07`, `2026-12-27+07`, `18:30:00+07`, `2026-12-27T18:30:00+07:00` |
| `ZonedDateTime`, `DateTimeZone` | `2026-12-27T18:30:00+07 Asia/Bangkok`, `Asia/Bangkok` |
| `Duration`, `Period`, `YearMonth`, `AnnualDate` | `49:00:00`, `P2M3D`, `2026-12`, `12-27` |

For NodaTime, this is the text that its own JSON converters write by default. A date in another calendar gets the calendar's name behind it, which those converters refuse. Zones come from `DateTimeZoneProviders.Tzdb`. Scribe has no dependency on NodaTime: the code only appears in projects whose types use it. `Interval` and `DateInterval` aren't covered, because they are two values. To read and write such a type in code of your own, use `TextForm.Of(type)`, or the `Text` of an `ImplementedValue`.

- **Lists still use the options.** A `LocalDate` is always text, but a `LocalDate[]` or `List<LocalDate>` needs NodaTime's converters.
- **`char`, `Version`, `Rune`, `IPAddress`, `Period` and `DateTimeZone` get no `Formatting`**, because .NET has no formats for them. With `WherePossible`, a record keeps its usual `ToString()`, such as `Term { Value = P2D }`, and a format attribute does nothing. `Parse` reads only the text of the value.

A value can't always do everything. An `enum`, a `Version`, an `int?` or another type that gets its code from a generator lacks some of the interfaces. By default the user gets an error, so nothing is missing without anyone noticing. `ValueFeatures.All | ValueFeatures.WherePossible` leaves out what can't be written instead.

- **What the user writes stays.** If the type has its own `CompareTo` or `ToString()`, that one is used.
- **Validation:** [checked values](#checked-values) go furthest. For a simple case, add `static bool IsValid(int value)` to the type. Parsing and JSON then refuse other values. A constructor that throws would make `TryParse` throw too.
- **Cultures:** without a provider, text is the same on every computer. `ToString()`, string interpolation, `string.Format` and `Parse` use the invariant culture, also with [the user's own format](#checked-values), and dates and times are written in full, as `2026-02-01` or `2026-02-01T04:05:06.0000000Z`. So the text is safe in files, URLs and databases. For text on the screen or typed by a person, pass a culture: `price.ToString(null, CultureInfo.CurrentCulture)`, `Price.Parse(input, CultureInfo.CurrentCulture)`. Then it is what .NET writes and reads there, such as `1,5` and `01.02.2026`. Without one, `Price.Parse("1,5", null)` reads 15. JSON never depends on a culture.
- **Some of .NET's methods pass the current culture on their own.** `Console.WriteLine(price)` is one, as is every other `TextWriter`, and `FormattableString.ToString()`. Write `price.ToString()` there.
- **The user's `JsonSerializerOptions`:** `NumberHandling` works as for a plain number. A converter in `Converters` is used for a value of the types in the table above, `DateTime`, `DateTimeOffset`, `decimal`, and the integers other than `int` and `long`. The same goes for types that .NET's own JSON handles, such as `DateOnly` or an enum. It isn't used for `string`, `bool`, `Guid`, `int`, `long`, `float` and `double`, nor for the key of a JSON object. A `JsonSerializerContext` has to know the type that the converter is for.
- **It is fast:** no reflection, no boxing, and it reads and writes text and UTF-8 without an extra string where the value can do that. It works with trimming, AOT and [JSON source generation](#json-source-generation).
- **When something can't be written,** the type gets the error `SCRIBE494`, which says why. For example, it isn't partial, or has two values and should be parsed.

#### JSON source generation

A `JsonSerializerContext` in another project than the types works without any setup. In the same project, `System.Text.Json` can't see the converter, because generators don't see each other's code. The context would then write `{"Value":5}` instead of `5`, and couldn't read `5`. The user has to pass the converters to the context:

```csharp
var context = new ShopContext(new JsonSerializerOptions { Converters = { new OrderId.ValueJsonConverter() } });
```

Naming the converter in `[JsonSourceGenerationOptions]` or `[JsonConverter]` doesn't help, because the context can't see it there either.

Without the converter, everything compiles and only the JSON is wrong. So let your library warn about it: `SCRIBE410` is one of the [rules for code that uses your types](#catching-what-generated-code-cant). If your types have no checks, add it alone:

```csharp
[ScribeRules]
public static class KeyRules
{
    public static readonly ShapeSet Json = ValueImplementations.JsonRulesFor(Stencil.Types().WithAttribute("Shop.KeyAttribute"));
}
```

The warning points at the `[JsonSerializable]` that leads to the type, also when the type is only used inside another one.

There is no warning for a type when the project

- uses its converter anywhere outside of an attribute, such as `new OrderId.ValueJsonConverter()`. Generated code counts too: if your generator writes a class that passes the converters on, your users don't get the warning, and you have nothing to set up.
- has another converter for it, such as `class OrderIdConverter : JsonConverter<OrderId>` or `new KeyConverter<OrderId>()`. The same goes for a type that contains it: the context doesn't look into a type with a converter of its own.

The rule can't see which context gets a converter, so one use counts for all contexts of the project. It also can't see other projects, or which types a `JsonConverterFactory` handles. If one of them takes care of the type, turn the warning off for that context with `#pragma warning disable`.

### Checked values

Pass `ValueChecks` with the names of your attributes, and a value can't get into the type without being cleaned up and checked:

```csharp
context.Implement(Stencil.Types().WithAttribute("Shop.KeyAttribute"), ValueFeatures.All, new ValueChecks
{
    Rule = "Shop.RuleAttribute",
    Normalize = "Shop.NormalizeAttribute",
    Length = "Shop.LengthAttribute",
});
```

Your user writes what is special about the value:

```csharp
[Key, Length(Max = 8)]
public readonly partial record struct OrderCode(string Value)
{
    [Normalize] static string Upper(string value) => value.ToUpperInvariant();
    [Rule] static string? NoSpaces(string value) => value.Contains(' ') ? "Must not contain spaces." : null;
}
```

| The type gets | A bad value |
| --- | --- |
| `new OrderCode(…)`, `code with { Value = … }`, `OrderCode.Create(…)` | Throws an `ArgumentException` that says what is wrong |
| `OrderCode.TryCreate(value, out var code)` | `false` |
| `OrderCode.CheckValue(input, out var value, out var issues)` | `false`, and `issues` has everything that is wrong. A good `value` comes back cleaned up |
| `Parse`, JSON | A `FormatException` or `JsonException` that says what is wrong |

Each value gets a method like `CheckValue`, named after its property, and everything else goes through it. It works in this order, and stops after a step that found something:

1. `null` is refused, and text is trimmed.
2. Empty text and the default of a struct, such as 0 or `Guid.Empty`, are refused. This happens again after the next step. `bool` can be `false`, an enum can be 0 when it has a member for it, and NodaTime's `AnnualDate` can be January 1st. For other types whose default is a real value, use the `AllowDefault` attribute: midnight as `TimeOnly` or `LocalTime`, `TimeSpan.Zero`, `Duration.Zero`, or UTC as `Offset.Zero`.
3. The methods marked with `Normalize` change the value, in the order they are declared.
4. The attributes for the length, range, characters and pattern, and whether an enum has such a member. The pattern comes last, and only when the others found nothing.
5. The methods marked with `Rule`.

| Name in `ValueChecks` | What the attribute does | Arguments it needs |
| --- | --- | --- |
| `Rule` | Marks a static method that returns what is wrong, or `null` | |
| `Normalize` | Marks a static method that returns the cleaned-up value. `null` means that there is no value | |
| `Length` | Limits the length of text | Names that start with `min` or `max`, such as `MaxLength` |
| `Invariant` | Marks a method that checks several values together, see below | |
| `Order` | Marks the values that decide the order, see below | The first whole number, and `descending` |
| `Range` | Limits a number. Both ends are allowed, and so is 0 when it is in the range. With `maxExclusive`, `int.MaxValue + 1L` allows every number up to the largest `int` | Names that start with `min` or `max`. A name like `maxExclusive`, or an option like `MaximumIsExclusive = true` or `ExclusiveMaximum = true`, leaves out the end itself |
| `Min`, `Max` | One end each, for attributes such as `[Min(1)]` and `[Max(100)]`. They work like `Range`, alone or together: `[Min(1)]` refuses 0, and `[Max(100)]` allows 0 and everything below. If two attributes give the same end, the user gets `SCRIBE494` | The first number. An argument with `exclusive` in its name leaves out the end itself |
| `Pattern` | A regular expression that the whole text has to match. It isn't compiled, so that nothing builds code at run time. For speed, call a `[GeneratedRegex]` from a `Rule`. A text that takes longer than 2 seconds to match counts as wrong | The first text |
| `Characters` | The only characters that text can have | `lower`, `upper` and `digits` set to `true`, and any text with more characters |
| `Format` | Sets the default format of `ToString`, with one value. Dates, times and `TimeSpan` are then parsed only in this format or as ISO text, such as `2026-02-01`. Other text is refused, because `1.2.2026` could be read as January 2nd. The same goes for NodaTime's types, except `Period` and `DateTimeZone`. Numbers are parsed in their format too: `10` with the format `X` is 16, and `50 %` with `P0` is 0.5. JSON never uses it. Some formats can't be read back, see below | The first text |
| `DisableTrim` | Keeps white space around text | |
| `AllowEmpty` | Allows empty text | |
| `AllowWhiteSpace` | Allows text that is only white space, together with `DisableTrim` | |
| `AllowDefault` | Allows the default of the value, such as 0. JSON `null` becomes the default of the type | |

Two more settings are `true` or `false`, and apply to every type. Both are off unless you turn them on:

| Setting | What it refuses |
| --- | --- |
| `RefuseMissingJson` | JSON of a type with several values that leaves out a value which would silently become its default: a `bool`, an enum, or a number in a range with 0. `false` and 0 are fine when they were sent. A value can be missing if it can be `null`, has the `AllowDefault` attribute or a default of its own, or if `[JsonIgnore]` or `DefaultIgnoreCondition` leaves it out |
| `RefuseUnknownEnums` | A number that isn't a member of its enum, such as `(Role)77`, in `new` and parsing as well as in JSON. An enum with `[Flags]` can have any combination of the bits in its members, so with only `ReadWrite = 3`, 1 is fine too. The elements of a list, such as `Role[]`, aren't checked |

With `RefuseMissingJson`, this JSON of `Invitation(string Email, Role Role)` no longer gives an invitation for the first role. It says `Role: Must be set.`:

```json
{ "email": "ada@example.com" }
```

- **The attributes are yours.** Declare those you want, and leave out the others. `Rule`, `Normalize` and `Invariant` go on methods, and the others on the parameters of the record. With only one value, they can be on the type too. A name in `ValueChecks` that doesn't exist gets `SCRIBE494`, so a typo can't turn a check off.
- **The parameter of a marked method has the name of the value,** here `value` for `Value`. Another name is an error, so a rule can't be lost when somebody renames the property. If the attribute takes a text, `[Rule(nameof(Value))]` works too.
- **What the user writes stays,** also a `Create` or `TryCreate`. A value can be called `Create` too, and the type then has no such method. Names of other generated members, such as `TryCreate`, get `SCRIBE494`. Only `CheckValue` can't be replaced, because rules can say the same.
- **A value that can be `null`,** such as `string?` or `int?`, skips the checks when it is.
- **A default that the user writes,** as in `bool News = true`, is the value when JSON has none. It is checked like any other. `false` is then always written, also when `[JsonIgnore]` or the options leave out defaults or `null`, because it would be read as `true`.
- **Some formats can't be read back.** `ToString()` works with every format of .NET, but `Parse` can only return what the text still says. `N0` and `HH:mm` drop digits and seconds, and `0,` writes 12345 as `12`. A format with extra text, such as `0 kg`, or with a per mille sign, writes text that `Parse` refuses, and so does a percent format on a whole number. For those, write `Parse` and `TryParse` yourself.
- **Numbers in JSON** can be text, such as `"5"`, when the options allow it with `AllowReadingFromString`. Web applications do by default. They are always written as numbers, also with `WriteAsString`.
- **It needs a record with all its values in parentheses.**
- **An attribute with `property:`** still ends up on the property, but the compiler warns with CS0657, because the property is generated.

#### Several values

A record with several values gets the same members, with one `Check…` method for each value:

```csharp
[Key]
public readonly partial record struct Rental([Order(1, Descending = true)] DateTime Start, DateTime End, [Length(Max = 80)] string Customer)
{
    [Rule] static string? FullName(string customer) => customer.Contains(' ') ? null : "Must have a first and a last name.";
    [Invariant] string? EndsAfterStart() => End > Start ? null : "Must end after it starts.";

    public Rental ExtendTo(DateTime end) => new(Start, end, Customer);
}
```

- **An `Invariant` runs last,** on the whole object, when each value is fine.
- **It turns off `with`,** which sets one value after the other and would check a half-changed object. The setters become private, so the type changes only through methods like `ExtendTo`.
- **An `Invariant` can't be virtual.** It runs before a derived record has set its own values, so the version of the derived record would never run.
- **`Create`, `new` and JSON report everything that is wrong,** with the name of each value.
- **Comparing is up to the user.** Without an `Order`, a rental has no `CompareTo`. With one, those values count first, and the others break ties, so only equal rentals compare as equal.
  If a value can't be compared, the user gets `SCRIBE494`. When another `Implement` makes types comparable, put its shape into `ValueChecks.Comparable`, because generators don't see generated code.
- **JSON is an object** with a property for each value. It follows the naming policy, `[JsonPropertyName]`, `[JsonIgnore]` with all its conditions, and `UnmappedMemberHandling` in the options. A value that is never read has to allow `null` or its default.
  Any other JSON attribute on a value, such as `[JsonConverter]`, gets `SCRIBE494`, and so does one on the type, such as `[JsonNumberHandling]`. Put the converter on the type of the value instead.
- **A struct with an `Invariant`** needs `[method: JsonConstructor]` when a `JsonSerializerContext` in the same project uses it. The context doesn't compile otherwise, because it can't see that the setters are private. See [JSON source generation](#json-source-generation) for the converter.
- **A class with an `Invariant`** can't have its own copy constructor.
- **`Parsing` and `Formatting`** can't be written for several values. Add `WherePossible`, or the user gets an error.

#### Adding members of your own

`Implement` returns the types it wrote code for. For example, add a method in another file that returns the issues in a type of your library. The private `TryCreate(…, out result, ref issues)` collects them in a `List<(string Member, string Message)>`:

```csharp
var keys = context.Implement(shape, ValueFeatures.All, checks);
context.RegisterSourceOutput(keys.Where(static key => key.IsChecked), static (output, key) =>
    output.AddSource(key.FileName + ".Checked.g.cs", RenderChecked(key)));
```

#### Catching what generated code can't

C# creates `default(OrderCode)` without running any code. `RulesFor` reports that and three more mistakes. Put it into a class with [`[ScribeRules]`](dsl.md#shipping-the-rules):

```csharp
[ScribeRules]
public static class KeyRules
{
    public static readonly ShapeSet Checked = Checks.RulesFor(Stencil.Types().WithAttribute("Shop.KeyAttribute"));
}
```

| ID | Reports |
| --- | --- |
| `SCRIBE407` | An error for `default` and `new OrderCode()` of a struct. A type passes when its only value can be the default, or when it has the `AllowDefault` attribute itself. Comparing with `default` and setting an `out` parameter to it are fine |
| `SCRIBE408` | An error for `with` inside a type with an `Invariant`, because it skips that check |
| `SCRIBE409` | A warning for `code.Next();`, when `Next` returns a new `OrderCode` and nobody uses it |
| `SCRIBE410` | A warning for a `JsonSerializerContext` that can't see the converter of a type, because both are in the same project. See [JSON source generation](#json-source-generation) |

An array of structs and a field that is never set also hold defaults. No rule finds those.

### Requirements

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
