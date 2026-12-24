# The library

## Where things are

| Path | Holds |
| --- | --- |
| `Scribe/Quill*.cs` | The source writer. `Quill.Usings.cs` shortens type names marked with `@` |
| `Scribe/Shapes/` | The Shape DSL: `Stencil.cs` starts a shape, `TypeShape.cs` holds its checks, `Shape_T*.cs` turn it into an analyzer or a provider |
| `Scribe/Cache/` | Values that are safe to keep in an incremental pipeline: `EquatableArray`, `LocationInfo`, `ReferenceSetComparer` |
| `Scribe/Attributes/` | Reading attribute data |
| `Scribe.Ink/` | Code fixes, and analyzers for people who write generators. Ships inside the Scribe package |
| `Scribe.Scriptorium/` | A generator that runs only while Scribe itself builds. `TypeCheckTable.cs` holds the simple `Must*` checks |

## Constraints

- Everything targets `netstandard2.0`, because the compiler loads it. Newer language features work through the SDK's polyfills. Newer APIs don't.
- `Scribe` must not reference `Microsoft.CodeAnalysis.Workspaces`: it isn't there in a command-line build. Code that needs it goes in `Scribe.Ink`.
- Don't raise the Roslyn version without asking. It sets the oldest .NET SDK that users can build with.
- No reflection at runtime, in Scribe or in the code it generates.

## Incremental pipelines

A mistake here breaks nothing visible. The generator just gets slow, so check it on purpose.

- Never keep an `ISymbol`, `SyntaxNode`, `Compilation` or `Location` in a model. Use strings, `LocationInfo` and `EquatableArray`.
- Models compare by value. `ImmutableArray` and `List` don't. For users, `CacheCorrectnessAnalyzer` and `PipelineModelAnalyzer` in `Scribe.Ink` report both mistakes.
- Output is deterministic: sort with `StringComparer.Ordinal`.
- Data from referenced projects is keyed on `ReferenceSetComparer`, and that step never reads the current project's own assembly.
- Test it: run, make an unrelated edit, run again, and assert the step was cached. `Scribe.Tests/Shapes/PrismIncrementalityTests.cs` shows how.

## Emitting partial types

- Emit each type once, even when the user splits it over several files. A second file with the same hint name makes the whole generator fail, and the only sign is the warning CS8785.
- Repeat the exact kind, such as `record struct`. Leave optional modifiers like `abstract` to the user's part.
- A public property added to a record shows up in its `ToString()`. Implement a helper member explicitly on an interface instead.

## Quill

- Mark a type to shorten it: `global::System.Text.@StringBuilder`. Quill never touches an unmarked name, and must never guess whether a name is a type.
- When a short name would clash, the full name stays. Correct output beats short output.
- Holes in interpolated strings are code. String literals and comments are not. A change to name shortening needs a test for each.

## Shapes

- **A simple `Must*` check on a type is a row in `TypeCheckTable.cs`.** `Should*`, `Could*` and the overloads are generated from it. Write one by hand only when a row can't express it.
- Pick a free diagnostic ID by searching the code for `SCRIBE0`. Never reuse or renumber an ID, because users suppress them by number.
- Names decide behaviour: a filter skips silently, while `Must*`, `Should*` and `Could*` report an error, a warning and a suggestion. A method that does one but reads like the other is a bug.
- The analyzer and the provider must agree about the same type. Test both.
- Report where the developer has to make the change. The location must sit in a source tree, or `#pragma warning disable` won't work on it.
- Test the types where checks usually go wrong: partial types in two files, nested and generic types, records and structs, abstract types and interfaces, and types from a referenced project.
- A code fix keeps comments and formatting, supports Fix All, and has a stable equivalence key. Test the complete text of the fixed file.

## Tests

xUnit v3 and Shouldly, in `Scribe.Tests`. Test names are sentences: `Matching_skips_other_types_in_both_consumers`. Assert the whole result, such as every diagnostic with its ID and location, not that one is somewhere in the list. When a test generates code, also assert that it compiles, together with the code a user would write against it.

These tests compile with the Roslyn version that Scribe pins. When output needs a newer C# version, also build a small real project with that SDK.
