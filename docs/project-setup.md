# Project Setup & Infrastructure

This guide covers how to configure a source generator or analyzer project that uses Scribe, and how to set up the LocalDev workflow for multi-repo development.

---

## Scribe SDK (Recommended)

To start a new library, use the [template](../Scribe.Templates/README.md): `dotnet new scribe -n Shop.Rules`. This page explains what it sets up, and how to add it to a project you have.

The simplest way to set up a generator or analyzer project is with the **Scribe SDK**. It handles all boilerplate automatically.

### 1. Add a `global.json`

```json
{
  "msbuild-sdks": {
    "BulletsForHumanity.Scribe.Sdk": "0.6.17"
  }
}
```

### 2. Use the SDK in your `.csproj`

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

Keep `Microsoft.CodeAnalysis.CSharp` at `4.8.0` unless you need a newer Roslyn API. It decides the oldest compiler that can load your analyzer: with 4.8.0 that is the .NET SDK 8.0.100 or Visual Studio 2022 17.8. That is for the projects that use your library. Building the library itself takes the .NET SDK 10.

`ScribeSdkProjectType` is required. It says what the project ships as:

| Type | Use it for |
| --- | --- |
| `Library` | A library with its own package. List analyzer projects as `<ScribeCompanion Include="..." />` to ship them inside it. |
| `Companion` | An analyzer, generator or code fixer that ships inside a Library's package |
| `Analyzer` | An analyzer, generator or code fixer with its own package |
| `Meta` | A generator used only inside its own solution |

The SDK sets all required properties, includes `Stubs.cs` polyfills, and configures analyzer packaging automatically.

### What the SDK provides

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

### Settings

Set these in the project file of your analyzer or generator:

