# How the Infrastructure Works

Internal architecture of Scribe's build infrastructure — the Scribe SDK and LocalDev. Read this if you're contributing to Scribe or want to understand the MSBuild mechanics.

For setup instructions, see [Project Setup & Infrastructure](project-setup.md).

---

## Scribe SDK

The Scribe SDK (`BulletsForHumanity.Scribe.Sdk`) is a custom MSBuild SDK that wraps `Microsoft.NET.Sdk` and auto-configures all boilerplate for Roslyn analyzer/generator projects.

### Package Layout

```text
BulletsForHumanity.Scribe.Sdk.nupkg
  Sdk/
    Sdk.props               <- Chains to Microsoft.NET.Sdk, imports the defaults and LocalDev
    Sdk.targets             <- Chains to Microsoft.NET.Sdk, imports the phases below
    Phases/
      Defaults.props          <- Defaults for every project type
      Classification.targets  <- Turns ScribeSdkProjectType into internal flags
      Defaults.targets        <- Defaults that depend on the project file
      Validation.targets      <- Fails the build when the type is missing or unknown
      HostPackages.targets    <- Packages the compiler host provides
      Stubs.targets           <- Adds Stubs.cs
      Library.targets         <- Restores Companions and embeds them into the Library's package
      Companion.targets       <- Lists the DLLs a Library embeds
      Analyzer.targets        <- Packs a standalone analyzer
      ProjectProperties.targets <- Lets generators read project properties of the consumer
      Meta.targets            <- Packs a solution-local generator
      ProjectReferences.targets <- Hands an analyzer's dependencies to projects in the same solution
      MetaConsumer.targets    <- Resolves ScribeMeta items
  build/
    Scribe.LocalDev.props   <- Shared LocalDev infrastructure (early phase)
    Scribe.LocalDev.targets <- Shared LocalDev infrastructure (late phase)
  content/
    Stubs.cs                <- netstandard2.0 polyfills, injected as Compile item
```

### SDK Resolution

MSBuild resolves custom SDKs from NuGet packages that contain `Sdk/Sdk.props` and/or `Sdk/Sdk.targets`. Consumers declare the SDK version in `global.json`:

```json
{
  "msbuild-sdks": {
    "BulletsForHumanity.Scribe.Sdk": "0.6.17"
  }
}
```

### Sdk.props (Early Phase)

Runs before the project file is evaluated:

1. **Chains to `Microsoft.NET.Sdk`** via `<Import Project="Sdk.props" Sdk="Microsoft.NET.Sdk" />`
2. **Imports `Defaults.props`**, which sets the defaults that apply to every project type: `TargetFramework=netstandard2.0`, `LangVersion=14`, `EnforceExtendedAnalyzerRules=true`, embedded PDB, nullable enabled. Each one is set only when it's empty.
3. **Imports `Scribe.LocalDev.props`** for sentinel file detection and local NuGet source registration

### Sdk.targets (Late Phase)

Runs after the project file, because `ScribeSdkProjectType` is only known then:

1. **Classifies** `ScribeSdkProjectType`
2. **Imports `Defaults.targets`** for the defaults that depend on the project file: `IncludeBuildOutput`, `PackageType`, `CopyLocalLockFileAssemblies` and `GenerateDocumentationFile`. It also drops the `TargetFramework` default when the project sets `TargetFrameworks`. This has to happen before the next step, because `Microsoft.NET.Sdk` fills in its own value for anything still empty.
3. **Chains to `Microsoft.NET.Sdk`** targets, then validates the project type
4. **Adds `Stubs.cs`** as a `Compile` item, unless `ScribeSdkIncludeStubs` is `false`, and imports the phase for the project's type. That phase places the analyzer DLL and its private NuGet dependencies in `analyzers/dotnet/cs/`. `Microsoft.CodeAnalysis.*` and the packages listed in `HostPackages.targets` are left out, because the compiler host provides them.
5. **Imports `MetaConsumer.targets`**, which turns `ScribeMeta` items into project references, or into package references when `ScribeMetaAsPackage` is `true`
6. **Imports `Scribe.LocalDev.targets`** for version override imports and local pack support

---

## LocalDev File Layout

The LocalDev infrastructure lives in `Scribe/build/` and is shipped inside both the `BulletsForHumanity.Scribe` NuGet package and the `BulletsForHumanity.Scribe.Sdk` package:

