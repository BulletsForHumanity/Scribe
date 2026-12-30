# The library

## Where things are

| Path | Holds |
| --- | --- |
| `Scribe/Quill*.cs` | The source writer. `Quill.Usings.cs` shortens type names marked with `@` |
| `Scribe/Shapes/` | The Shape DSL. `Stencil.cs` starts a shape, `TypeShape*.cs` and `MemberShapes.cs` hold filters and rules, `Relation.cs` links shapes, `ShapeAnalyzer.cs` runs them |
| `Scribe/Output/` | Filling marked methods, and output that depends on a condition |
| `Scribe/Cache/` | Values that are safe to keep in an incremental pipeline: `EquatableArray`, `LocationInfo`, `ReferenceSetComparer` |
| `Scribe/Attributes/` | Reading attribute data |
| `Scribe.Fixes/` | Code fixes that come from the rules. Its own package, because it needs Roslyn's Workspaces |
| `Scribe.Testing/` | Test kit for users, which `Scribe.Tests` uses too. Its own package |
| `Scribe.Templates/` | The `dotnet new` templates. Packing puts in the version of Scribe, and the SDK version that the quick start in `README.md` names |
| `Scribe/skills/` | The skill for coding agents that ships in the package. `SkillTests` compiles its examples |
| `Scribe.Ink/` | Runs in the author's build: analyzers for people who write generators, and the generator behind `[ScribeRules]`. Ships inside the Scribe package. It must not use `Scribe.dll` at run time |
| `Scribe.Scriptorium/` | Generators that run only while Scribe itself builds. `TypeCheckTable.cs` and `MemberCheckTable.cs` hold the simple `Must*` checks. `CountingRulesGenerator.cs` writes the overloads that list several shapes before the diagnostic. `MessageOverloadsGenerator.cs` gives every public rule with a `DiagnosticSpec` an overload with an ID and a message, so don't write that by hand |

## Constraints

- Everything targets `netstandard2.0`, because the compiler loads it. Newer language features work through the SDK's polyfills. Newer APIs don't.
- `Scribe` must not reference `Microsoft.CodeAnalysis.Workspaces`: it isn't there in a command-line build. Code that needs it goes in `Scribe.Fixes`.
- Scribe is built against Roslyn 4.8, so that it loads in the .NET SDK 8.0.100. Don't raise it without asking. The tests normally run on a newer Roslyn; `dotnet run --project Scribe.Tests/Scribe.Tests.csproj -c Release -p:TestRoslynVersion=4.8.0` runs them on the oldest.
- After a release, the first breaking change raises the minor version in `version.json`.
- The DLL names of `Scribe` and `Scribe.Fixes` carry the full version (`Scribe.0.6.4.dll`), which keeps libraries built with different versions apart in one app. Never write such a name down. `docs/architecture-infrastructure.md` explains how it is set.
- Rule numbers are grouped by topic, and the table is in `docs/dsl.md`, "Rules". Numbers 1 to 899 are for rules that reach the users of a library, 900 to 999 for authors. Never use four digits: a library reserves exactly 1000 IDs for Scribe. Never give a released number to another rule.
- No reflection at runtime, in Scribe or in the code it generates.

## Two users, one mistake

A library author writes the rules, and the author's users run them. Whatever the author gets wrong has to show up in the author's build.

- **Bad input stops the author's build.** An exception while the rules are created switches off every rule of the class, and the user only sees the warning CS8032. A new argument that can be malformed, such as a pattern, an ID or a count, needs a check in `Scribe.Ink`, as `SCRIBE906` and `SCRIBE907` do. They point at the mistake. `SCRIBE908` catches what they miss, by loading the compiled rules once (`Scribe.Settings.targets`).
- **Code is broken most of the time.** Generators and analyzers run while someone types, and an exception takes away the generated code of the whole project. A name can be empty, `AttributeConstructor` can be `null`, and an attribute argument can have the kind `Error`. `UnfinishedCodeTests` types samples character by character. Add one there for new code that reads what users write. Return an array from `SelectMany`: Roslyn doesn't catch exceptions from a lazy list, and the compiler crashes.
- **What matches nothing is silent.** A misspelled type name can't be an error, because the type may live in a package that isn't there. The test kit reports it.
- **The compiler drops what analyzers found when declarations are broken.** A missing `partial` next to generated code is the usual case. Such an error has to come from the generator, see `ReportMissingPartial`.

## Incremental pipelines

A mistake here breaks nothing visible. The generator just gets slow, so check it on purpose.

- Never keep an `ISymbol`, `SyntaxNode`, `Compilation` or `Location` in a model. Use strings, `LocationInfo` and `EquatableArray`.
- Models compare by value. `ImmutableArray` and `List` don't. For users, `PipelineModelAnalyzer` in `Scribe.Ink` reports both mistakes.
- Output is deterministic: sort with `StringComparer.Ordinal`.
- Data from referenced projects is keyed on `ReferenceSetComparer`, and that step never reads the current project's own assembly.
- Test it with `TestProject.AssertCached` and `AssertCachedWhenMoved`.

## Performance

Scribe has to be fast itself, and the obvious way to use it has to be the fast way. A slower option gets a name that says what it costs, and its docs say when to use it. The user side is in `docs/writing-generators.md`, "Keeping It Fast".

