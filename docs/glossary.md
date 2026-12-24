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
| `CallShape`, `CreationShape` | Calls and `new` inside method bodies |
| `Shape<TModel>` | Any of these with a model, for a generator. `Select` makes it |
| `ShapeSet` | Several shapes and relations as one |

### Source

What a shape looks at: types or some kind of member, in this project or also in its references.

### Marker

A condition that says which symbols you mean, such as `Implementing` or `WithAttribute`. Symbols without it are skipped, and nothing is reported.

### Rule

Something that has to be true of every match. `Must…` reports an error, `Should…` a warning and `Could…` a suggestion.

### Match

A symbol that a shape looks at and that has all its markers. It may still break rules.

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

### Type marker

The `@` in `global::Ns.@Type`. Quill shortens a marked reference and adds its using. It never changes an unmarked one.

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

Naming-convention helpers for generated identifiers. Converts between cases (`PascalCase`, `camelCase`, `snake_case`), derives generated type names from source symbols, and escapes C# keywords.

### XmlDoc

XML documentation extraction and generation utilities. Reads doc comments off Roslyn symbols and re-emits them (escaped, aligned, wrapped) onto generated members.

### WellKnownFqns

Constants for fully-qualified type names of BCL types (`System.String`, `System.Collections.Generic.IEnumerable<T>`, etc.). Using constants avoids typos that silently break symbol lookups at compile time.

### SyntaxPredicates

Reusable predicate helpers for `ForAttributeWithMetadataName` and other syntax-level filters used inside `IncrementalGenerator` pipelines. Stable equality, cheap to evaluate.

### NamespaceWalker

Utility for walking namespace hierarchies in syntax trees. Resolves `using` directives, emits them with `global::` prefixes, and short-circuits `using` collapse where safe.

### ScribeHeader

Assembly-level attribute (`[assembly: ScribeHeader("…")]`) that brands every generated file with a decorative page header. Quill finds it by itself. `<ScribeHeader>false</ScribeHeader>` in the project file turns the header and the closing line off.

---

## Build and Tooling

### Stubs

`netstandard2.0` polyfill types (`init`, `record`, `required`, nullable annotations) in `Stubs.cs`, each guarded by the framework version that added the real type. Analyzers must target `netstandard2.0` because the Roslyn compiler hosts them on .NET Framework-equivalent surfaces — these stubs let modern C# language features compile against that target.

### LocalDev

Scribe's build infrastructure for multi-repo local NuGet package development. A sentinel file activates props/targets that auto-pack on build, apply `-dev.<timestamp>` version suffixes, and generate a local NuGet source registration so sibling repos resolve newly-built packages without NuGet cache poisoning.

### BulletsForHumanity.Scribe.Sdk

The MSBuild SDK that configures analyzer/generator projects with zero boilerplate — sets the correct target framework, adds Roslyn references, enforces analyzer rules, and wires `EnforceExtendedAnalyzerRules`.

---

## Where to Read More

| About | Page |
| --- | --- |
| Shapes, rules, relations | [dsl.md](dsl.md) |
| Generators, marked methods, conditions | [writing-generators.md](writing-generators.md) |
| Quill | [quill-reference.md](quill-reference.md), [architecture-quill.md](architecture-quill.md) |
| Project settings, LocalDev | [project-setup.md](project-setup.md) |
| How the build files work | [architecture-infrastructure.md](architecture-infrastructure.md) |