```csharp
Scribe/build/
  BulletsForHumanity.Scribe.props    <- NuGet auto-import entry point (early)
  BulletsForHumanity.Scribe.targets  <- NuGet auto-import entry point (late)
  Scribe.LocalDev.props              <- Actual logic (early phase)
  Scribe.LocalDev.targets            <- Actual logic (late phase)
  Scribe.Settings.targets            <- ScribeRuleIds, ScribeHeader and the check that rules load (ScribeCheckRules). Ships in Scribe and Scribe.Fixes, not in the SDK
```

### NuGet Auto-Import Convention

NuGet automatically imports `build/<PackageId>.props` and `build/<PackageId>.targets` for any installed package. The entry-point files are thin wrappers that delegate to the `Scribe.LocalDev.*` files:

```xml
<!-- BulletsForHumanity.Scribe.props -->
<Import Project="$(MSBuildThisFileDirectory)Scribe.LocalDev.props" />
```

The `Scribe.LocalDev.*` files can also be imported directly from a sibling repo checkout, without requiring the NuGet package. This dual-import design enables the bootstrap chain.

---

## Props Phase (Early)

`Scribe.LocalDev.props` runs early in MSBuild evaluation — before `Directory.Packages.props` and before most project-level properties.

### Import Guard

Prevents double-import when both a NuGet package and a direct file import bring in the same file:

```xml
<PropertyGroup Condition="'$(_ScribeLocalDevImported)' == 'true'">
  <_ScribeLocalDevSkip>true</_ScribeLocalDevSkip>
</PropertyGroup>
<PropertyGroup Condition="'$(_ScribeLocalDevImported)' != 'true'">
  <_ScribeLocalDevImported>true</_ScribeLocalDevImported>
</PropertyGroup>
```

All subsequent property groups and imports are conditioned on `'$(_ScribeLocalDevSkip)' != 'true'`.

### Sentinel File Detection

Two tiers of activation — one per-producer, one umbrella:

**Per-producer (`$(IsLocalProducer)`):** each producer declares `$(ScribesName)` in its Directory.Build.props (e.g. `Scribe`, `Hermetic`). `.$(ScribesName).scribe` (lowercased, e.g. `.hermetic.scribe`) at `$(ScribeRoot)` flips `$(IsLocalProducer)` on for that project. Producer mode gates auto-pack, timestamped versions, and override-file emission.

```xml
<PropertyGroup Condition="'$(ScribesName)' != '' and '$(ScribeRoot)' != ''">
  <_ScribeProducerSentinel>$(ScribeRoot)\.$(ScribesName.ToLowerInvariant()).scribe</_ScribeProducerSentinel>
</PropertyGroup>
<PropertyGroup Condition="'$(IsLocalProducer)' != 'true'
                          and '$(_ScribeProducerSentinel)' != ''
                          and Exists('$(_ScribeProducerSentinel)')">
  <IsLocalProducer>true</IsLocalProducer>
</PropertyGroup>
```

**Umbrella (`$(IsLocalScribe)`):** ANY `.*.scribe` sentinel at `$(ScribeRoot)` flips `$(IsLocalScribe)` on. The umbrella flag governs consumer-side infrastructure: NuGet source registration and override-file imports.

```xml
<ItemGroup>
  <_ScribeLocalSentinel Include="$(ScribeRoot)\.*.scribe" />
</ItemGroup>
<!-- MSBuild forbids @(ItemList) references in Condition attributes (MSB4099),
     so project the ItemGroup into a property first, then condition on it. -->
<PropertyGroup>
  <_ScribeLocalSentinelList>@(_ScribeLocalSentinel)</_ScribeLocalSentinelList>
</PropertyGroup>
<PropertyGroup Condition="'$(_ScribeLocalSentinelList)' != ''">
  <IsLocalScribe>true</IsLocalScribe>
</PropertyGroup>
```

Three activation methods (umbrella):

1. **Sentinel file (recommended):** Create `.<producer>.scribe` in `$(ScribeRoot)` — e.g. `.scribe.scribe` to build Scribe locally, `.hermetic.scribe` to build Hermetic locally. Delete to deactivate. Add to `.gitignore` via `*.scribe`.

    **Why `.scribe`?** The suffix is brand-unique — zero risk of collision with `.user` (VS project user settings) or `.local` (Vite/Next.js/prettier env files) that a future tool might also scan. One `.gitignore` line covers every producer.

