# BulletsForHumanity.Scribe.Sdk

A custom MSBuild SDK that eliminates boilerplate from Roslyn analyzer and source generator projects.

## Quick Start

**1. Add a `global.json`** with the SDK version:

```json
{
  "msbuild-sdks": {
    "BulletsForHumanity.Scribe.Sdk": "0.6.16"
  }
}
```

**2. Use the SDK** in your `.csproj`:

```xml
<Project Sdk="BulletsForHumanity.Scribe.Sdk">
  <PropertyGroup>
    <ScribeSdkProjectType>Analyzer</ScribeSdkProjectType>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Microsoft.CodeAnalysis.CSharp" Version="4.8.0" PrivateAssets="all" />
    <PackageReference Include="BulletsForHumanity.Scribe" Version="0.7.*" PrivateAssets="all" />
  </ItemGroup>
</Project>
```

`ScribeSdkProjectType` is required. It says what the project ships as:

| Type | Use it for |
| --- | --- |
| `Library` | A library with its own package. List analyzer projects as `<ScribeCompanion Include="..." />` to ship them inside it. |
| `Companion` | An analyzer, generator or code fixer that ships inside a Library's package |
| `Analyzer` | An analyzer, generator or code fixer with its own package |
| `Meta` | A generator used only inside its own solution |

The SDK handles everything else:

- `TargetFramework=netstandard2.0` (required by Roslyn compiler host)
- `LangVersion=14` for modern C# features
- `EnforceExtendedAnalyzerRules=true` to catch common mistakes
- Analyzer packaging (`analyzers/dotnet/cs/` placement, embedded PDB)
- Private dependency bundling (Scribe DLL alongside your analyzer)
- `Stubs.cs` polyfills for `init`, `record`, `required`, nullable annotations
- LocalDev multi-repo development infrastructure

## What the SDK Sets

| Property | Default | Purpose |
| ---------- | --------- | --------- |
| `TargetFramework` | `netstandard2.0` | Required by the Roslyn compiler host |
| `LangVersion` | `14` | Modern C# features with polyfill stubs |
| `EnforceExtendedAnalyzerRules` | `true` | Catches analyzer authoring mistakes |
| `IncludeBuildOutput` | `false` | DLL goes into `analyzers/`, not `lib/` |
| `PackageType` | `Analyzer` | Marks package as an analyzer |
| `IncludeSymbols` | `false` | PDB is embedded in the DLL |
| `DebugType` | `embedded` | IDE debugging support |
| `Nullable` | `enable` | Null-safety |
| `GenerateDocumentationFile` | `true` for a `Library`, otherwise `false` | A Library ships its XML docs; bundled DLLs don't need them |
| `CopyLocalLockFileAssemblies` | `true` | Enables private dependency bundling |

You can override all of these in your `.csproj`. To multi-target, set `TargetFrameworks`; the `TargetFramework` default then steps aside. `IncludeBuildOutput`, `PackageType` and `CopyLocalLockFileAssemblies` don't apply to a `Library`.

## Project Properties for Your Generator

`<ScribeProjectProperty Include="ShopHubs" />` lets your generator read `$(ShopHubs)` of the projects that use it. The package brings the build file that the compiler needs for that, also when a Companion of a Library declares the item.

## Stubs.cs Polyfills

The SDK auto-includes `Stubs.cs` with polyfill types for modern C# features on netstandard2.0:

- `init` setters / `record` types (C# 9)
- `[ModuleInitializer]`, `[SkipLocalsInit]` (C# 9)
- `[CallerArgumentExpression]` (C# 10)
- Interpolated string handlers (C# 10)
- `Index` and `Range`, for `x[^1]` and list patterns (C# 8, C# 11)
- `required` members (C# 11)
- `scoped ref` parameters (C# 11)
- Nullable flow analysis attributes

Each polyfill turns itself off on the framework version that added the real type. On net6.0, for example, `required` still comes from the polyfill.

**Opt out:** Set `<ScribeSdkIncludeStubs>false</ScribeSdkIncludeStubs>` if you provide your own.

## Packaging

`dotnet pack` produces a correct analyzer NuGet package:

- Your analyzer DLL is placed in `analyzers/dotnet/cs/`
- Private dependencies (like Scribe) are bundled alongside
- Roslyn and the packages only Roslyn needs are left out, because the compiler host provides them. Add `<ScribeSdkHostPackage Include="Some.Package" />` to leave out another one.

## LocalDev

The SDK includes [LocalDev](https://github.com/BulletsForHumanity/Scribe/blob/master/docs/project-setup.md#local-development-localdev) infrastructure for multi-repo development. See the main Scribe documentation for setup instructions.

## Solution-Local Generators

For a generator or analyzer that only serves its own solution, set the project type to `Meta`:

```xml
<Project Sdk="BulletsForHumanity.Scribe.Sdk">
  <PropertyGroup>
    <ScribeSdkProjectType>Meta</ScribeSdkProjectType>
    <PackageId>MyOrg.MyMeta</PackageId>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Microsoft.CodeAnalysis.CSharp" Version="4.8.0" PrivateAssets="all" />
    <PackageReference Include="BulletsForHumanity.Scribe" Version="0.7.*" PrivateAssets="all" />
  </ItemGroup>
</Project>
```

Reference it from the projects that use it:

```xml
<ScribeMeta Include="..\MyMeta\MyMeta.csproj" PackageId="MyOrg.MyMeta" />
```

This is a project reference, so the generator is always built from the source in your solution. In a project that doesn't use the Scribe SDK, write the `ProjectReference` yourself, with `OutputItemType="Analyzer"` and `ReferenceOutputAssembly="false"`.

A `Meta` project is never published by accident: `dotnet pack` leaves it out, unless you set `IsPackable` to `true`.

If Visual Studio keeps running an old version of the generator, set `<ScribeMetaAsPackage>true</ScribeMetaAsPackage>` in `Directory.Build.props`, so that the generator and the projects that use it both see it. Each local Debug build of the generator then writes a package to `$(ScribeRoot)/.artifacts/packages`, and the other projects use that. Build the generator once before the first restore. The newest version from any package source wins, so don't use this for a generator that you also publish.

## Links

- [Scribe Documentation](https://github.com/BulletsForHumanity/Scribe)
- [Project Setup Guide](https://github.com/BulletsForHumanity/Scribe/blob/master/docs/project-setup.md)
- [Writing Generators](https://github.com/BulletsForHumanity/Scribe/blob/master/docs/writing-generators.md)
