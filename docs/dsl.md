# The Shape DSL

**A query language for the C# declaration graph.**

**Audience:** anyone authoring an analyzer, source generator, or code fixer with Scribe. If you want term definitions, read the [Glossary](glossary.md). If you want design rationale and planned primitives, read [design-member-level-shapes.md](design-member-level-shapes.md). If you want the text-emission side (Quill, templates, naming), read [writing-generators.md](writing-generators.md). This document is about the *language* — how the pieces compose into a working query.

---

## What the DSL Is

Scribe's centre of gravity. A declarative language for describing:

- What shape a piece of source code should have.
- Which parts of it matter.
- What must be true at each part.
- What model to extract at the leaf.

The query is authored **once**. Three pipelines consume it:

- **Analyzer** — reports predicate failures as diagnostics.
- **Generator** — emits one output file per surviving row.
- **Ink (fixer)** — rewrites the source for each reported diagnostic.

Same query, three projections. That is the whole promise.

---

## The Central Insight

**The DSL is relational algebra over declarations.** Every piece maps onto a SQL/LINQ concept you already know:

| DSL concept | Relational equivalent |
| --- | --- |
| Shape | Relation (a filtered, projected stream of rows) |
| Focus | The row type at a given stage |
| Lens | Join (one-to-many navigation to a related relation) |
| Predicate | `WHERE` clause |
| Projection | `SELECT` — the terminal model |
| Violation | A constraint failure attached to a row |
| Disjunction (`OneOf`) | `UNION` of predicate trees |
| Quantifier (`All` / `Any` / `None`) | Aggregate predicates over a joined set |

Every framework-authoring problem that looks like *"given a type with attribute X whose type argument T must satisfy Y"* is one navigation + one predicate in this grammar. What used to be hundreds of lines of imperative Roslyn becomes a few lines of composed Shapes.

---

## The Four Building Blocks

Every Shape query is built from four kinds of pieces. They compose in the same grammar at every level of nesting.

### 1. Shape — the query

A filter-and-projection rooted at a specific focus. The entry point is `Stencil.ExposeAnyType()`, `Stencil.ExposeRecord()`, or a similar constructor. Each chained call adds to the same Shape and returns it.

```csharp
TypeShape things = Stencil.ExposeAnyType().Implementing(KnownFqns.IThing);
```

### 2. Focus — the position

Where the Shape is anchored in the symbol graph. Every Shape has exactly one focus type. Predicates and lenses are **focus-specific** — `MustBePartial` applies to a `TypeFocus`, `MustNotBeEmpty` applies to a `ConstructorArgFocus<string>`.

Seven focus types, covering every position in the C# symbol graph you can squiggle at:

`TypeFocus`, `AttributeFocus`, `TypeArgFocus`, `ConstructorArgFocus<T>`, `NamedArgFocus<T>`, `BaseTypeChainFocus`, `MemberFocus`.

