---
name: develop
description: Change code in the Scribe repository, in the library (Quill, Shapes, code fixes, test kit) or in Scribe.Sdk and LocalDev. Use for any feature, fix, refactoring or test here, before the first edit. Not for questions about the code or edits to docs alone.
---

# Develop Scribe

Scribe ships two products from this repository, with separate versions and releases. Find yours, then read its file before you edit:

| You are changing | Product | Read |
| --- | --- | --- |
| `Scribe/` (except `build/`), `Scribe.Fixes/`, `Scribe.Testing/`, `Scribe.Templates/`, `Scribe.Ink/`, `Scribe.Scriptorium/` | Library: `BulletsForHumanity.Scribe`, `.Scribe.Fixes`, `.Scribe.Testing` and `.Scribe.Templates`, always with the same version | [library.md](library.md) |
| `Scribe.Sdk/`, `Scribe/build/` | SDK, `BulletsForHumanity.Scribe.Sdk` | [sdk.md](sdk.md) |

`Scribe/build/Scribe.LocalDev.*` ships in both packages, so a change there affects both.

## Always think about speed

Everything built with Scribe runs in every build, in the editor on each keystroke, and in CI, for every project that uses it. A second here is paid many times a day by people who never chose Scribe. So for each change ask how often the code runs (per edit, file, type or name), and what it asks the compiler.

- Changing how rules, generators or build files run? Measure before and after, and put both numbers in the pull request. How to is in [library.md](library.md), "Performance".
- Prefer the design that does less work over one that does the same work faster.
- Correct comes first: a faster rule has to report exactly the same findings.

## Order of work

1. Start a branch from the latest `master` (see "Branches").
2. Read the doc for the area (see the table under "Docs"). It explains intent that the code doesn't.
3. Write a failing test first. For a bug, it reproduces the bug.
4. Make the change, following the style below.
5. Update the docs in the same commit.
6. Verify (below), then read your own diff once as a reviewer.

If a public API could take more than one shape, show the options and recommend one before you build it. Breaking changes are allowed, but name them: `!` in the commit header, and what to write instead in the pull request.

## Branches

