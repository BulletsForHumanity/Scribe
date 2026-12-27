# Scribe.Fixes

Code fixes for the rules you write with [Scribe](https://github.com/BulletsForHumanity/Scribe) shapes.

```xml
<PackageReference Include="BulletsForHumanity.Scribe.Fixes" Version="…" PrivateAssets="all" />
<PackageReference Include="Microsoft.CodeAnalysis.CSharp.Workspaces" Version="4.8.0" PrivateAssets="all" />
```

That is all when your rules are marked with `[ScribeRules]`. Scribe then writes the analyzer and the code fixes:

```csharp
[ScribeRules]
public static class WidgetRules
{
    public static readonly TypeShape Widget =
        Stencil.Types().Implementing("Shop.IWidget").MustBeSealed().MustBePartial();
}
```

The rules can also be in another project that this one references. Scribe then writes only the code fixes here. The rules have to be visible, so make them public or add `InternalsVisibleTo`.

To write the classes yourself, give both the same rules. Each takes one or more shapes, relations or sets:

```csharp
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class WidgetAnalyzer() : ShapeAnalyzer(WidgetRules.Widget);

[ExportCodeFixProvider(LanguageNames.CSharp), Shared]
public sealed class WidgetFixes() : ShapeCodeFixProvider(WidgetRules.Widget);
```

## What it can fix

| Rule | Fix |
| --- | --- |
| Modifiers, visibility, attributes, base types | Adds or removes them |
| `MustBeRecord`, `MustBeValueType` and other kinds | Changes the kind of type |
| `MustHaveAtLeast`, `MustHaveExactly` and the like | Adds the missing member, or creates the missing type |
| `TargetMustPointBack` | Adds the attribute, base type or member that points back |
| `SourceMustBeNestedInTarget` | Moves the type |
| `MustNotRepeat` with attributes | Removes one of the two. You choose which |
| `MustBeNamed` on a relation | Renames the type everywhere |
| `MustBeAccompaniedBy` | Creates the missing type in the expected shape |
| Any rule about what a named type looks like | Creates a type that doesn't exist yet, in that shape |

Some rules only report. `MustHaveAttribute` and `MustImplement` with a generic type don't know the type argument, and `MustReturn` can't know what to return instead. A fix is also left out in the common cases where its result wouldn't compile, such as `sealed` on a class that others derive from, or a second base class. Some remain, because the rest is a decision for the user: a new base class whose constructor needs arguments, for example, leaves an error to resolve. So does `public` on a type that uses an internal one, because Fix All may make both public.

A missing member needs to know what to write. Tell it with `FixByAdding`:

```csharp
Stencil.Methods().Named("^Validate$").FixByAdding(type => "public void Validate() { }")
```

Every fix supports Fix All in a document, project or solution.

## Your own fixes

Give a rule a `customFixTag`, implement `IShapeCustomFix`, and pass it under the same tag, in a class of your own:

```csharp
public sealed class WidgetFixes() : ShapeCodeFixProvider(WidgetRules.Widget, ("add-id", new AddIdFix()));
```
