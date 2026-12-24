# The SDK and LocalDev

Read `docs/architecture-infrastructure.md` first. It explains the order in which the files are evaluated, and most bugs here are about that order.

## Where things are

| Path | Holds |
| --- | --- |
| `Scribe.Sdk/Sdk/Sdk.props`, `Sdk.targets` | Entry points. They import `Microsoft.NET.Sdk` and the phases |
| `Scribe.Sdk/Sdk/Phases/` | One file per concern: defaults, project types, packaging, polyfills |
| `Scribe.Sdk/content/Stubs.cs` | Polyfills compiled into every project that uses the SDK |
| `Scribe/build/Scribe.LocalDev.*` | Local packages across repositories. Ships in both packages |

## This repository builds with the published SDK

`global.json` pins a released `BulletsForHumanity.Scribe.Sdk`, and Scribe's own projects use that one. So **a green build of `Scribe.slnx` says nothing about your SDK change**. Only `Scribe.Sdk.Tests` uses the SDK from source.

Never raise the pin to a version that isn't on NuGet yet. After a release, raise it in `global.json` and in the README and docs examples together.

## Rules for props and targets

- Before the project file is read, `ScribeSdkProjectType` and everything else the user sets is still empty. Whatever depends on them goes in a `.targets` file.
- A default steps aside when the user set a value: `Condition="'$(X)' == ''"`. `Microsoft.NET.Sdk` fills in empty values too, so a default that has to win over it must come before that import.
- Names for internal use start with `_Scribe`. Everything else is public and documented.
- `Scribe.LocalDev.*` can be imported twice, once by the SDK and once by the Scribe package. Both must keep working.
- Paths and conditions must work on Windows and Linux. MSBuild on Linux turns backslashes in property values into slashes, so write a regex with `[.]` and `[0-9]`.
- Visual Studio compiles with its own compiler, whatever SDK is installed. A check on the SDK version applies only when `$(MSBuildRuntimeType)` is `Core`.
- Never delete files that another project wrote. Several projects share `.artifacts/`.
- Don't pass a global property to another project (`SetTargetFramework`, or `Properties` on an `MSBuild` task). It builds that project a second time, into the same files. Each `Project -> dll` line should appear once in the build log.
- An error message says what to change, with the property name and an allowed value.
- Each polyfill in `Stubs.cs` turns itself off on the framework version that added the real type.
- An analyzer package contains only what the compiler lacks. Look at the DLL list whenever you add a dependency.

## Tests

Every change here gets a test in `Scribe.Sdk.Tests`. Create a workspace, write small projects into it, and check the package contents or the build result:

- `PackagingTests.cs` for project types, defaults and package contents
- `LocalDevelopmentTests.cs` for LocalDev and solution-local generators

Two problems don't show up unless you look for them:

- **A `Library` that depends on another:** test it from a project that installs only the top package. References leave out analyzers by default, so the lower package's generators can go missing without an error.
- **LocalDev:** check that every dependency version in the packed nuspec exists in the local package folder.

CI runs them on Linux, on Windows and with Visual Studio's MSBuild. To use another MSBuild locally, set `SCRIBE_SDK_TESTS_MSBUILD` to its path. The Visual Studio editor isn't covered by any test.
