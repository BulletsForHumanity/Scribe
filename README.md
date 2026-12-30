# Scribe

[![NuGet](https://img.shields.io/nuget/v/BulletsForHumanity.Scribe)](https://www.nuget.org/packages/BulletsForHumanity.Scribe)
[![Build & Test](https://github.com/BulletsForHumanity/Scribe/actions/workflows/build-test-core.yml/badge.svg)](https://github.com/BulletsForHumanity/Scribe/actions/workflows/build-test-core.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)

A mini DSL and toolkit for building Roslyn incremental source generators, code fix providers, and analyzers — resolving many common pain points around both.

> **Early development.** Scribe is under active development and not yet at 1.0. APIs may change or break between releases. Until 1.0, breaking changes bump the **minor** version and non-breaking changes bump the **patch** version.

Scribe has two main parts. **Shapes** describe what code must look like. From one description you get an analyzer, code fixes and the input of a generator. **Quill** writes the generated source and takes care of indentation, usings, namespaces and XML docs. The Scribe SDK sets up the project and the package.

## What You Can Do with It

**Keep the layers of an app apart.** An architecture test tells you when it runs. A Scribe rule tells you while you type, and stops the build:

```csharp
[ScribeRules]
public static class ArchitectureRules
{
    private static readonly TypeShape s_infrastructure = Stencil.Types().InNamespace(@"^Shop\.Infrastructure(\.|$)");

    public static readonly TypeShape Domain =
        Stencil.Types().InNamespace(@"^Shop\.Domain(\.|$)").CalledA("domain type").MustNotUse(s_infrastructure, "SHOP001");

    public static readonly AccessShape Clock =
        Stencil.Reads().On("System.DateTime").Named("^(Utc)?Now$")
            .NotInside(Stencil.Types().Implementing("Shop.IClock"))
            .MustNotExist("SHOP002", "Use IClock instead of '{1}.{0}'");
}
```

```text
error SHOP001: Domain type 'Order' must not use 'Database.Save'
error SHOP002: Use IClock instead of 'DateTime.UtcNow'
```

It finds the `Save` in `Locator.Find().Save()` too, where the code never names `Database`.

**Say how types belong together.** A request without a handler is an error in the editor, not an exception at runtime:

```csharp
[ScribeRules]
public static class RequestRules
{
    public static readonly TypeShape Request = Stencil.Types().Implementing("Shop.IRequest").Concrete();

    public static readonly TypeShape Handler =
        Stencil.Types().Implementing("Shop.IHandler`1").Concrete().MustBeSealed("SHOP010");

    public static readonly TypeShape HandledRequest = Request.MustHaveExactly(
        1, Handler.RelatedTo(Request, via => via.Interface("Shop.IHandler`1").TypeArgument(0)), "SHOP011");
}
```

With [Scribe.Fixes](Scribe.Fixes/README.md), the editor also offers to add the missing `sealed` or to create the missing handler.

**Generate the code nobody wants to write.** `[Id] public readonly partial record struct OrderId(Guid Value);` gets parsing, formatting, comparison and JSON:

```csharp
[Generator]
public sealed class IdGenerator : IIncrementalGenerator
{
    private static readonly TypeShape s_id = Stencil.Types().WithAttribute("Shop.IdAttribute").MustBePartial("SHOP020");

    public void Initialize(IncrementalGeneratorInitializationContext context) =>
        context.Implement(s_id, ValueFeatures.All);
}
```

The [Gallery](docs/gallery.md) has more, from fast enum names to service registration.

## Getting Started

The quickest way, with the .NET SDK 10:

```bash
dotnet new install BulletsForHumanity.Scribe.Templates
dotnet new scribe -n Shop.Rules --prefix SHOP
```

This gives you a library with rules, code fixes and a generator, its tests, and a sample app that breaks a rule on purpose. For rules that only your own solution needs, add `--local`. More in [Scribe.Templates](Scribe.Templates/README.md).

### Step by Step

This makes a small rule library by hand: every `IWidget` has to be sealed.

**1.** Add a `global.json` to your solution root:

```json
{
  "msbuild-sdks": {
    "BulletsForHumanity.Scribe.Sdk": "0.6.17"
  }
}
```

**2.** Create `Rules/Rules.csproj`:

```xml
<Project Sdk="BulletsForHumanity.Scribe.Sdk">
  <PropertyGroup>
    <ScribeSdkProjectType>Analyzer</ScribeSdkProjectType>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Microsoft.CodeAnalysis.CSharp" Version="4.8.0" PrivateAssets="all" />
    <PackageReference Include="BulletsForHumanity.Scribe" Version="0.8.*" PrivateAssets="all" />
  </ItemGroup>
</Project>
```

**3.** Write a rule in `Rules/WidgetRules.cs`:

```csharp
using Scribe;

namespace Shop;

[ScribeRules]
public static class WidgetRules
{
    public static readonly TypeShape Widget =
        Stencil.Types().Implementing("Shop.IWidget").MustBeSealed("SHOP001");
}
```

Scribe writes the analyzer class for you.

**4.** Use it in another project:

```xml
<ProjectReference Include="../Rules/Rules.csproj" OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
```

A class that implements `IWidget` and isn't sealed is now a build error, `SHOP001`.

To offer code fixes too, add [`BulletsForHumanity.Scribe.Fixes`](Scribe.Fixes/README.md). To publish the rules, run `dotnet pack`: the package contains everything it needs.

**Supported versions:** projects that use your library need the .NET SDK 8.0.100 or Visual Studio 2022 17.8, or newer. The `4.8.0` above is what makes that possible, because an analyzer only loads in a compiler that is at least as new as the Roslyn version it was built with. To build the library itself you need the .NET SDK 10.

See [Project Setup](docs/project-setup.md) for the other project types and all settings.

### Manual Setup (Without SDK)

```shell
dotnet add package BulletsForHumanity.Scribe
```

A minimal generator project without the SDK:

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>netstandard2.0</TargetFramework>
    <LangVersion>14</LangVersion>
    <EnforceExtendedAnalyzerRules>true</EnforceExtendedAnalyzerRules>
    <IncludeBuildOutput>false</IncludeBuildOutput>
    <PackageType>Analyzer</PackageType>
    <DebugType>embedded</DebugType>
    <NoWarn>$(NoWarn);NU5128</NoWarn>
  </PropertyGroup>

  <ItemGroup>
    <PackageReference Include="Microsoft.CodeAnalysis.CSharp" Version="4.8.0" PrivateAssets="all" />
    <PackageReference Include="BulletsForHumanity.Scribe" Version="0.8.*" PrivateAssets="all" />
  </ItemGroup>
</Project>
```

See [Project Setup](docs/project-setup.md) for a complete `.csproj` template.

Consumer projects reference the generator via NuGet (or a local package via [LocalDev](#local-development-localdev)):

```xml
<PackageReference Include="MyGenerator" PrivateAssets="all" />
```

The generator runs inside Visual Studio and `dotnet build` automatically — any source it produces appears under the project's **Analyzers** node in Solution Explorer.

## Writing Code with Quill

```csharp
using Scribe;

var q = new Quill();
q.FileNamespace("MyApp.Generated");

using (q.Block("public partial record struct Amount : global::System.@IParsable<Amount>")
        .Summary("A strongly-typed decimal wrapper."))
{
    using (q.Block("public static Amount Create(decimal value)")
            .Summary("Creates a new Amount.")
            .Param("value", "The underlying decimal value.")
            .Exception("ArgumentException", "Thrown when value is default."))
    {
        q.Lines("""
            if (value == default)
                throw new global::System.@ArgumentException("Value cannot be default.", nameof(value));
            return new Amount(value);
            """);
    }

    q.Summary("Extracts the underlying decimal value.");
    q.Line("public static implicit operator decimal(Amount value) => value.Value;");
}

string source = q.Inscribe();
```

**Output:**

```csharp
// <auto-generated/>
// I,
// ~ THE SCRIBE
#nullable enable

using System;

namespace MyApp.Generated;

/// <summary>A strongly-typed decimal wrapper.</summary>
public partial record struct Amount : IParsable<Amount>
{
    /// <summary>Creates a new Amount.</summary>
    /// <param name="value">The underlying decimal value.</param>
    /// <exception cref="ArgumentException">Thrown when value is default.</exception>
    public static Amount Create(decimal value)
    {
        if (value == default)
            throw new ArgumentException("Value cannot be default.", nameof(value));
        return new Amount(value);
    }

    /// <summary>Extracts the underlying decimal value.</summary>
    public static implicit operator decimal(Amount value) => value.Value;
}

// I HAVE SPOKEN
```

The `@` marks the type name in a full reference. `Inscribe()` shortens `global::System.@IParsable` to `IParsable` and adds `using System;`. See [Type References](docs/quill-reference.md#type-references).

## Shapes in a Generator

A shape says which code you mean, what must be true of it, and what to read from it:

```csharp
public sealed record WidgetModel(string Name, string Fqn);

private static readonly Shape<WidgetModel> s_widgets =
    WidgetRules.Widget.Select<WidgetModel>(static found => new WidgetModel(found.Name, found.Fqn));
```

`s_widgets.ToProvider(context)` then gives a generator one model for each widget.

Shapes also cover members, attributes, calls, and how types point at each other:

```csharp
public static readonly TypeShape Command =
    Stencil.Types().Implementing("Shop.ICommand").CalledA("command");

public static readonly TypeShape Handler =
    Stencil.Types().DerivedFrom("Shop.Handler`1").MustBeSealed().CalledA("handler");

public static readonly TypeShape HandledCommand =
    Command.MustHaveExactly(1, Handler.RelatedTo(Command, via => via.BaseType("Shop.Handler`1").TypeArgument(0)));
```

See [The Shape DSL](docs/dsl.md) for the whole language.

## Header of Generated Files

Annotate your generator assembly to brand all generated files with a decorative page header:

```csharp
// In your generator project's Scribe.cs:
[assembly: ScribeHeader("My Generator")]
```

Quill discovers the attribute automatically via `Assembly.GetCallingAssembly()` — no per-file configuration needed. Multi-line headers (with `\n`) are supported for including descriptions and URLs.

To leave out the header and the closing line, set `<ScribeHeader>false</ScribeHeader>` in the generator project.

## Local Development (LocalDev)

When developing a framework across multiple repositories, the usual pack-publish-restore cycle is slow. Scribe ships build infrastructure that automates it: build your framework once and consuming projects automatically resolve the locally-built NuGet package.

**Setup:** Point `$(ScribeRoot)` to the shared workspace root in your `Directory.Build.props`:

```xml
<PropertyGroup>
  <ScribeRoot>$(MSBuildThisFileDirectory)..\..</ScribeRoot>
</PropertyGroup>
```

**Activate:** Select `Debug (Local Scribe)` in your IDE, or pass `-p:IsLocalScribe=true`:

```shell
dotnet build -p:IsLocalScribe=true
```

When active, the producer project auto-packs to a shared `/.artifacts/packages/` directory and generates a version override file. Consumer projects automatically pick up the locally-built package — no manual version bumping or NuGet source registration needed.

See [Project Setup & Infrastructure](docs/project-setup.md#local-development-localdev) for the full configuration guide.

## What's Included

| Component | Purpose |
| ----------- | --------- |
| [**Scribe SDK**](docs/project-setup.md#scribe-sdk-recommended) | MSBuild SDK — zero-config project setup for analyzer/generator projects |
| [**Shapes**](docs/dsl.md) | Rules for types, members and what code does that drive analyzers, generators and code fixes |
| [**Scribe.Fixes**](Scribe.Fixes/README.md) | Code fixes for those rules, in its own package |
| [**Scribe.Testing**](Scribe.Testing/README.md) | Test helpers for analyzers, generators and code fixes, in its own package |
| [**Marked methods and conditions**](docs/writing-generators.md#filling-a-marked-method) | Fill in a partial method, or write a file only when a package or setting is there |
| [**Ready-made implementations**](docs/writing-generators.md#ready-made-implementations) | Parsing, formatting, comparison, JSON and checks for types that wrap a value |
| [**Templates**](Scribe.Templates/README.md) | `dotnet new scribe` starts a library with tests and a sample |
| [**Skill**](Scribe/skills/scribe/SKILL.md) | Teaches coding agents to use Scribe. It is in the package, and `dotnet-package-skills install` copies it into your repository |
| [**Quill**](docs/quill-reference.md) | Fluent source builder — indentation, usings, namespaces, XML docs, type resolution |
| **ScribeHeader** | Assembly-level attribute for branding generated files with a decorative page header |
| **Template** | Minimal `{{key}}` placeholder substitution for structural shells |
| **WellKnownFqns** | Full names of common BCL types, for comparing with symbols |
| **Naming** | PascalCase/kebab-case conversion, escaping of strings and of names such as `@event`, XML summary extraction |
| **XmlDoc** | XML documentation extraction and normalisation from Roslyn doc comments |
| **SyntaxPredicates** | Ready-made predicates for `CreateSyntaxProvider` (`IsPartialRecord`, `IsPartialClass`, etc.) |
| **NamespaceWalker** | Recursive type visitor across compilation and referenced assemblies |
| **Stubs** | netstandard2.0 polyfills for `init`, `record`, `required`, nullable annotations |
| **LocalDev** | [Build infrastructure](docs/project-setup.md#local-development-localdev) for multi-repo NuGet package development |

## Documentation

| Guide | What it covers |
| ------- | --------------- |
| [Writing Generators with Quill](docs/writing-generators.md) | How to structure a generator using the Transform → Register → Render pattern |
| [Project Setup & Infrastructure](docs/project-setup.md) | .csproj configuration, packaging, LocalDev multi-repo workflow |
| [Gallery](docs/gallery.md) | Architecture rules, and well-known generators and analyzers, in a few lines each |
| [The Shape DSL](docs/dsl.md) | How to describe types once and use that in analyzers, generators and code fixes |
| [Glossary](docs/glossary.md) | Definitions of the Shape and Quill terms |
| [Quill Feature Reference](docs/quill-reference.md) | Complete API reference for every Quill method and scope type |
| [How Quill Works](docs/architecture-quill.md) | Internal architecture — type resolution, indentation, XML doc insertion |
| [How the Infrastructure Works](docs/architecture-infrastructure.md) | Build system internals — LocalDev props/targets, override file generation |

## Feedback

Found a bug or have a feature request? [Open an issue](https://github.com/BulletsForHumanity/Scribe/issues).

## License

[MIT](LICENSE)
