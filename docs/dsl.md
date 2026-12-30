# The Shape DSL

A shape describes some of the code in a project: which types or members you mean, and what has to be true of them. You write it once. Scribe turns it into an analyzer, code fixes and the input of a generator.

Terms are in the [Glossary](glossary.md). For writing the generated code, see [Writing Generators](writing-generators.md). For complete examples, see the [Gallery](gallery.md).

The C# examples on this page belong to one library, for commands, events and their handlers. `DslDocumentationTests` compiles and runs them together.

---

## A first shape

```csharp
[ScribeRules]
public static class WidgetRules
{
    public static readonly TypeShape Widget =
        Stencil.Types()                   // what to look at
            .Implementing("Shop.IWidget") // which of them
            .MustBeSealed()               // what must be true
            .ShouldBePublic();            // what should be true
}
```

`[ScribeRules]` makes Scribe write the analyzer, `WidgetRulesAnalyzer`. If the project also references [`Scribe.Fixes`](../Scribe.Fixes/README.md), it writes `WidgetRulesFixes` too, also for rules in a project it references. That offers to add `sealed` in the editor.

A shape has three parts:

| Part | Methods | A symbol that doesn't fit |
| --- | --- | --- |
| **Source**: what to look at | `Stencil.Types()`, `Stencil.Methods()`, … | |
| **Filter**: which of them you mean | `Implementing`, `WithAttribute`, `Named`, … | is skipped, silently |
| **Rule**: what they have to look like | `Must…`, `Should…`, `Could…` | is reported |

Every call returns a new shape and leaves the old one as it was. A shape can be shared, and a call whose result you drop does nothing.

Everything in the `Scribe` package is in the namespace `Scribe`.

---

## Source