See the [Glossary](glossary.md#focus) for what each one wraps.

### 3. Lens — the navigation

A one-to-many projection from one focus to another. `Lens<TSource, TTarget>` is a `Func<TSource, IEnumerable<TTarget>>` plus a location-propagation function that carries the destination's source span back to any violation reported there.

A lens is a `SelectMany`. You can chain any number of them. A deeply-nested query like *"for every type implementing X, for every `[Foo<T>]` attribute, `T` must implement Y"* is three lens hops.

### 4. Predicate & Projection — the leaves

Predicates are tests (`MustBePartial`, `MustImplement(fqn)`, `MustNotBeEmpty`, `Satisfy`…). A failing predicate becomes a **violation** with a diagnostic ID, message, and squiggle location.

Projection is the terminal `.Etch<TModel>(builder)` that produces the equatable `TModel` attached to the surviving row. The stream of `ShapedSymbol<TModel>` is what the consumer reads.

---

## Writing a Shape

Predicates chain on the type. A lens takes a callback that describes the position it leads to:

```csharp
Shape<ThingModel> thingShape =
    Stencil.ExposeAnyType()
        .Implementing(KnownFqns.IThing)
        .MustBePartial()
        .MustBeSealed()
        .Attributes(KnownFqns.Widget, min: 1, configure: widget => widget
            .GenericTypeArg(0, arg => arg
                .MustImplement(KnownFqns.IWidget)))
        .Etch<ThingModel>(static (in ShapeEtchContext ctx) => new ThingModel(ctx.Symbol.Name, ctx.Fqn));
```

A Shape over a single type also works as a query expression. `where` adds a check and `select` is the projection:

```csharp
Shape<ThingModel> thingShape =
    from thing in Stencil.ExposeRecord().MustBePartial()
    where thing.Fqn.StartsWith("Things.")
    select new ThingModel(thing.Symbol.Name, thing.Fqn);
```

A query with more than one `from` isn't supported. Use lens callbacks to move between positions.

---

### Filters and checks

A filter decides which types the Shape looks at. A check reports the ones that fail it.

| Filter: skips other types silently | Check: reports other types |
| --- | --- |
| `Implementing(name)` | `MustImplement(name)` |
| `WithAttribute(name)` | `MustHaveAttribute(name)` |
| `Matching(predicate)` | `Check(predicate, …)` |
| `Concrete()`: skips interfaces, abstract classes and static classes | |

`Where(predicate)` is a check, even though it reads like a filter in a query: it reports the types that fail.

Names are CLR metadata names, such as `MyApp.WidgetAttribute`, ``MyApp.KindAttribute`1`` for a generic type and `MyApp.Outer+Inner` for a nested one. If the type named in `MustImplement` or `MustExtend` doesn't exist in the compilation, the check can't run, and the analyzer reports `SCRIBE036`.

### Checks that return what they found

`Check` answers yes or no, so a message that names the offender has to search for it again. `CheckEach` returns the offenders instead. The search runs once, and each result is reported with its own message, location and code-fix data:

```csharp
Stencil.ExposeAnyType()
    .Implementing(KnownFqns.IThing)
    .Concrete()
    .CheckEach(
        find: static (type, _, _) => type.GetAttributes()
            .Where(static attribute => attribute.AttributeClass is { ContainingNamespace.Name: "Legacy" }),
        id: "WIDGET104",
        title: "Legacy attribute",
        message: "'{0}' uses the legacy attribute '{1}'",
        messageArgs: static (type, attribute) => EquatableArray.Create(type.Name, attribute.AttributeClass!.Name),
        location: static attribute => attribute.ApplicationSyntaxReference?.GetSyntax().GetLocation())
```

`ForEachMember` has the same form for members: pass a `find` that returns what is wrong with one member.

---

## Composition Rules

A small set of rules governs how the pieces fit together.

### Rule 1 — Navigation changes focus.

A lens applied to a `Shape<A>` produces a `Shape<B>`. All subsequent predicates and lenses are interpreted at the new focus. The `AsTypeShape()` lens is the re-entry point that lifts a `TypeArgFocus` back to a `TypeFocus`, enabling type-level predicates on a navigated type argument.

### Rule 2 — Presence constraints live on the lens.

Lenses that can return zero or more targets take optional `min` / `max` parameters:

```csharp
.Attributes(KnownFqns.Widget, min: 1, max: 3)
```

Without a `min`, a zero-hit lens silently passes (sub-Shape applies to zero rows — trivially true). With `min: 1`, an empty result becomes a violation. This is the *only* way to constrain presence — never bake it into predicates.

### Rule 3 — Disjunction wraps alternative Shapes.

`Stencil.OneOf(A, B, …)` passes if any alternative passes. When all fail, it reports one fused diagnostic that lists every unsatisfied expectation. Use this when a declaration may legitimately take one of several forms.

```csharp
Shape<ThingModel> shape = Stencil.OneOf(
        Stencil.ExposeRecordStruct().MustBeReadOnly(),
        Stencil.ExposeRecord().MustBeAbstract())
    .Etch<ThingModel>(static (in ShapeEtchContext ctx) => new ThingModel(ctx.Symbol.Name, ctx.Fqn));
```

### Rule 4 — Quantifiers express intent over lens output.

A lens takes a `quantifier` argument. `Quantifier.All` is the default. `Quantifier.Any` and `Quantifier.None` mean "at least one" and "none of". Reach for them when *which* sub-focus matches matters, or when you're testing for the absence of something.

### Rule 5 — Comparing two positions needs a custom check.

A lens callback sees only its own position. To compare two of them, such as *"the `[Handles<E>]` type argument on the handler must be the same event we came from"*, use `Check(...)` on the type and read both from its symbol. To match types across two Shapes by key, use a [Prism](glossary.md#prism).

### Rule 6 — The terminal is always a projection.

Every Shape ends with `.Etch<TModel>(…)`. Without a projection, the Shape has no leaf — no equatable output for the incremental pipeline to cache. `TModel` must be equatable (prefer records). Incremental caching depends on this.

---

## Materialisation — Three Consumers

A single Shape is handed to whichever consumer you need. Each consumer reads different parts of the same tree.

### `ToAnalyzer()`

Produces a `DiagnosticAnalyzer`. Reads every `ShapedSymbol.Violations` and reports each as a diagnostic at the focus's squiggle location. The projection is unused.

### `ToProvider(context)`

Produces an `IncrementalValuesProvider<ShapedSymbol<TModel>>` for use inside an `IIncrementalGenerator`. Each row carries the model, its location and its violations. Filter on `Violations` to skip types that break a rule.

A row includes its source position, so moving a type within its file re-runs whatever reads the row. End with `.Select((row, _) => row.Model)` after filtering, or use `ToModelProvider(context)` when you don't need the violations.

### Types from referenced projects

`ToProvider` and `ToModelProvider` see only the project being compiled. A Shape with an `Implementing` or `WithAttribute` filter can also read the projects and packages it references:

| Method | Models of |
| --- | --- |
| `ToReferencedModelProvider(context)` | matching types in references |
| `ToAllModelsProvider(context)` | those, then the project's own types, without duplicates |

Both return one `IncrementalValueProvider<EquatableArray<TModel>>`. References are read again only when one of them changes. Types the project can't access are left out, and checks don't run on referenced types. In the etch callback, `ctx.SemanticModel` is `null` for them, and `ctx.Compilation.Assembly` must not be read. Call each method once and share the result, because every call reads the references again.

For other steps that read only references, pass `ReferenceSetComparer.Instance` to `CompilationProvider.WithComparer`.

### Ink

Produces a `CodeFixProvider`. For each diagnostic the analyzer reports, Ink applies a fix — either a built-in `FixKind`, such as `AddPartialModifier` or `AddAttribute`, or a `FixKind.Custom` paired with a registered rewrite delegate.

### The three are independent.

You can ship any subset. An analyzer without fixers, a generator without an analyzer, or all three from one Shape. The query is authored once either way.

---

## A Complete Example

An analyzer and a generator from one Shape, for a generic `IThing` / `[Widget<T>("name")]` domain. This code is compiled and run by `DslDocumentationTests`.

```csharp
public sealed record ThingModel(string Name, string Fqn);

public static class ThingShape
{
    public static readonly Shape<ThingModel> Shape =
        Stencil.ExposeAnyType()
            .Implementing(KnownFqns.IThing)
            .MustBePartial()
            .MustBeSealed()
            .Attributes(
                KnownFqns.Widget,
                min: 1,
                presenceSpec: new DiagnosticSpec(Id: "WIDGET101"),
                configure: widget => widget
                    .GenericTypeArg(0, arg => arg
                        .MustImplement(KnownFqns.IWidget, new DiagnosticSpec(Id: "WIDGET102")))
                    .ConstructorArg<string>(0, name => name
                        .MustNotBeEmpty(new DiagnosticSpec(Id: "WIDGET103"))))
            .Etch<ThingModel>(static (in ShapeEtchContext ctx) => new ThingModel(ctx.Symbol.Name, ctx.Fqn));
}

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ThingAnalyzer : DiagnosticAnalyzer
{
    private readonly DiagnosticAnalyzer _shape = ThingShape.Shape.ToAnalyzer();

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => _shape.SupportedDiagnostics;

    public override void Initialize(AnalysisContext context) => _shape.Initialize(context);
}

[Generator]
public sealed class ThingGenerator : IIncrementalGenerator
{
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var things = ThingShape.Shape.ToProvider(context)
            .Where(static thing => thing.Violations.Count == 0)
            .Select(static (thing, _) => thing.Model);

        context.RegisterSourceOutput(things, static (spc, thing) =>
        {
            var q = new Quill();
            q.Line($"internal static class {thing.Name}Dispatcher;");
            spc.AddSource(thing.Fqn + ".g.cs", q.Inscribe());
        });
    }
}
```

The analyzer reports `WIDGET101` when there is no `[Widget<T>]`, `WIDGET102` on the type argument when it doesn't implement `IWidget`, and `WIDGET103` on an empty name. The generator emits code only for types that pass.

---

## Why It Works

Three properties make the DSL composable at any depth.

1. **Every focus is equatable.** Roslyn symbols are not stable across compilations; foci wrap them with identity derived from fully-qualified names plus syntax spans. The incremental pipeline can cache on focus equality.
2. **Every lens carries a location-propagation function.** Violations reported at a deeply-nested focus squiggle at the right source span without the query author having to pass locations manually.
3. **A Shape can be shared.** Every call returns a new Shape and leaves the old one alone, so variants can start from a common base, and one Shape in a `static readonly` field can serve an analyzer and a generator. A call whose result you drop has no effect.

The engine underneath is Roslyn's `IncrementalValuesProvider` plus equatable-value plumbing. The engine is already stable; the DSL is the surface that lets you author against it declaratively.

---

## Non-Goals

- **Operation-level and expression-level rules.** Shape is a language for *declaration* shape, not for validating the body of a method. Those belong in operation-walking analyzers.
- **Subsuming Prism under Lens.** Lens (structural) and Prism (keyed) are complementary, not redundant. A Lens walks a single symbol's structure along edges Roslyn already provides. A Prism joins two independent Shape streams by computed key — used for cross-assembly orphan diagnostics and cross-type composition (union bases ↔ variants, commands ↔ events) where no structural edge exists. Both coexist as first-class navigation primitives. See [Glossary: Prism](glossary.md#prism).
- **Hiding Roslyn.** Shape is a thin declarative layer over Roslyn, not a replacement. A `.Etch<TModel>(t => …)` builder has full access to the underlying `INamedTypeSymbol` when it needs to read something the DSL hasn't exposed yet.

---

## Related Documents

- [Glossary](glossary.md) — Term-by-term definitions of every concept used above.
- [design-member-level-shapes.md](design-member-level-shapes.md) — Design rationale, planned primitives, worked HierarchicalKey and Event Contract examples.
- [writing-generators.md](writing-generators.md) — The Transform → Register → Render pattern and Quill usage once you have the projected models.
- [quill-reference.md](quill-reference.md) — Quill API reference for the text-emission half of a generator.