This repository follows [GitHub flow](https://docs.github.com/en/get-started/using-github/github-flow). `master` can be released at any time, and every change reaches it through a pull request.

- **One branch per change**, short-lived, from the latest `master`: `git fetch origin && git switch --no-track -c feat/record-rules origin/master`.
- **Name it `<type>/<short-topic>`**, lowercase with hyphens. The type is the one the commit gets: `feat/`, `fix/`, `docs/`, `refactor/`, `perf/`, `test/`, `build/`, `ci/` or `chore/`. For example `fix/nested-type-names`.
- **Separate unrelated work.** A bug you find on the way gets its own `fix/` branch, unless your change needs the fix.
- **Never push to `master`**, and don't keep long-lived branches such as `develop` or `release/`.
- **Behind `master`?** Rebase while only you use the branch, and push with `--force-with-lease`. Otherwise merge `master` into it.
- **After the merge** the branch is gone. Start the next change on a new one: pull requests are squashed, so the old commits would conflict.

If your environment gives you a fixed branch name, such as a cloud session that may push only to `claude/…`, use that name. The other rules still hold.

## Code style

The rules in `.claude/CLAUDE.md` apply. In addition:

- **Match the file you are in.** The repository isn't formatted with CSharpier, although the tool is installed. Don't run it or `dotnet format` over files.
- **Warnings are errors.** Fix the cause. Suppress only a false positive, at the narrowest scope, with a comment that says why.
- **Comments explain why**, not what. XML docs on public members say what a caller needs: behaviour, `null`, and what happens on bad input.
- **Say it in the name.** Public names use plain words that a C# developer already knows.
- **Multi-line text is one raw string literal**, not strings joined with `+` or a row of `Line` calls.
- **Keep it small.** No new abstraction for a single use, no option that nothing needs, no leftover code from an earlier attempt.
- **Files** are UTF-8 without BOM, with LF line endings and a final newline.
- **Examples** in code, tests and docs use `Thing`, `Widget` or `Order`. Never name an application or framework built with Scribe.

## Docs

The docs are part of the change. Search `docs/`, both READMEs and `.claude/CLAUDE.md` for every name you add, rename or remove, and update each hit.

| When you change | Update |
| --- | --- |
| Quill | `docs/quill-reference.md`; `docs/architecture-quill.md` if the mechanism changed |
| Shapes | `docs/dsl.md`. `DslDocumentationTests` compiles and runs its C# examples |
| Code fixes, test kit | `Scribe.Fixes/README.md`, `Scribe.Testing/README.md` |
| Templates | `Scribe.Templates/README.md`. `TemplatesTests` in `Scribe.Sdk.Tests` creates and builds them |
| Public API that users call often | `Scribe/skills/scribe/SKILL.md`, which ships in the package, `docs/gallery.md` and the templates in `Scribe.Templates/content`. Tests compile all three |
| How a generator is written | `docs/writing-generators.md` |
| SDK properties, items or packaging | `Scribe.Sdk/README.md` and `docs/project-setup.md`; `docs/architecture-infrastructure.md` if the mechanism changed |
| LocalDev | `docs/project-setup.md`, `docs/architecture-infrastructure.md` |
| A term | `docs/glossary.md`, and the terminology table in `.claude/CLAUDE.md` |
| Anything a first-time user sees | `README.md`. `ScribePackagesTests` builds its quick start, `ReadmeTests` runs the examples at the top |
| Commands, layout or a rule in this skill | This skill |

Write docs for someone who has never seen the old behaviour: describe what is, not what changed. Compile every example you add or edit, and copy setup instructions into an empty folder exactly as printed.

## Tools

`.mcp.json` provides `roslyn-codelens`: use it for references, generated sources and public API diffs. For the order in which MSBuild sets a property, use the `dotnet-msbuild` plugin and its binlog server. Everything here also works without them.

## Verify

Run from the repository root:

```bash
dotnet build Scribe.slnx -c Release
dotnet test --project Scribe.Tests/Scribe.Tests.csproj -c Release --no-build --filter-class "*QuillTests"   # while working
dotnet test --project Scribe.Tests/Scribe.Tests.csproj -c Release --no-build                               # library, before you finish
dotnet test --project Scribe.Sdk.Tests/Scribe.Sdk.Tests.csproj -c Release                                  # SDK, before you finish
```

The older `--filter "FullyQualifiedName~…"` is rejected here. `Scribe.Sdk.Tests` packs the SDK and builds real projects, so it is slow. It also packs the library and builds the README's quick start, so skip it only when neither packaging nor the quick start changed.

If a repository that uses Scribe is checked out next to this one, build it against your change before a pull request that touches the public surface: `docs/project-setup.md`, "Local Development". Its tests find what these don't. A plain refactoring there should leave its generated files unchanged: build before and after with `-p:EmitCompilerGeneratedFiles=true` and compare.

- Clone both repositories side by side into an empty folder and create the `.<name>.scribe` files there, so your normal checkouts don't switch to local packages.
- If you set `NUGET_PACKAGES`, keep `.nuget` in the path. `Scribe.Tests` depends on it, and fails with CS0433 otherwise.
- This tests the library and LocalDev only. `global.json` still picks the published SDK there.

## Finish

- Commit with [Conventional Commits](https://www.conventionalcommits.org/); types, scopes and examples are in `.claude/CLAUDE.md`. Release notes are made from the headers, so write them for users.
- The title of the pull request has the same form. It becomes the commit on `master` when the branch has more than one commit.
- The pull request says what changed for a user, what breaks, and what you tested. Say plainly what you couldn't test, such as the Visual Studio editor.
- Merging and releasing are the maintainer's.

## After a release

The library and the SDK are released by two workflows, each from the packages of the last green build on `master`. Versions count commits, so a merge in between changes them. `dotnet nbgv get-version` in the root and in `Scribe.Sdk/` shows both.

NuGet lists a new version several minutes after the workflow is green. Only then raise the SDK version in `global.json`, the READMEs and `docs/`, and update the repositories that use Scribe.