2. **Explicit property:** `-p:IsLocalScribe=true` on the command line — consumer infra only. Does not activate any specific producer; pair with a `-p:IsLocalProducer=true` or a sentinel.
3. **Props file:** `<IsLocalScribe>true</IsLocalScribe>` in Directory.Build.props or Directory.Solution.props.

**Typo tolerance:** `$(ScribeName)` (non-possessive) forwards to `$(ScribesName)` if only the former is set.

### Path Setup

When active, derives the shared artifacts and packages directories from `$(ScribeRoot)`:

```xml
<ScribeArtifactsDir>$(ScribeRoot)\.artifacts\</ScribeArtifactsDir>
<ScribePackagesDir>$(ScribeArtifactsDir)packages\</ScribePackagesDir>
<RestoreAdditionalProjectSources>
  $(RestoreAdditionalProjectSources);$(ScribePackagesDir)
</RestoreAdditionalProjectSources>
```

### Auto-Pack

When `$(IsLocalProducer)` is `true`, every packable project in the repository gets `GeneratePackageOnBuild`, and its output goes to the shared packages directory:

```xml
<GeneratePackageOnBuild>true</GeneratePackageOnBuild>
<PackageOutputPath>$(ScribePackagesDir)</PackageOutputPath>
```

---

## Targets Phase (Late)

`Scribe.LocalDev.targets` runs late — after `Directory.Packages.props` has declared all `PackageVersion Include` items.

### Override File Import

Uses a wildcard import to pick up all override files from the shared artifacts directory:

```xml
<Import
  Project="$(ScribeArtifactsDir)*.Directory.Packages.targets"
  Condition="'$(IsLocalScribe)' == 'true'
             and '$(ScribeArtifactsDir)' != ''
             and Exists('$(ScribeArtifactsDir)')" />
```

**Why .targets and not .props?** `PackageVersion Update` items must be evaluated *after* `Directory.Packages.props` declares the `PackageVersion Include` items. `.props` files are evaluated before `.props` imports finish; `.targets` files are evaluated after.

### Override File Generation

The `_ScribeLocalDevOverride` target runs after `Pack` on every packable project, gated on `$(IsLocalProducer) == true`. Each package gets its own file:

```csharp
$(ScribeArtifactsDir)$(PackageId).Directory.Packages.targets
// e.g. .artifacts/MyFramework.Directory.Packages.targets
```

Contents:

```xml
<Project>
  <!-- Auto-generated by Scribe LocalDev — do not edit. -->
  <ItemGroup>
    <PackageVersion Update="MyFramework" Version="1.2.3-dev.20260405-120000-000" />
  </ItemGroup>
</Project>
```

The version is read from `$(NuGetPackageVersion)` (set by Nerdbank.GitVersioning or the SDK).

### Versions Between Local Packages

`_ScribeLocalDevStampVersion` gives each package a fresh `-dev.{timestamp}` version when it's built. When another project packs, NuGet asks each referenced project for its version through the `_GetProjectVersion` target, in a separate project instance. That instance would stamp a new version, and the dependency would name a package that doesn't exist. `_ScribeLocalDevUsePackedVersion` answers with the version from the referenced project's override file instead, which was written when that project packed.

### Cleanup on Sentinel Removal

The `_ScribeLocalDevCleanupStale` target runs before `Build` on every packable project that has a `$(ScribesName)` but no active sentinel. It deletes the project's own override file and its own `$(PackageId).{version}-dev.*` packages. A package whose ID only starts with the same text, such as `MyFramework.Extras` next to `MyFramework`, is left alone. `Meta` projects are skipped, because they pack without a sentinel.

---

## Multi-Repo Chain

The design supports arbitrary depth chains:

```csharp
Scribe  ->  Hermetic  ->  MyApp
```

### How Chaining Works

1. **Scribe** ships LocalDev files in its NuGet package.
2. **Hermetic** references Scribe via NuGet. NuGet auto-imports Scribe's LocalDev files. Hermetic configures itself as a producer (`$(ScribesName)`). When built in Local Scribe mode, it:
   - Auto-packs to `/.artifacts/packages/`
   - Generates `/.artifacts/BulletsForHumanity.Hermetic.Directory.Packages.targets`