- **Reading symbols is the expensive part.** After every edit there is a new compilation, and the first symbol lookup on a type makes Roslyn work its base types and members out again. Do everything that syntax can answer first, and ask for symbols only for the types that are left.
- **Finding types by attribute is indexed, by interface or base class it isn't.** `ForAttributeWithMetadataName` asks Roslyn's index. Reading `AllInterfaces` of every type after every edit is what Roslyn's [generator cookbook](https://github.com/dotnet/roslyn/blob/main/docs/features/incremental-generators.cookbook.md) warns against. Skipping types without a base list doesn't help enough. Compare the names in base lists first, and follow them through indirect bases, `using` aliases and referenced projects, so that no type is missed.
- **Share the source.** Rules, relations and shapes that need the same types use one walk per compilation, not one each. Never put a walk over all types inside a check that runs per type or per rule.
- **Rules that read code go file by file.** A rule that asks for its own semantic model per type makes the compiler work out every method body again. Use the `SemanticModel` that the action gets (`RegisterSemanticModelAction`, syntax node and operation actions), because all analyzers share it. `CodeRules` does this for `MustNotUse`.
- **Ask about the whole expression.** `GetSymbolInfo` for a call is cached. For the name of the method in it, the compiler resolves the overloads again.
- **Look things up once.** Decide by syntax whether a node matters at all, look its symbol up once for all rules, and remember per compilation what a filter said about a type.
- **Keep positions out of models.** A location changes when a line is added above it, and after `Collect()` that renders every type again. Locations belong in a separate step that only reports diagnostics.
- **Collect late.** Render per type where you can. `Collect()` ties all types together.
- **An analyzer runs on the open file while the user types.** Per type, it may do only cheap work. Build anything that needs the whole project once per compilation, and only when a rule first asks for it.
- **Generated code** uses no reflection and no `dynamic`, and keeps a `Regex` or `JsonSerializerOptions` in a static field. `SCRIBE903` finds some of these, not all.

Measure a change to selection, relations or caching, before and after:

- Use a project of about 5,000 types where few match, and an edit inside a method body, not only a first run.
- Compare with the same run with an empty rule: the compiler's own work is a large part of the total.
- For rules that read code, also build a real project of about 1,000 files and 10,000 methods with `dotnet build --no-restore`. Alternate between the versions, and compare with a rule about names and with `-p:RunAnalyzers=false`. A run inside one process hides the time to load and compile the analyzer.
- Compare the findings too: run the old and the new version over real code, such as Scribe itself, and diff the reports.
- Take the median of several runs after a warm-up. Timings vary too much for a limit in a test, so test what ran again instead.

## Emitting partial types

- Emit each type once, even when the user splits it over several files. A second file with the same hint name makes the whole generator fail, and the only sign is the warning CS8785.
- Repeat the exact kind, such as `record struct`. Leave optional modifiers like `abstract` to the user's part.
- Two types can differ only in case, or have the same name in two namespaces. `FileName` handles both. A file name you build yourself has to as well.
- A public property added to a record shows up in its `ToString()`. Implement a helper member explicitly on an interface instead.

## Quill

- Mark a type to shorten it: `global::System.Text.@StringBuilder`. Quill never touches an unmarked name, and must never guess whether a name is a type.
- Names from the user's code stay unmarked, also in a signature that Scribe repeats. In the user's project a global using or a type of their own can give `Timer` or `List` a second meaning.
- When a short name would clash, the full name stays. Correct output beats short output.
- Holes in interpolated strings are code. String literals and comments are not. A change to name shortening needs a test for each.

## Shapes

- **A simple `Must*` check is a row in `TypeCheckTable.cs` or `MemberCheckTable.cs`.** `Should*`, `Could*` and the overloads are generated from it. Write one by hand only when a row can't express it.
- Pick a free diagnostic ID in the group of its topic by searching the code for `"SCRIBE`. Never reuse or renumber an ID, because users suppress them by number.
- Names decide behaviour: a filter skips silently, while `Must*`, `Should*` and `Could*` report an error, a warning and a suggestion. A method that does one but reads like the other is a bug.
- **The diagnostic is always the last argument**, after shapes, relations and numbers. `params` can't come before it, which is why those overloads are generated. A shape comes before the name it has to have, as in `MustBeAccompaniedBy(shape, named: …)`.
- One word order for all counting rules: `MustHaveExactly(1, A, B)`, `MustHaveAtLeast`, `MustHaveAtMost`, `MustNotHave`. Don't invent a new name for a special case.
- Shapes never change. Every method returns a new one.
- Rules that need the whole project, such as relations, share one index per compilation. Add to it instead of walking the types again.
- The analyzer and the provider must agree about the same type. Test both.
- Report where the developer has to make the change. The location must sit in a source tree, or `#pragma warning disable` won't work on it.
- Test the types where checks usually go wrong: partial types in two files, nested and generic types, records and structs, abstract types and interfaces, and types from a referenced project.
- A code fix keeps comments and formatting, supports Fix All, and has a stable equivalence key. Test the complete text of the fixed file, that it compiles, and that the rule is satisfied afterwards. Where the result wouldn't compile, offer no fix: `FixLimits.cs` decides that.

## Tests

xUnit v3, Shouldly and `Scribe.Testing`, in `Scribe.Tests`. Test names are sentences: `Matching_skips_other_types_in_both_consumers`. Assert the whole result, such as every diagnostic with its ID and location, not that one is somewhere in the list. When a test generates code, also assert that it compiles, together with the code a user would write against it.

Include a project like a real one: `ImplicitUsings`, a user's type with the same name as one from .NET, and code in the global namespace.

These tests compile with the Roslyn version that Scribe pins. When output needs a newer C# version, also build a small real project with that SDK.