| Setting | Does |
| --- | --- |
| `<ScribeRuleIds>SHOP9000</ScribeRuleIds>` | Reports the built-in rules as `SHOP9005` instead of `SCRIBE005`, and reserves `SHOP9000` to `SHOP9999` for Scribe. An ID that you give a rule yourself stays as it is. More in [Rules](dsl.md#rules) |
| `<ScribeHeader>false</ScribeHeader>` | Leaves the decorative header and the closing line out of generated files |
| `<ScribeCheckRules>false</ScribeCheckRules>` | Doesn't load the analyzers and generators once after compiling, see [Rules](dsl.md#rules) |
| `<ScribeProjectProperty Include="ShopHubs" />` (an item) | Lets your generator read `$(ShopHubs)` of the projects that use it. In a `Companion` it reaches the Library's package. Read it with [`Condition.ProjectProperty`](writing-generators.md#output-that-depends-on-the-project). Needs the SDK |

Without the SDK the first three work the same, because the Scribe package brings them.

### Stubs.cs opt-out

The SDK auto-includes `Stubs.cs` polyfills. If you provide your own, opt out:

```xml
<PropertyGroup>
  <ScribeSdkIncludeStubs>false</ScribeSdkIncludeStubs>
</PropertyGroup>
```

### Packaging

`dotnet pack` produces a correct analyzer NuGet package automatically:

- Your analyzer DLL is placed in `analyzers/dotnet/cs/`
- Private dependencies (like Scribe) are bundled alongside
- Roslyn and the packages only Roslyn needs are left out, because the compiler host provides them. Add `<ScribeSdkHostPackage Include="Some.Package" />` to leave out another one.

---

## Manual Configuration (Without SDK)

If you prefer not to use the SDK, configure your project manually.

Roslyn analyzers and source generators must target **netstandard2.0** — this is a hard requirement from the compiler host.

### Minimal .csproj

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>netstandard2.0</TargetFramework>
    <LangVersion>14</LangVersion>
    <EnforceExtendedAnalyzerRules>true</EnforceExtendedAnalyzerRules>
    <IncludeBuildOutput>false</IncludeBuildOutput>
    <PackageType>Analyzer</PackageType>
    <IncludeSymbols>false</IncludeSymbols>
    <DebugType>embedded</DebugType>
    <NoWarn>$(NoWarn);NU5128</NoWarn>
  </PropertyGroup>

  <ItemGroup>
    <PackageReference Include="Microsoft.CodeAnalysis.CSharp" Version="4.8.0" PrivateAssets="all" />
    <PackageReference Include="BulletsForHumanity.Scribe" Version="0.8.*" PrivateAssets="all" />
  </ItemGroup>
</Project>
```

### Key Properties Explained

| Property | Purpose |
| ---------- | --------- |
| `TargetFramework=netstandard2.0` | Required by the Roslyn compiler host |
| `LangVersion=14` | Use modern C# features (with Stubs polyfills) |
| `EnforceExtendedAnalyzerRules` | Catches common analyzer authoring mistakes at compile time (e.g. RS1035) |
| `IncludeBuildOutput=false` | Prevents the DLL from landing in `lib/` — it goes into `analyzers/dotnet/cs/` instead |
| `PackageType=Analyzer` | Marks this package as an analyzer for NuGet |
| `DebugType=embedded` | Embeds PDB into the DLL for IDE debugging |
| `NU5128` suppression | Expected warning when `lib/` is empty (due to `IncludeBuildOutput=false`) |

### PrivateAssets

Both `Microsoft.CodeAnalysis.CSharp` and `BulletsForHumanity.Scribe` must use `PrivateAssets="all"`:

- **Roslyn SDK** is provided by the compiler host, not bundled.
- **Scribe** is a build-time utility — its DLL must be bundled into *your* analyzer package, not exposed as a transitive dependency.

### Multi-targeting

If your generator also needs a net10.0 target (e.g. for test projects that reference it directly), use `TargetFrameworks` instead:

```xml
<TargetFrameworks>netstandard2.0;net10.0</TargetFrameworks>
```

Each polyfill in `Stubs.cs` turns itself off on the framework version that added the real type.

The [packaging targets](#packaging) below are for one framework. With several, `dotnet pack` fails with MSB4057, because the targets that find the DLLs exist only in the build of a single framework. The SDK handles both.

---

## Referencing a Generator Package

Consumers reference the generator via NuGet (or a local package via [LocalDev](#local-development-localdev)):

```xml
<PackageReference Include="MyGenerator" PrivateAssets="all" />
```

### Test projects

To test a generator, analyzer or code fix, use [`Scribe.Testing`](../Scribe.Testing/README.md). For test projects that create the generator directly, reference the generator as a normal compile assembly so you can `new MyGenerator()`:

```xml
<PackageReference Include="MyGenerator" />
```

---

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
    <PackageReference Include="BulletsForHumanity.Scribe" Version="0.8.*" PrivateAssets="all" />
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

---

## Packaging

### Placing analyzer DLLs

The analyzer DLL must be in `analyzers/dotnet/cs/` in the NuGet package:

```xml
<Target Name="_AddAnalyzerDllsToPackage" BeforeTargets="_GetPackageFiles">
  <ItemGroup>
    <None Include="$(OutputPath)$(AssemblyName).dll"
          Pack="true" PackagePath="analyzers/dotnet/cs" Visible="false" />
  </ItemGroup>
</Target>
```

### Bundling dependencies

If your analyzer has private dependencies (like Scribe), include them alongside the main DLL:

```xml
<PropertyGroup>
  <CopyLocalLockFileAssemblies>true</CopyLocalLockFileAssemblies>
</PropertyGroup>

<Target Name="_AddAnalyzerDependencies" BeforeTargets="_GetPackageFiles" DependsOnTargets="ResolveAssemblyReferences">
  <ItemGroup>
    <None Include="@(ReferencePath)"
          Condition="$([System.String]::Copy('%(ReferencePath.NuGetPackageId)').StartsWith('BulletsForHumanity.Scribe'))"
          Pack="true" PackagePath="analyzers/dotnet/cs" Visible="false" />
  </ItemGroup>
</Target>
```

Scribe's DLLs have the full version in their name, such as `Scribe.0.6.4.dll`, so take them from the references and don't write the name down. The .NET SDK keeps only one analyzer DLL of each name. With the version in it, packages built with different versions of Scribe work in the same app. Your other dependencies don't have that protection.

---

## Stubs (netstandard2.0 Polyfills)

Scribe ships `Stubs.cs` with internal polyfill types that enable modern C# features on netstandard2.0:

| Feature | C# Version | Polyfill |
| --------- | ----------- | ---------- |
| `init` setters / `record` types | C# 9 | `IsExternalInit` |
| `[ModuleInitializer]` | C# 9 | `ModuleInitializerAttribute` |
| `[SkipLocalsInit]` | C# 9 | `SkipLocalsInitAttribute` |
| `[CallerArgumentExpression]` | C# 10 | `CallerArgumentExpressionAttribute` |
| Interpolated string handlers | C# 10 | `InterpolatedStringHandlerAttribute` |
| Indices, ranges and list patterns | C# 8, C# 11 | `Index`, `Range` |
| `required` members | C# 11 | `RequiredMemberAttribute`, `CompilerFeatureRequiredAttribute`, `SetsRequiredMembersAttribute` |
| `scoped ref` | C# 11 | `ScopedRefAttribute` |
| Nullable annotations | — | `NotNull`, `MaybeNull`, `AllowNull`, `NotNullWhen`, etc. |

Copy `Stubs.cs` into your own netstandard2.0 generator project to use these features. Each polyfill turns itself off on the framework version that added the real type.

---

## Local Development (LocalDev)

Scribe includes build infrastructure for developing NuGet packages across multiple repositories locally — without publishing to NuGet between each iteration.

### The Problem

When developing a framework (e.g. `MyFramework`) consumed by an application (e.g. `MyApp`), the normal workflow is:

1. Change MyFramework
2. Pack to NuGet
3. Update MyApp's package version
4. Restore and build MyApp

This is slow. LocalDev automates the entire cycle: build MyFramework once and MyApp automatically picks up the new package.

### How It Works

1. The **producer** (MyFramework) packs on every build and writes its packages to the shared folder `.artifacts/packages/`.
2. Each package gets its own version override file (`.artifacts/<PackageId>.Directory.Packages.targets`) that pins the version just built. When one local package depends on another, it asks for exactly that version.
3. The **consumer** (MyApp) adds the shared folder as a NuGet source and imports the override files, so `dotnet restore` resolves the locally-built package.

### Setup

Both repositories sit next to each other. Here, `MyFramework` makes the package `Acme.MyFramework`:

```text
work/
  MyFramework/          <- the producer
  MyApp/                <- the consumer
  .myframework.scribe   <- turns it on, see step 3
  .artifacts/           <- made by the build
```

#### 1. Configure the producer

```xml
<!-- MyFramework/Directory.Build.props -->
<Project>
  <PropertyGroup>
    <ScribeRoot>$(MSBuildThisFileDirectory)..</ScribeRoot>
    <ScribesName>MyFramework</ScribesName>
  </PropertyGroup>
</Project>
```

`ScribeRoot` is the folder that contains both repositories. `ScribesName` is the name of the file that turns LocalDev on.

That is all for projects that use the [Scribe SDK](#scribe-sdk-recommended), which includes every project from the [template](../Scribe.Templates/README.md). For packages from other projects, add the imports from step 2 as well.

#### 2. Configure the consumer

The app needs [central package management](https://learn.microsoft.com/nuget/consume-packages/central-package-management), because the override files change the versions in `Directory.Packages.props`:

```xml
<!-- MyApp/Directory.Packages.props -->
<Project>
  <PropertyGroup>
    <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>
  </PropertyGroup>
  <ItemGroup>
    <PackageVersion Include="Acme.MyFramework" Version="1.0.0" />
  </ItemGroup>
</Project>
```

Import LocalDev from the Scribe SDK. The projects of the app keep the SDK that they have:

```xml
<!-- MyApp/Directory.Build.props -->
<Project>
  <PropertyGroup>
    <ScribeRoot>$(MSBuildThisFileDirectory)..</ScribeRoot>
  </PropertyGroup>
  <Import Project="../build/Scribe.LocalDev.props" Sdk="BulletsForHumanity.Scribe.Sdk" Condition="Exists('$(ScribeRoot)/.artifacts')" />
</Project>
```

```xml
<!-- MyApp/Directory.Build.targets -->
<Project>
  <Import Project="../build/Scribe.LocalDev.targets" Sdk="BulletsForHumanity.Scribe.Sdk" Condition="Exists('$(ScribeRoot)/.artifacts')" />
</Project>
```

The version of the SDK comes from the `global.json` of the app, as in [step 1 above](#1-add-a-globaljson). The condition skips the import where nothing was built locally, such as on a build server.

Referencing the `BulletsForHumanity.Scribe` package isn't enough. NuGet imports the files of a package only after a restore, and here the restore already needs them.

#### 3. Turn it on

Create an empty file with the producer's name in lowercase, and build the producer before the app:

```bash
touch .myframework.scribe
dotnet build MyFramework
dotnet build MyApp
```

Several producers can be on at the same time, each with its own file. A single `*.scribe` in `.gitignore` covers all of them.

**Check that the app uses your package.** `dotnet list package` in the app has to show a version with `-dev.` in it, such as `1.0.0-dev.20260405-120000-000`. If it doesn't:

| What you see | Why |
| --- | --- |
| A version without `-dev.` | The imports from step 2 are missing, and nuget.org has a package with that name. It may be somebody else's |
| `NU1101`, with only nuget.org in the list | The imports are missing, or the producer wasn't built yet |
| `NU1101` with `PackageSourceMapping is enabled` | The `packageSourceMapping` in your `nuget.config` leaves out the local folder. Remove it while you work locally |
| `NU1102`, with a `-dev.` version as the nearest one | The app doesn't use central package management |

#### 4. Turn it off

Delete `.myframework.scribe` and build the producer once more. That removes its packages and override files, and the app goes back to the published version. Until then, the app keeps using the last local build.

### Without a file

`dotnet build -p:IsLocalProducer=true` turns on a producer for one build.

### Provided Properties

| Property | Value when active |
| ---------- | ------------------- |
| `$(IsLocalScribe)` | `true` in every project that imports LocalDev, unless you set it to `false`. Local packages are used as long as there are any |
| `$(IsLocalProducer)` | `true` when `.$(ScribesName).scribe` exists (per-producer — pack + overrides) |
| `$(ScribeArtifactsDir)` | `$(ScribeRoot)\.artifacts\` |
| `$(ScribePackagesDir)` | `$(ScribeArtifactsDir)packages\` |

### Configuration Properties

| Property | Set by | Purpose |
| ---------- | -------- | --------- |
| `$(ScribeRoot)` | Both | Shared workspace root |
| `$(ScribesName)` | Producer | Producer name — drives sentinel detection. `$(ScribeName)` is accepted as a typo alias. |

### Chaining

LocalDev supports multi-level chains. For example:

```csharp
Scribe  ->  Hermetic  ->  MyApp
```

Each producer writes its own override files, and the consumer imports all of them. Hermetic is both, so its projects need the imports from step 2, unless they use the Scribe SDK.