3. **Hermetic** re-exports the LocalDev files inside its own NuGet package, so consumers get them transitively.
4. **MyApp** references Hermetic via NuGet. NuGet auto-imports Hermetic's targets, which import Scribe's LocalDev files. When built in Local Scribe mode, the wildcard import picks up `BulletsForHumanity.Hermetic.Directory.Packages.targets`.

### Re-Exporting

A framework package that depends on Scribe can re-export the LocalDev files by including them in its own `build/` directory:

```xml
<!-- In the framework's .csproj -->
<None Include="path/to/Scribe.LocalDev.props" Pack="true" PackagePath="build" />
<None Include="path/to/Scribe.LocalDev.targets" Pack="true" PackagePath="build" />
```

The framework's own NuGet auto-import files (`build/Framework.props` and `.targets`) delegate to them, just like Scribe's entry points do.

---

## Version Suffixing

Every local pack appends a unique `-dev.{stamp}` suffix where `{stamp}` is `yyyyMMdd-HHmmss-fff` (UTC, millisecond precision). Without this, NuGet's content-addressable cache would serve stale bits any time the consumer's `Version` string didn't change between builds — which is the common case both with NBGV (commit-hash unchanged when working in-place) and without NBGV (everyone shares the default `1.0.0`).

Implementation lives in `Scribe.LocalDev.targets` as the `_ScribeLocalDevStampVersion` target. It runs before `Pack`, `GenerateNuspec`, and the override-file emitters in this same file plus `Scribe.Sdk`'s `_ScribeSdkMetaOverride`. The target fires when `_ScribeAutoStampVersion=true`, set automatically by:

- **`Scribe.LocalDev.props`** when the `.{ScribesName}.scribe` sentinel marks the project as `IsLocalProducer=true` (Library / Companion / standalone Analyzer producer-mode pack).
- **`Scribe.Sdk/Sdk/Phases/Meta.targets`** for the Debug auto-pack of a Meta, which `ScribeMetaAsPackage` or `IsPackable` turns on.

The stamp is idempotent: re-evaluation that already saw a `-dev.` suffix won't double-stamp. It composes cleanly with NBGV — `0.5.9-g{hash}` becomes `0.5.9-dev.{stamp}`. Without NBGV the bare `1.0.0` becomes `1.0.0-dev.{stamp}`. **Scribe is NBGV-friendly, not NBGV-dependent** — pulling Scribe.Sdk into a project that doesn't use NBGV is fully supported; you'll just see versions anchored at `1.0.0-dev.*` instead of the version from NBGV.

The stamp ensures:

- Versions are unique per build (millisecond-precision so two builds in the same second still differ)
- Versions sort chronologically
- Versions are human-readable
- No collision with published NuGet versions

Consumers need NOT add their own version-suffix target. If you have one inherited from older Scribe versions, you can delete it; the per-pack stamp now lives where it belongs — next to the pack itself.

---

## Artifacts Directory Layout

When LocalDev is active, the shared `/.artifacts/` directory looks like:

```csharp
.artifacts/
  packages/
    MyFramework.1.2.3-dev.20260405-120000-000.nupkg
    MyFramework.1.2.3-dev.20260405-120000-000.snupkg
  MyFramework.Directory.Packages.targets    <- Version override file
```

The `packages/` subdirectory is registered as a NuGet source. The override file is imported via wildcard.

---

## The Version in Scribe's DLL Names

The .NET SDK keeps only one analyzer DLL of each name in an app. Packages that each bring their own Scribe would overwrite each other's, so `Scribe` and `Scribe.Fixes` have the full version in the assembly name: `Scribe.0.6.4.dll`, or `Scribe.0.6.4-g1234567.dll` for a build that isn't from `master`.

Nerdbank.GitVersioning knows the version only once targets run, and by then the .NET SDK has derived paths from the assembly name. `_ScribeAddVersionToAssemblyName` in `Directory.Build.targets` sets the name and those paths again. It is an initial target, so every target that asks for the DLL sees the same name. `_ScribeTrackVersionedReferences` writes `.deps.json` files again when the name changes, which an incremental build wouldn't do. A project opts in with `<VersionInAssemblyName>true</VersionInAssemblyName>`, and gives another such project access to its internals with `VersionedInternalsVisibleTo`.

`Scribe.Fixes.dll` refers to one exact `Scribe.dll`, so its package depends on exactly that version.

This is for DLLs that end up inside other packages. A normal library doesn't need it: NuGet picks one version of it for the whole app.