| Start | Matches |
| --- | --- |
| `Stencil.Types()` | Classes, records, structs, interfaces, enums and delegates |
| `Stencil.Methods()`, `Constructors()`, `Operators()`, `Conversions()` | Those methods |
| `Stencil.Properties()`, `Indexers()`, `Fields()`, `EnumMembers()`, `Events()` | Those members |
| `Stencil.Members()` | Any member |
| `Stencil.Parameters()`, `TypeParameters()` | Parameters, of anything that has them except lambdas and local functions |
| `Stencil.Calls()`, `Creations()`, `Reads()`, `Throws()` and others | Code inside methods, see [What code does](#what-code-does) |
| `Stencil.TypeUses()` | Every place that names a type, see [Where a type is named](#where-a-type-is-named) |
| `Stencil.Attribute(name)` | One attribute, see [Attributes](#attributes) |
| `Stencil.Assembly()` | The project itself, see [Attributes on the project](#attributes-on-the-project) |

A shape looks at the project that is being compiled. `IncludingReferences()` adds the projects and packages it references. Only generators use that: an analyzer never reports on code that is already compiled.

---

## Filters

| On | Filters |
| --- | --- |
| Every type and member | `WithAttribute`, `Named`, `InNamespace`, `Matching`, `Having` |
| Types | `Implementing`, `DerivedFrom`, `InheritingFrom`, `OfKind`, `Concrete`, `NestedIn`, `MatchingAnyOf` |
| Members | `DeclaredIn`, `Static`, `Instance`, `Overriding`, `WithVisibility` |
| Methods, and what has a type | `Returning`, `OfType` |
| The project | `WithAttribute`, `Matching`, `Having` |

`Named` and `InNamespace` take a regular expression. `Matching` takes any condition you write yourself.

Types are named by their metadata name: `Shop.Widget`, ``Shop.Handler`1`` for a generic type, and `Shop.Outer+Inner` for a nested one.

`Implementing` and `DerivedFrom` need the name of the base type. When you only know what it looks like, such as the attribute that your users put on it, describe it with a shape:

```csharp
private static readonly TypeShape s_polymorphic =
    Stencil.Types().WithAttribute("Shop.PolymorphicAttribute").CalledA("polymorphic type");

public static readonly TypeShape Subtype =
    Stencil.Types().InheritingFrom(s_polymorphic).Concrete().MustBeSealed("SHOP1023");
```

`InheritingFrom` covers classes and interfaces, and every type further down. To know which base type it was, see [Subtypes of a marked type](#subtypes-of-a-marked-type).

Put the kind of type in a rule, not in a filter. `OfKind(TypeKinds.Record)` skips a class that implements `IEvent`, so nobody hears about the mistake. `MustBeRecord()` reports it:

```csharp
public static readonly TypeShape Event =
    Stencil.Types().Implementing("Shop.IEvent").MustBeRecord().MustBeSealed().CalledA("event");
```

`CalledA` sets what messages call a match, and nothing else: an event with another name still counts. Without it they describe the filters. A rule about the name is `MustBeNamed`.

---

## Rules

The first word says how serious it is:

| Starts with | Reports |
| --- | --- |
| `Must` | An error |
| `Should` | A warning |
| `Could` | A suggestion |

There are rules for modifiers, visibility, kinds, names, namespaces, base types, interfaces, attributes, return types, parameters and accessors. The editor lists them after `Must`.

Each rule has an ID, such as `SCRIBE005`. `<ScribeRuleIds>` in the project file says which IDs your users see instead. It is the first of 1,000 IDs that you reserve for Scribe, and it ends in `000`:

| Setting | `MustBeSealed` reports | Reserved for Scribe |
| --- | --- | --- |
| `SHOP9000` | `SHOP9005` | `SHOP9000` to `SHOP9999` |
| `SHOP0000` | `SHOP0005` | `SHOP0000` to `SHOP0999` |
| `SHOP000` | `SHOP005` | `SHOP000` to `SHOP999`, so every ID with three digits |

Every other ID is yours. `SCRIBE905` warns when you give a rule an ID from the reserved range, even if no built-in rule has that number yet. A later version of Scribe may use it. `SCRIBE906` stops the build when an ID or the setting has a form that the compiler refuses, because your rules would only fail later, in your users' projects. `SCRIBE907` does the same for a pattern that isn't a regular expression, an empty name and an impossible count. It sees only constants. `SCRIBE908` catches the rest, whatever the reason: after compiling your project, the build loads its analyzers and generators once, the way a user's compiler would, and stops when one can't be created. A usual cause is a rule that uses a field declared further down in the class, because C# sets static fields from top to bottom. If your project references a newer `Microsoft.CodeAnalysis` than your .NET SDK has, the compiler loads nothing of it, so you get a warning instead. The check takes about half a second after each change. `<ScribeCheckRules>false</ScribeCheckRules>` turns it off.

An analyzer that `[ScribeRules]` generates also tells the user why its rules are missing. When you write the class yourself, pass a function for the same effect: `ShapeAnalyzer(static () => WidgetRules.All)`.

Two rules may share an ID when they belong together, such as the right name and the right place of a handler. Users can then only turn them off together.

| Numbers | Rules about |
| --- | --- |
| 1 to 99 | Types |
| 100 to 199 | Members, parameters and type parameters |
| 200 to 299 | Attributes |
| 300 to 399 | Counting and relations |
| 400 to 489 | What code does |
| 490 to 499 | The shape itself |

A rule about a modifier that is missing or wrong points at the modifiers or the keyword, such as `class`. Most others point at the name. A rule about an argument, parameter or link points at exactly that.

To change one rule, pass the ID, or the ID and a message. A `DiagnosticSpec` also changes the severity, the place that is reported and the code fix. In a message, `{0}` is usually the name of the match:

```csharp
public static readonly TypeShape Command =
    Stencil.Types()
        .Implementing("Shop.ICommand")
        .MustBeSealed("SHOP1000")
        .MustBeNamed("Command$", "SHOP1001", "Name '{0}' has to end with Command")
        .CalledA("command");
```

### Your own rules

`Check` takes a condition. `CheckEach` returns everything that is wrong, and reports each at its own place:

```csharp
public static readonly TypeShape ImmutableEvent =
    Stencil.Types().Implementing("Shop.IEvent").CheckEach(
        find: static (type, _, _) => type.GetMembers().OfType<IPropertySymbol>()
            .Where(static property => property.SetMethod is { IsInitOnly: false }),
        id: "SHOP1002",
        title: "Events don't change",
        message: "'{0}.{1}' must not have a setter",
        messageArgs: static (type, property) => EquatableArray.Create(type.Name, property.Name),
        location: static property => property.Locations[0]);
```

Both also work on shapes for [what code does](#what-code-does). There the functions get the operation, such as the call. `Check` also gets the member around it.

### Rules for some matches

`When` adds rules that hold only for the matches with a filter:

```csharp
public static readonly TypeShape Query =
    Stencil.Types().Implementing("Shop.IQuery").When(
        it => it.OfKind(TypeKinds.Class | TypeKinds.Record),
        then => then.MustBeSealed("SHOP1003"),
        otherwise => otherwise.MustBeReadOnly("SHOP1004"));
```

`Stencil.OneOf(a, b)` accepts a type that follows the rules of any of the shapes, and reports once, with what each one is missing, when it follows none.

---

## What a type contains

Shapes of members say what a type must have. The same words work for methods, properties, constructors, nested types, parameters, and anything else a symbol contains:

| Rule | Means |
| --- | --- |
| `MustHaveExactly(1, a)` | One, not more or less |
| `MustHaveAtLeast(1, a)` | One or more |
| `MustHaveAtMost(1, a)` | None or one |
| `MustHaveBetween(1, 3, a)` | One to three |
| `MustHaveAll(a, b)` | At least one of each |
| `MustNotHave(a)` | None |

With several shapes, the counting rules count matches of any of them. So `MustHaveExactly(1, a, b)` means one of the two, never both:

```csharp
private static readonly MethodShape s_handle = Stencil.Methods().Named("^Handle$").CalledA("Handle method");

private static readonly MethodShape s_handleAsync =
    Stencil.Methods().Named("^HandleAsync$").Returning("System.Threading.Tasks.Task").CalledA("HandleAsync method")
        .FixByAdding(static _ => "public global::System.Threading.Tasks.Task HandleAsync() => throw new global::System.NotImplementedException();");

public static readonly TypeShape Handler =
    Stencil.Types()
        .DerivedFrom("Shop.Handler`1")
        .Concrete()
        .MustHaveExactly(1, s_handleAsync, s_handle, "SHOP1005")
        .CalledA("handler");
```

`FixByAdding` lets a code fix write the missing member. Like everywhere, the ID goes last. With more than four shapes, put them in brackets.

A member shape can also have rules of its own. `DeclaredIn` skips other places, and `MustBeDeclaredIn` reports them:

```csharp
public static readonly MethodShape Applies =
    Stencil.Methods()
        .WithAttribute("Shop.AppliesAttribute`1")
        .MustBeDeclaredIn(Stencil.Types().Implementing("Shop.IAggregate").CalledA("aggregate"), "SHOP1006")
        .MustReturn("void", "SHOP1007");
```

`Having(a)` is the filter form: only types that contain a match of `a`.

### What belongs next to a type

`MustBeAccompaniedBy` asks for a match of another shape in the same namespace, with a name that follows from this type:

```csharp
private static readonly TypeShape s_key = Stencil.Types().OfKind(TypeKinds.RecordStruct).Implementing("Shop.IKey").CalledA("key");

public static readonly TypeShape Aggregate =
    Stencil.Types()
        .Implementing("Shop.IAggregate")
        .MustBeAccompaniedBy(s_key, named: static type => type.Name + "Key", "SHOP1019");
```

So `Order` needs an `OrderKey`, a record struct that implements `IKey`. The code fix creates it. Where the function returns `null`, nothing is needed.

### What a type must not use

`MustNotUse` keeps two groups of types apart, such as the layers of an app:

```csharp
private static readonly TypeShape s_storage = Stencil.Types().InNamespace(@"^Shop\.Storage(\.|$)");

public static readonly TypeShape Domain =
    Stencil.Types().InNamespace(@"^Shop\.Domain(\.|$)").CalledA("domain type").MustNotUse(s_storage, "SHOP1027");
```

It reports each place in the code of a domain type that

- **names a storage type**, in a signature, a base list, an attribute, a type argument or a method body, also through an alias such as `using Stores = List<Store>`, or
- **uses a member of one**, also where the type isn't written: `Save` in `Locator.Find().Save()`, or an extension method.

A value that is only passed on doesn't count, as in `Keep(Locator.Find())`, and neither do operators, `using` directives and documentation comments. The code of a nested type belongs to the type around it, and a type may always use itself and what is nested in it.

In your own message, `{0}` is the type and `{1}` what it uses, such as `Database` or `Database.Save`. To forbid one kind of use, or to allow it in some methods, start from the use instead: `Stencil.TypeUses()`, `Calls()` and the others under [What code does](#what-code-does).

---

## Attributes

Describe an attribute once and use it on any shape:

```csharp
private static readonly AttributeShape s_table = Stencil.Attribute("Shop.TableAttribute`1")
    .TypeArgumentMustBe(0, Stencil.Types().Implementing("Shop.IKey"), "SHOP1008")
    .ArgumentMustNotBeEmpty(0, "SHOP1009");

public static readonly TypeShape Table =
    Stencil.Types().Implementing("Shop.ITable").MustHaveAttribute(s_table, "SHOP1010");
```

`WithAttribute(s_table)` uses it as a filter and checks the arguments too. The rules about arguments point at the argument.

### Attributes on the project

Some libraries are set up with an attribute on the whole project, such as `[assembly: GenerateConverters(Namespace = "Shop.Json")]`. `Stencil.Assembly()` matches the project when it has the attribute:

```csharp
private static readonly AttributeShape s_converters =
    Stencil.Attribute("Shop.GenerateConvertersAttribute").ArgumentMustMatch("Namespace", @"^\w+(\.\w+)*$", "SHOP1024");

public static readonly AssemblyShape Converters = Stencil.Assembly().WithAttribute(s_converters);
```

`Check` and `CheckEach` add rules of your own. They report at the attribute. Without `WithAttribute`, there is no place in a file to point at, so the diagnostic belongs to the project. For a generator, see [Settings from the project](#settings-from-the-project).

---

## Relations

A relation says how one shape points at another: through an attribute, a base type, an interface, a parameter, a return type or the type around it.

```csharp
public static readonly Relation Handles =
    Handler.RelatedTo(Command, via => via.BaseType("Shop.Handler`1").TypeArgument(0));
```

Relations count like members, from either end. Rules about the link itself go on the relation:

```csharp
public static readonly TypeShape HandledCommand =
    Command.MustHaveExactly(1, Handles, "SHOP1011");

public static readonly Relation HandlerPlacement =
    Handles.SourceMustBeNestedInTarget("SHOP1012");
```

| Rule on a relation | Means |
| --- | --- |
| `TargetMustMatch()` | What is named has to match the target shape. Otherwise the reference is reported |
| `TargetMustPointBack(other)` | The target has to point back |
| `SourceMustBeNestedInTarget()`, `TargetMustBeNestedInSource()` | One sits inside the other |
| `MustNotRepeat()` | No target twice from the same source. With several paths, that also means only one of these attributes for each target |
| `MustNotLoop()` | The links never lead back to the start |
| `MustBeNamed(target => …)` | The name follows from the target |
| `Check((source, target) => …)` | Your own condition for the two |

`via.AnyBaseType()` links a type to every base class and interface that matches the target, however far up.

`Stencil.Assembly()` can be the source too, for an attribute such as `[assembly: Register(typeof(Order))]`. Give it a name, so that messages say what is missing:

```csharp
private static readonly TypeShape s_service = Stencil.Types().Implementing("Shop.IService").CalledA("service");

public static readonly Relation Registers =
    Stencil.Assembly().CalledA("registration")
        .RelatedTo(s_service, via => via.Attribute("Shop.RegisterAttribute").Argument(0))
        .MustNotRepeat("SHOP1025");

public static readonly TypeShape Service = s_service.MustHaveExactly(1, Registers, "SHOP1026");
```

The project is one source, however many attributes it has. So `MustHaveExactly(1, Registers)` finds a service that isn't registered, and `MustNotRepeat` one that is registered twice.

`Through` is for a link that starts at a member. Here an event names the aggregate that applies it, and a method of that aggregate has to name the event:

```csharp
private static readonly TypeShape s_aggregate = Stencil.Types().Implementing("Shop.IAggregate").CalledA("aggregate");

private static readonly Relation s_applies =
    s_aggregate
        .Through(Stencil.Methods().WithAttribute("Shop.AppliesAttribute`1"))
        .RelatedTo(Event, via => via.Attribute("Shop.AppliesAttribute`1").TypeArgument(0));

public static readonly Relation AppliedBy =
    Event.RelatedTo(s_aggregate, via => via.Attribute("Shop.AppliedByAttribute`1").TypeArgument(0))
        .TargetMustMatch("SHOP1013")
        .TargetMustPointBack(s_applies, "SHOP1014");
```

Keep a shape that takes part in a relation in a field, and build on that field: `Command.Concrete()` still has the relations of `Command`. Two shapes that merely look the same aren't connected.

In a generator, `Handles.ToProvider(context, …)` gives you the linked pairs.

### In an analyzer of your own

Some rules need more than a shape can say. The shapes can still find the types for them:

| Call | Returns |
| --- | --- |
| `Command.IsMatch(symbol, compilation)` | Whether the filters match |
| `Command.FindIn(compilation)` | Every match in the project. After `IncludingReferences()`, the ones in references too |
| `Handles.TargetsOf(handler, compilation)` | The commands of a handler |
| `Handles.SourcesOf(command, compilation)` | The handlers of a command |

The project is searched once for each compilation, so you can ask as often as you like.

---

## What code does

These match code inside method bodies and initializers:

| Start | Matches | Narrow it with |
| --- | --- | --- |
| `Stencil.Calls()` | Method calls | `On`, `Named`, `Of`, `Ignored` |
| `Stencil.MethodReferences()` | Methods passed on without a call, as in `Action save = store.Save` | `On`, `Named`, `Of` |
| `Stencil.Reads()`, `Writes()` | Uses of properties and fields. `x.Count += 1` is both | `On`, `Named`, `Of` |
| `Stencil.Creations()` | `new` | `Of` |
| `Stencil.Defaults()` | `default`, `default(T)`, and `new T()` of a struct without such a constructor. Not when it is compared with, or goes into an `out` parameter | `Of` |
| `Stencil.Withs()` | `with { }` | `Of` |
| `Stencil.Throws()` | `throw` with an exception, not a bare `throw;` | `Of` |
| `Stencil.TypeOfs()` | `typeof` | `Of` |
| `Stencil.Awaits()` | `await`, `await foreach` and `await using` | |
| `Stencil.Lambdas()` | Lambdas and anonymous methods | `Async`, `ReturningVoid`, `PassedTo` |
| `Stencil.LocalFunctions()` | Local functions | `Async`, `ReturningVoid`, `Named` |

`Inside`, `NotInside`, `Always`, `Sometimes` and `Matching` work on all of them.

```csharp
public static readonly CallShape Save =
    Stencil.Calls().On("Shop.Store").Named("^Save$").MustBeInside(Handler, "SHOP1015");

public static readonly AccessShape Clock =
    Stencil.Reads().On("System.DateTime").Named("^(Utc)?Now$").MustNotExist("SHOP1016");

public static readonly ThrowShape VagueError =
    Stencil.Throws().Of("System.Exception").ShouldNotExist("SHOP1017");

public static readonly LambdaShape LostError =
    Stencil.Lambdas().Async().ReturningVoid().MustNotExist("SHOP1018");
```

`Ignored()` finds calls whose result nobody uses. `_ = Save();` counts as using it, `await SaveAsync();` doesn't, unless the task has no result.

| Rule | Means |
| --- | --- |
| `MustNotExist()` | Never do this |
| `MustBeInside(shape)` | Only do this inside a match of the shape |
| `MustBeDeclaredThrough(relations)` | The created type, or the type that a call returns, has to be declared by the type around the code, through these relations. A `void` call passes |
| `MustNotBeDeclaredThrough(relations)` | The opposite: this declaration is the wrong one |
| `MustBeStatic()`, `MustNotBeAsync()` | For lambdas and local functions |

`Sometimes()` looks at what a method can also get around, because it happens in one branch of an `if`, `switch`, `??` or `catch` and not in the others, or after an early `return`. `Always()` looks at the rest, which includes what both sides of an `if` or every arm of a `switch` do. Together with a relation, they check that a declaration tells the truth. This one finds an event that is declared as certain and only created in some cases:

```csharp
public static readonly Relation Raises =
    Command.RelatedTo(Event, via => via.Attribute("Shop.RaisesAttribute`1").TypeArgument(0));

public static readonly CreationShape OnlySometimes =
    Stencil.Creations().Of(Event).Sometimes().ShouldNotBeDeclaredThrough([Handles, Raises], "SHOP1020");
```

Where a declaration is missing, the code fix adds the attribute. If that attribute needs more than the type, say what to write:

```csharp
public static readonly Relation MayRaise = Command.RelatedTo(
    Event, via => via.Attribute("Shop.MayRaiseAttribute`1").TypeArgument(0).FixWithArguments("\"when \""));
```

An early `return` counts as a way around everything after it. A way that ends in `throw` doesn't count, and a local function counts where it is called. A loop or a lambda counts as if it ran. A `catch` counts as another way on from the end of its `try`: when it returns, everything after the `try` can be left out, but nothing inside of it.

`On` and `NotInside` take several types or shapes, and any of them will do. `On("Shop.IStore")` means the members that `IStore` has. `On(Store)` with a shape means every member of the types that match, such as a static `Create` of each type that implements an interface.

In your own messages, `{0}` is what is used. For calls and other uses of a member, another argument is the type it is used on: `{1}` for `MustNotExist`, `{2}` for the others. In the rules about declarations, `{3}` is the type that has the declaration. So `"'{1}.{0}' writes directly"` becomes `'Store.Save' writes directly`.

These rules see one place at a time and don't follow values through a method.

### Where a type is named

`Stencil.TypeUses()` finds a type wherever its name is written: in a signature, a base list, an attribute, a type argument, a local variable or an alias. The rules are the ones from above:

```csharp
public static readonly TypeUseShape OldList =
    Stencil.TypeUses().Of("System.Collections.ArrayList").MustNotExist("SHOP1021");
```

- **Every name counts for itself.** `List<Order>` uses `List` and `Order`. So does an alias for it, at each place that uses the alias.
- **Only what is written counts.** `var`, and a value that merely has the type, don't. Neither do documentation comments, `int?` for `Nullable<int>` or `(int, int)` for `ValueTuple`.
- **A `using` is outside of every type**, also when it stands in a namespace. So `NotInside` with a type shape doesn't exclude it.
- **`Of` with names is fast**, because Scribe skips every other name without looking it up. For types with a keyword, such as `string`, it looks up that keyword too. `Of(shape)`, and `Matching` without `Of`, have to look up every name in the project.

In `Matching`, `Check` and `CheckEach`, you get the `Type` with its type arguments, and the `Syntax` for the place:

```csharp
public static readonly TypeUseShape NestedTask =
    Stencil.TypeUses().Of("System.Threading.Tasks.Task`1")
        .Matching(static use => use.Type.TypeArguments[0].Name == "Task")
        .ShouldNotExist("SHOP1022", "A task inside a task is easy to forget to await");
```

---

## Shipping the rules

`[ScribeRules]` covers every static field and property that isn't private. A shape brings the rules of the shape it was built from. When both are there, as with `Command` and `HandledCommand`, Scribe reports the shared rules once.

To write one of the generated classes yourself, declare a class with its name, and Scribe leaves it out:

```csharp
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ShopRulesAnalyzer() : ShapeAnalyzer(
    ShopRules.Event, ShopRules.Command, ShopRules.ImmutableEvent, ShopRules.Query, ShopRules.Handler, ShopRules.Applies,
    ShopRules.Aggregate, ShopRules.Table, ShopRules.HandledCommand, ShopRules.HandlerPlacement, ShopRules.AppliedBy,
    ShopRules.Save, ShopRules.Clock, ShopRules.VagueError, ShopRules.LostError, ShopRules.OnlySometimes,
    ShopRules.OldList, ShopRules.NestedTask, ShopRules.Subtype, ShopRules.Converters,
    ShopRules.Registers, ShopRules.Service, ShopRules.Domain);
```

The code fixes work the same way, with `ShapeCodeFixProvider`. See [Scribe.Fixes](../Scribe.Fixes/README.md) for what they can fix and how to add your own.

---

## Generating code

`Select` ends a shape with a model: what the generator needs to know about one match. The model must compare by value, so use a record with strings and `EquatableArray`, and never keep a Roslyn symbol in it.

```csharp
public sealed record EventModel(string Name, string FileName);

[Generator(LanguageNames.CSharp)]
public sealed class EventGenerator : IIncrementalGenerator
{
    private static readonly Shape<EventModel> s_events =
        ShopRules.Event.Select<EventModel>(static found => new EventModel(found.Name, found.FileName));

    public void Initialize(IncrementalGeneratorInitializationContext context) =>
        context.RegisterSourceOutput(s_events.ToProvider(context), static (output, model) =>
        {
            var quill = new Quill();
            quill.Line($"internal static class {model.Name}Info;");
            output.AddSource(model.FileName + ".g.cs", quill.Inscribe());
        });
}
```

`found` has the names a generator needs. `Name` is the short one. `Fqn` is for generated code: it starts with `global::`, so it works in any namespace. `FileName` is safe to pass to `AddSource`, also for a generic type. `Symbol` has everything else.

| Method | Returns |
| --- | --- |
| `ToProvider(context)` | The models, one by one. Use this when each match gets its own file |
| `ToCollectedProvider(context)` | All models in one list. Also has the matches in references, with `IncludingReferences()` |
| `ToReferencedProvider(context)` | Only the matches in references |
| `ToProviderWithLocations(context)` | Models with their location and what is wrong with them |

The first three leave rules alone: a type that breaks one still gets its code. That is usually right, because missing code causes errors that hide the real one.

There is one exception. When your code adds a second part to a type and the user forgot `partial`, the compiler reports CS0260 and throws away everything that analyzers found, also your `MustBePartial`. Let the generator report the rule itself:

```text
s_events.ReportMissingPartial(context);
```

The user then gets your message in the build, also for a type around a nested one that isn't `partial`. An editor runs analyzers as well, so there it can appear twice. `Implement` has its own error for this.

To skip broken types, take `ToProviderWithLocations` and filter on `HasErrors`, which ignores warnings. It runs again whenever a line moves, so go back to the model right after it:

```csharp
[Generator(LanguageNames.CSharp)]
public sealed class StrictEventGenerator : IIncrementalGenerator
{
    private static readonly Shape<EventModel> s_events =
        ShopRules.Event.Select<EventModel>(static found => new EventModel(found.Name, found.FileName));

    public void Initialize(IncrementalGeneratorInitializationContext context) =>
        context.RegisterSourceOutput(
            s_events.ToProviderWithLocations(context)
                .Where(static found => !found.HasErrors)
                .Select(static (found, _) => found.Model),
            static (output, model) => output.AddSource(model.FileName + ".strict.g.cs", $"// {model.Name}"));
}
```

### Subtypes of a marked type

A generator for `[Polymorphic]` needs every subtype of each marked type. A relation gives you the pairs, and you group them:

```csharp
public sealed record SubtypeModel(string Base, string Name);

[Generator(LanguageNames.CSharp)]
public sealed class SubtypeGenerator : IIncrementalGenerator
{
    private static readonly Relation s_subtypes = Stencil.Types().Concrete().RelatedTo(
        Stencil.Types().WithAttribute("Shop.PolymorphicAttribute"), via => via.AnyBaseType());

    public void Initialize(IncrementalGeneratorInitializationContext context) =>
        context.RegisterSourceOutput(
            s_subtypes.ToProvider(context, static (type, marked) => new SubtypeModel(marked.Name, type.Name))
                .Collect()
                .SelectMany(static (pairs, _) => pairs
                    .GroupBy(static pair => pair.Base, static pair => pair.Name)
                    .Select(static types => (Base: types.Key, Names: EquatableArray.From(types)))),
            static (output, found) =>
                output.AddSource(found.Base + ".Subtypes.g.cs", $"// {string.Join(", ", found.Names)}"));
}
```

- **Only what changed is written again.** After grouping, each marked type has a value of its own. A new subtype changes one file.
- **A type with two marked base types** is in two pairs. To forbid that, count: `MustHaveAtMost(1, s_subtypes)`.
- **A generic base** is one target, `Handler<T>`, also when a type implements both `Handler<A>` and `Handler<B>`. Which ones it implements is in the subtype's own `AllInterfaces` and `BaseType`.
- **A marked type without subtypes** is in no pair. When you need those too, select them with a shape of their own.
- **`IncludingReferences()`** on the first shape adds subtypes from referenced projects. Marked types in references are always found.

### Settings from the project

`Select` works on `Stencil.Assembly()` as well. `ToCollectedProvider` then has one model, or none when the project doesn't have the attribute. `Combine` puts it next to the matches of another shape:

```csharp
public sealed record ConverterSettings(string Namespace);

[Generator(LanguageNames.CSharp)]
public sealed class ConverterGenerator : IIncrementalGenerator
{
    private static readonly Shape<ConverterSettings> s_settings =
        Stencil.Assembly().WithAttribute("Shop.GenerateConvertersAttribute")
            .Select<ConverterSettings>(static project => new ConverterSettings(project.Attribute.Named("Namespace", project.Name)!));

    private static readonly Shape<string> s_keys =
        Stencil.Types().Implementing("Shop.IKey").IncludingReferences().Select<string>(static found => found.Fqn);

    public void Initialize(IncrementalGeneratorInitializationContext context) =>
        context.RegisterSourceOutput(
            s_settings.ToProvider(context).Combine(s_keys.ToCollectedProvider(context)),
            static (output, found) => output.AddSource(
                "Converters.g.cs", $"// {found.Left.Namespace}: {string.Join(", ", found.Right)}"));
}
```

Starting from the settings writes one file, and nothing without the attribute. To write one file for each key, start from the keys: `s_keys.ToProvider(context).Combine(s_settings.ToCollectedProvider(context))`.

When an attribute can be there several times, `Attribute` reads the first one. All of them are in `project.Symbol.GetAttributes()`. To only ask whether an attribute is there, use [`Condition.AssemblyHas`](writing-generators.md#output-that-depends-on-the-project).

### From calls

A generator can also start from calls, for example to write down every route that an app registers:

```csharp
[Generator(LanguageNames.CSharp)]
public sealed class RouteGenerator : IIncrementalGenerator
{
    private static readonly CallModels<string> s_routes =
        Stencil.Calls().On("Shop.Router").Named("^Map$")
            .Select(static found => found.Call.Arguments[0].Value.ConstantValue.Value as string ?? "");

    public void Initialize(IncrementalGeneratorInitializationContext context) =>
        context.RegisterSourceOutput(s_routes.ToCollectedProvider(context), static (output, routes) =>
            output.AddSource("Routes.g.cs", $"// {string.Join(", ", routes)}"));
}
```

`found.Call` is the call with its arguments, and `found.Container` the member it is in. `ToCollectedProvider` lists equal models once. Calls that build on each other come in the order they run, as in `app.Map("/a").Map("/b")` and `(app = app.Map("/a")).Map("/b")`.

Always add `Named`. The meaning of a call can depend on any file, so Scribe has to look at the calls again after every edit, and the name lets it skip most of them. Reading one call takes Roslyn about a third of a millisecond, so a name that thousands of calls share still makes typing slower.

### Speed

`WithAttribute` is the fastest filter, because Roslyn has an index of attributes. For `Implementing` and `DerivedFrom`, Scribe first compares names in the source and looks up only the likely types. `InheritingFrom` and `AnyBaseType` do the same, when the shape of the base has one of these filters. A shape without any of them looks at every type after every edit. More in [Keeping It Fast](writing-generators.md#keeping-it-fast).

For code that goes into a method the user marked, for output that depends on a package or a project setting, and for ready-made parsing, comparison and JSON, see [Writing Generators](writing-generators.md#filling-a-marked-method).

---

## What it doesn't do

- **Look into other projects of the solution.** An analyzer sees the project that is being compiled and the declarations in its references. Counting rules only count what is in the project.
- **Follow data through a method.** Rules about code look at one place at a time. Anything more needs an [analyzer of your own](#in-an-analyzer-of-your-own).
- **Hide Roslyn.** `Matching`, `Check` and `Select` give you the symbol, so you can always read what the DSL doesn't cover.
