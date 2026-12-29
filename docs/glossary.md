# Scribe — Glossary

What the words in Scribe's docs and API mean. [The Shape DSL](dsl.md) shows how they are used.

---

## Shapes

### Stencil

Where every shape starts. `Stencil.Types()`, `Stencil.Methods()` and the others say what to look at, and return a shape.

### Shape

A description of some of the code in a project: which symbols you mean, and what has to be true of them. A shape never changes. Every call returns a new one.

| Type | Describes |
| --- | --- |
| `TypeShape` | Types |
| `MethodShape`, `PropertyShape`, … | Members and parameters |
| `AttributeShape` | An attribute and its arguments |
| `AssemblyShape` | The project itself, for attributes on the assembly |
| `CallShape`, `CreationShape`, … | Calls, `new` and other code inside method bodies |
| `TypeUseShape` | Places that name a type |
| `Shape<TModel>` | Types, members or attributes with a model, for a generator. `Select` makes it |
| `CallModels<TModel>` | The same for calls |
| `ShapeSet` | Several shapes and relations as one |

### Source

What a shape looks at: types, some kind of member, or the project itself, in this project or also in its references.

### Filter

A condition that says which symbols you mean, such as `Implementing` or `WithAttribute`. Symbols without it are skipped, and nothing is reported.

### Rule

Something that has to be true of every match. `Must…` reports an error, `Should…` a warning and `Could…` a suggestion.

### Match

A symbol that a shape looks at and that passes all its filters. It may still break rules.

### Counting rule

A rule about how many matches of another shape a symbol contains, or how many links it has: `MustHaveExactly`, `MustHaveAtLeast` and the like.

### Relation

How matches of one shape point at matches of another, such as an event that names an aggregate in an attribute. The end that holds the reference is the **source**, the other is the **target**.

### Model

What a generator needs to know about one match, as a record that compares by value.

### Rule IDs

The IDs that your users see for the built-in rules. `<ScribeRuleIds>SHOP9000</ScribeRuleIds>` turns `SCRIBE005` into `SHOP9005`.

### Code fix

An edit that the editor offers for a broken rule. The fixes come from the rules, through `Scribe.Fixes`.

---

## Output

### Marked method

A partial method without a body that the user marked with an attribute. `FillMarkedMethods` writes the body.

### Condition

Something about the user's project that decides whether a generator writes a file, such as a referenced package or a project setting.

### `@` before a type

In `global::Ns.@Type`, the `@` lets Quill shorten the reference and add its using. Quill never changes a reference without it.

---

## Text Emission

What you write generated code with.

### Quill

The fluent source builder at the heart of Scribe. Handles indentation, blank-line separation, using-directive collection, namespace resolution, and XML documentation.

```csharp
var q = new Quill();
q.FileNamespace("MyNamespace.Generated");
using (q.Block($"public sealed class {name}"))
{
    q.Line("// ...");
}

string source = q.Inscribe();
```

The `Inscribe()` method finalises the builder and returns the generated source. Every output ends with `// I HAVE SPOKEN`, unless the project turns the [header](#scribeheader) off.

### Template

A structured output scaffold used when the shape of the generated file is fixed but the contents vary. Cuts repetition when multiple generators emit near-identical file structures.

### Naming

Helpers for generated identifiers and text: converts between `PascalCase` and `kebab-case`, splits a name into words, and escapes string literals and names that are keywords.

### XmlDoc

Reads the summary and parameters from the doc comment of a Roslyn symbol, and cleans the text up for a generated member.

### WellKnownFqns

Constants for the full names of common types, such as `global::System.Guid`, for comparing with symbols.

### SyntaxPredicates

Ready-made filters for `CreateSyntaxProvider`, such as `IsPartialRecord`. They look at syntax only, so they are cheap.

### NamespaceWalker

Visits every type in a namespace and the namespaces below it, in the project alone or with its references.

### ScribeHeader

Assembly-level attribute (`[assembly: ScribeHeader("…")]`) that brands every generated file with a decorative page header. Quill finds it by itself. `<ScribeHeader>false</ScribeHeader>` in the project file turns the header and the closing line off.

---

## Build and Tooling

### Stubs

`netstandard2.0` polyfill types (`init`, `record`, `required`, nullable annotations) in `Stubs.cs`, each guarded by the framework version that added the real type. Analyzers must target `netstandard2.0` because the Roslyn compiler hosts them on .NET Framework-equivalent surfaces — these stubs let modern C# language features compile against that target.

### LocalDev

Scribe's build infrastructure for multi-repo local NuGet package development. A sentinel file activates props/targets that auto-pack on build, apply `-dev.<timestamp>` version suffixes, and generate a local NuGet source registration so sibling repos resolve newly-built packages without NuGet cache poisoning.

### BulletsForHumanity.Scribe.Sdk

The MSBuild SDK that configures analyzer/generator projects with zero boilerplate — sets the target framework, turns on the extra analyzer rules, adds the polyfills, and puts the DLLs in the right place of the package.

---

## Where to Read More

| About | Page |
| --- | --- |
| Shapes, rules, relations | [dsl.md](dsl.md) |
| Complete examples | [gallery.md](gallery.md) |
| Generators, marked methods, conditions, ready-made implementations | [writing-generators.md](writing-generators.md) |
| Quill | [quill-reference.md](quill-reference.md), [architecture-quill.md](architecture-quill.md) |
| Project settings, LocalDev | [project-setup.md](project-setup.md) |
| How the build files work | [architecture-infrastructure.md](architecture-infrastructure.md) |
