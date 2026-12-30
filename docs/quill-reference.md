# Quill Feature Reference

Complete API reference for the `Quill` fluent source builder. Quill manages indentation, using directives, namespace declarations, XML documentation, attributes, and type references.

For usage patterns and architecture guidance, see [Writing Generators with Quill](writing-generators.md).

---

## Lifecycle

```csharp
var q = new Quill();          // 1. Create
q.FileNamespace("MyApp");     // 2. Configure
q.Using("System.Linq");       //    (usings can be added at any point)
// ... build content ...       // 3. Build
string source = q.Inscribe(); // 4. Finalize (one-shot)
```

`Inscribe()` can only be called once. It shortens the marked type references, prepends the file header, sorted usings, and namespace, then returns the complete source string.

---

## Namespace

```csharp
q.FileNamespace("MyApp.Generated");
```

Sets the file-scoped namespace (`namespace MyApp.Generated;`). Call at most once. There is none for an empty text, or for `<global namespace>`, which is what `ToDisplayString()` gives you for types without a namespace.

---

## Using Directives

### `Using(string ns)`

Add a single using directive. Duplicates are ignored. Returns `Quill` for fluent chaining. You need this for extension methods and for names you write without a namespace. [Marked type references](#type-references) add their own.

```csharp
q.Using("System.Linq");
q.Using("System.Collections.Generic");
```

### `Usings(params string[] namespaces)`

Add multiple using directives at once.

```csharp
q.Usings("System", "System.Linq", "System.Collections.Generic");
```

### Type References

Write a type with its full name, and put an `@` before the type:

```csharp
q.Line("throw new global::System.@ArgumentException(\"bad\");");
// After Inscribe():  throw new ArgumentException("bad");
//                    using System;        ← added by Quill
```

`Inscribe()` shortens each marked reference and adds the using it needs. The `@` goes on the type itself, so members and nested types follow it: `global::System.@Guid.Empty`, `global::System.@Environment.SpecialFolder`. When the type name is interpolated, write `global::Things.@{name}`.

A reference without an `@` is never changed. That suits type names that come from the consumer's code, such as `SymbolDisplayFormat.FullyQualifiedFormat` output: fully qualified, they can't clash with anything.

**When a marked reference stays qualified.** Quill removes the `@` but keeps the full name when the short one could mean something else in the file:

- two marked types share the name, as in `global::Things.@Widget` and `global::Orders.@Widget`
- the name is also an [alias](#aliasstring-ns-string-typename)
- the file declares a type with that name
- the name is a segment of the file's namespace

Quill only sees the file it writes. A type in the consumer's project can still hide a short name when it is in the same namespace as the generated file, and a `global using` in that project can make one ambiguous. Two usings can clash as well: `System.Threading.@Timer` becomes ambiguous next to any marked type of `System.Timers`, because both namespaces have a `Timer`. Leave a reference unmarked if its name is likely to clash.

**Literals and keywords.** Inside a string literal, a reference only loses its `@`. Code in the holes of an interpolated string is shortened like any other code. Put parentheses around a reference that starts a hole, as in `$"{(global::System.@Guid.Empty)}"`. If it stays qualified, C# would otherwise read the `:` as the start of a format. Before a C# keyword, `@` is an ordinary escape: `global::Things.@event` is left alone.

**Don't compare marked names.** `"global::System.@Guid"` doesn't equal the name that Roslyn reports for the type. Use unmarked names, such as the `WellKnownFqns` constants, for comparisons.

### `Alias(string ns, string typeName)`

Register a `using` alias with an auto-generated name. Returns the alias name for use in interpolated strings.

```csharp
var fw = q.Alias("Foo.Bar", "Widget");   // returns "BarWidget"
var bw = q.Alias("Baz.Qux", "Widget");   // returns "QuxWidget"
q.Line($"{fw} a = default;");
q.Line($"{bw} b = default;");
// Inscribe emits:
// using BarWidget = Foo.Bar.Widget;
// using QuxWidget = Baz.Qux.Widget;
```

### `Alias(string ns, string typeName, string aliasName)`

Register a `using` alias with an explicit name.

```csharp
var w = q.Alias("Foo.Bar", "Widget", "FooWidget");
q.Line($"{w} x = default;");
// Inscribe emits:  using FooWidget = Foo.Bar.Widget;
```

---

## Content Methods

### `Line(string text = "")`

Append a single line at the current indentation level. Empty string emits a blank line.

```csharp
q.Line("public int X { get; }");
q.Line();  // blank line
q.Line("public int Y { get; }");
```

### `Lines(params string[] lines)`

Append multiple individual lines.

```csharp
q.Lines(
    "public int X { get; }",
    "",
    "public int Y { get; }"
);
```

### `Lines(string multiLineText)` -> `ContentResult`

Append a multi-line string (typically a raw string literal). The text is dedented — common leading whitespace is stripped and the builder's current indentation is applied. Leading/trailing blank lines are trimmed.

```csharp
q.Lines("""
    if (value == default)
        throw new ArgumentException("bad");
    return new Widget(value);
    """);
```

Returns a `ContentResult` that supports `.Padded()` (see below).

### `LinesFor<T>(IEnumerable<T> items, Func<T, string> selector)` -> `ContentResult`

Emit one line per item from a collection.

```csharp
q.LinesFor(fields, f => $"public {f.Type} {f.Name} {{ get; }}")
 .Padded();
```

### `AppendRaw(string text)`

Append pre-formatted text verbatim with no indentation applied. Use for content that already has correct formatting.

```csharp
q.AppendRaw("#if NET9_0_OR_GREATER" + Quill.NewLineString);
```

### `Comment(string text)`

Emit a `// comment` at the current indentation, or one for each line of the text. Automatically inserts a blank line before the comment (unless at the start of a block or already separated).

```csharp
q.Comment("Factory methods");
q.Line("public static Widget Create(int value) => new(value);");
```

### `ContentResult.Padded()`

Wrap just-emitted content with blank lines before and after. Available on `Lines(string)`, `LinesFor<T>()`, and `ListInit<T>()`.

```csharp
q.LinesFor(items, i => $"options.Add({i});").Padded();
```

---

## Scoping

All scope types implement `IDisposable` — use `using` statements to auto-close them.

### `Block(string header)` -> `BlockScope`

Opens a block: writes the header line and `{`, increases indent. On dispose, trims trailing blank lines inside the block and writes `}`.

The header can be a single line or a multi-line raw string literal.

```csharp
using (q.Block("public partial record struct Amount"))
{
    q.Line("public decimal Value { get; }");
}
```

`BlockScope` supports post-decoration with XML docs and attributes — see [XML Documentation](#xml-documentation-blockscope-post-decoration) and [Attributes](#attributes).

### `Scope()` -> `BlockScope`

Opens a bare `{` ... `}` scope with no header line. Useful for variable scoping or grouping.

```csharp
using (q.Scope())
{
    q.Line("var temp = Calculate();");
}
```

### `SwitchExpr(string header)` -> `SwitchExprScope`

Opens a switch expression block. On dispose, writes `};` (with semicolon).

```csharp
using (q.SwitchExpr("var result = kind switch"))
{
    q.Line("0 => \"zero\",");
    q.Line("_ => \"other\",");
}
```

### `Case(string expression)` -> `CaseScope`

Opens a `case` block. On dispose, emits `break;`, closes the block, and adds a trailing blank line.

```csharp
using (q.Case("\"widget\""))
{
    q.Line("return new Widget();");
}
```

### `Region(string name)` -> `RegionScope`

Opens `#region name`. On dispose, emits `#endregion`.

```csharp
using (q.Region("Properties"))
{
    q.Line("public int X { get; }");
}
```

### `Indent()` -> `IndentScope`

Increase indentation without braces. On dispose, restores the previous level.

```csharp
q.Line("if (true)");
using (q.Indent())
{
    q.Line("DoSomething();");
}
```

---

## Shortcuts

### `ListInit<T>(string target, string type, IEnumerable<T> items, Func<T, string> selector)` -> `ContentResult`

Emit a collection initializer with braces, trailing commas, and proper indentation.

```csharp
q.ListInit("var names", "new List<string>", people, p => $"\"{p.Name}\"");
```

Output:

```csharp
var names = new List<string>
{
    "Alice",
    "Bob",
};
```

---

## XML Documentation (Standalone)

These methods emit XML doc comments at the current indentation level. Use them for one-liner members that don't use `Block()`.

### `Summary(string text)`

```csharp
q.Summary("The underlying value.");
q.Line("public decimal Value { get; }");
```

Outputs:

```csharp
/// <summary>The underlying value.</summary>
public decimal Value { get; }
```

Multi-line text is automatically wrapped:

```csharp
q.Summary("""
    A longer description that
    spans multiple lines.
    """);
```

**Escaping:** documentation tags such as `<see cref="..."/>` and `<c>` are kept as written. Any other `<`, `>` or `&` is escaped, so `List<int>` becomes `List&lt;int&gt;`. A `cref` argument with a generic type is written with braces, as in `List{T}`. This applies to every XML doc method.

### `Remarks(string text)`

```csharp
q.Remarks("This is computed on the fly.");
```

### `Param(string name, string text)`

```csharp
q.Param("value", "The underlying decimal.");
```

### `TypeParam(string name, string description)`

```csharp
q.TypeParam("T", "The element type.");
```

### `Returns(string description)`

```csharp
q.Returns("The parsed value.");
```

### `InheritDoc(string? cref = null)`

```csharp
q.InheritDoc();                    // /// <inheritdoc />
q.InheritDoc("IWidget.Create");    // /// <inheritdoc cref="IWidget.Create" />
```

### `Example(string text)`

```csharp
q.Example("var w = Widget.Create(42);");
```

### `Exception(string cref, string description)`

```csharp
q.Exception("ArgumentException", "Thrown when value is invalid.");
```

### `SeeAlso(string cref)`

```csharp
q.SeeAlso("Widget.Parse");
```

---

## XML Documentation (BlockScope Post-Decoration)

`BlockScope` supports the same XML doc methods as above, but inserts them *before* the block header. This lets you write the header first and decorate it after:

```csharp
using (q.Block("public static Amount Parse(string s, IFormatProvider? provider)")
        .Summary("Parses a string into an Amount.")
        .Param("s", "The string to parse.")
        .Param("provider", "The format provider.")
        .Returns("The parsed Amount.")
        .Exception("FormatException", "Invalid input."))
{
    q.Line("return new Amount(decimal.Parse(s, provider));");
}
```

Available methods on `BlockScope`: `Summary`, `Remarks`, `Param`, `TypeParam`, `Returns`, `InheritDoc`, `Example`, `Exception`, `SeeAlso`, `Attribute`.

---

## Attributes

### Standalone

```csharp
q.Attribute("Obsolete", "\"Use Bar instead.\"");
q.Attribute("MethodImpl", "MethodImplOptions.AggressiveInlining");
q.Line("public void Foo() { }");
```

### On BlockScope (Post-Decoration)

Inserted before the header, after any XML docs:

```csharp
using (q.Block("public void Foo()")
        .Summary("Does foo.")
        .Attribute("Obsolete", "\"Use Bar instead.\"")
        .Attribute("MethodImpl", "MethodImplOptions.AggressiveInlining"))
{
    q.Line("// body");
}
```

---

## Constants

### `Quill.NewLine` (char)

Deterministic newline constant: `'\n'` (LF). Use instead of `Environment.NewLine` in all generator code.

### `Quill.NewLineString` (string)

String version: `"\n"`. Use when a `string` is needed (e.g. string concatenation for `AppendRaw`).

**Why LF-only?** `Environment.NewLine` is banned by RS1035 in analyzer assemblies and produces platform-dependent output. `StringBuilder.AppendLine()` also uses it internally. Hardcoded LF ensures deterministic builds — the C# compiler accepts both `\n` and `\r\n`.

---

## Header

### `Header(string? header)` -> `Quill`

Override the auto-discovered header (from `[assembly: ScribeHeader]`). 

```csharp
q.Header("My Generator");
```

`Header(null)` goes back to Scribe's own short header. To have none, see [ScribeHeaderAttribute](#scribeheaderattribute).

Normally you don't call this — place `[assembly: ScribeHeader("...")]` on your generator assembly and Quill discovers it automatically via `Assembly.GetCallingAssembly()`.

---

## Inscribe

```csharp
string source = q.Inscribe();
```

Finalizes and returns the complete source text. Can only be called once. Performs these steps:

1. Registers all `Alias()` entries as `using` directives
2. Shortens the [marked type references](#type-references) and adds their usings
3. Prepends the `// <auto-generated/>` comment
4. Renders the page header (if `ScribeHeaderAttribute` is present) or a minimal Scribe attribution
5. Emits `#nullable enable`
6. Emits sorted, deduplicated `using` directives
7. Emits the file-scoped namespace
8. Appends the body content
9. Appends `// I HAVE SPOKEN` footer

Steps 4 and 9 are left out when the [header is turned off](#scribeheaderattribute).

### ScribeHeaderAttribute

Assembly-level attribute that provides the header text for generated files:

```csharp
// In the generator project's Scribe.cs:
[assembly: ScribeHeader("My Generator")]
```

Multi-line headers are supported — use `\n` or string concatenation:

```csharp
[assembly: ScribeHeader(
    "My Source Generator\n" +
    "https://github.com/example/my-framework")]
```

When present, `Inscribe()` renders a decorative page with the header text, a Scribe attribution section, and a quill illustration. When absent, Scribe injects a minimal header by itself.

To turn the header and the closing line off, set `<ScribeHeader>false</ScribeHeader>` in the generator's project file, or write `[assembly: NoScribeHeader]`. `// <auto-generated/>` and `#nullable enable` stay.
