# Scribe.Testing

Test helpers for Roslyn analyzers, incremental generators and code fixes. They work with any test framework, and with components that don't use Scribe.

```xml
<PackageReference Include="BulletsForHumanity.Scribe.Testing" Version="…" />
```

## Analyzers

Mark the code that each diagnostic points at with `{|ID:code|}`:

```csharp
[Fact]
public Task A_widget_has_to_be_sealed() =>
    new TestProject("class {|SHOP001:Widget|} { }").AssertDiagnosticsAsync(new WidgetAnalyzer());
```

The test fails when a diagnostic is missing, unexpected or in another place. When one is missing and a filter such as `Implementing("Shop.IWidgte")` names a type that the project doesn't have, the message lists that name. Source without marks has to be clean. `AnalyzeAsync` returns the diagnostics instead, for tests of a message.

## Generators

```csharp
var project = new TestProject("[Shop.Widget] partial class Gear { }")
    .WithReference(typeof(WidgetAttribute));

project.Generate(new WidgetGenerator()).AssertCompiles().Files["Gear.g.cs"].ShouldContain("…");
project.AssertCached(new WidgetGenerator());
```

`AssertCached` edits an unrelated file and fails when that makes the generator produce its output again.
`AssertCachedWhenMoved` does the same with a blank line at the top of every file, which catches models that hold a source location.

## Code fixes

```csharp
var project = new TestProject("class Widget { }");

var changed = await project.FixAsync(new SealFix(), new WidgetAnalyzer());

changed.Source.ShouldBe("sealed class Widget { }");
await changed.AssertDiagnosticsAsync(new WidgetAnalyzer());
```

`FixAllAsync` does the same through the fix's Fix All. For a fix of a compiler error, leave out the analyzer and call `AllowingCompilerErrors()`.

## Rule lists

`RuleList` compares your documentation and release notes with the rules in the code:

```csharp
private static readonly RuleList s_rules = RuleList.Of(new WidgetAnalyzer());

[Fact]
public void Rules_are_documented() => s_rules.AssertDocumentedIn("../../../../docs/rules.md");
```

The file needs the lines `<!-- rules:start -->` and `<!-- rules:end -->` around the table. `AssertReleaseNotes(directory)` checks `AnalyzerReleases.Unshipped.md` there. To write the files instead of checking them, run the tests with `SCRIBE_UPDATE_RULES=1`.

## The project

| Method | Does |
| --- | --- |
| `WithFile(path, source)` | Adds or replaces a file |
| `WithReference(type)` | References the assembly of a type |
| `WithReference(project)` | References another test project |
| `WithProperty(name, value)` | Sets an MSBuild property |
| `AllowingCompilerErrors()` | Accepts source that doesn't compile, which otherwise fails the test |

A project references only the .NET framework until you add more.

Test code is parsed by the Roslyn version your test project uses, which is 4.8 unless something asks for a newer one. For newer C#, such as extension blocks, add `<PackageReference Include="Microsoft.CodeAnalysis.CSharp.Workspaces" Version="5.3.0" />` to the test project. The library keeps its own version.

Your test project needs its own references to `BulletsForHumanity.Scribe` and, for code fixes, `BulletsForHumanity.Scribe.Fixes`. The project with the rules marks them as private, so they don't come along.
