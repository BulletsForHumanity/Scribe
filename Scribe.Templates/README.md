# Scribe.Templates

Templates for `dotnet new` that start a library with your own C# rules, code fixes and source generator, written with [Scribe](https://github.com/BulletsForHumanity/Scribe). You need the .NET SDK 10.

```bash
dotnet new install BulletsForHumanity.Scribe.Templates
dotnet new scribe -n Shop.Rules --prefix SHOP
cd Shop.Rules
dotnet build
```

The build warns with `SHOP002`, your own rule. You get three projects:

| Project | What it is |
| --- | --- |
| `Shop.Rules` | The library, with one shape, two rules and a small generator. Its code fixes come from the rules. `dotnet pack` makes the package |
| `Shop.Rules.Tests` | A test for the rules, one for the code fix and one for the generated code |
| `Shop.Rules.Sample` | An app that uses the library and breaks a rule on purpose |

| Option | Does |
| --- | --- |
| `--prefix SHOP` | What your rule IDs start with. The first word of the name if you leave it out |
| `--no-generator` | Only rules and code fixes |
| `--local` | Only the rules project, for the solution you are in. It isn't published, and is added to the solution |

## Rules for your own solution

```bash
dotnet new scribe -n Shop.Rules --local
```

Then add the reference to each project that the rules are for, or to `Directory.Build.targets` for all of them:

```xml
<ProjectReference Include="path/to/Shop.Rules.csproj" OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
```

In `Directory.Build.targets`, leave out the rules project itself with `Condition="'$(MSBuildProjectName)' != 'Shop.Rules'"`.

## Try it in another repository

To use the library in an app next to it without publishing it, see [Local development](https://github.com/BulletsForHumanity/Scribe/blob/master/docs/project-setup.md#local-development-localdev). Each build of the library then reaches the app.

## One more shape

In the folder of the solution:

```bash
dotnet new scribe-shape -n Order --rules Shop.Rules
```

This adds `OrderRules.cs` and `OrderTests.cs`. Use `--no-test` if you have no test project.
