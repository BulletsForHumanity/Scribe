using System.Text.RegularExpressions;

namespace Scribe.Sdk.Tests;

public sealed class LocalDevelopmentTests(SdkPackage sdk)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)] // As in a repository that also imports the files from a sibling checkout.
    public async Task Local_packages_depend_on_the_version_that_was_packed(bool importTwice)
    {
        using var workspace = CreateProducer(importTwice);
        File.WriteAllText(Path.Combine(workspace.Root, ".demo.scribe"), "");

        // Twice, because the second build must not answer with the first one's versions.
        (await workspace.RunAsync("build", "Top")).ShouldSucceed();
        (await workspace.RunAsync("build", "Top")).ShouldSucceed();

        var packages = workspace.LocalPackages();
        var tops = packages.Where(p => p.StartsWith("Demo.Top.", StringComparison.Ordinal)).ToArray();
        tops.Length.ShouldBe(2);
        var dependencies = tops.Select(top =>
            Regex.Match(workspace.ReadNuspec(top), "id=\"Demo\" version=\"([^\"]+)\"").Groups[1].Value).ToArray();

        dependencies.ShouldBeUnique();
        foreach (var version in dependencies)
            packages.ShouldContain($"Demo.{version}.nupkg");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cleanup_removes_only_the_projects_own_packages(bool importTwice)
    {
        using var workspace = CreateProducer(importTwice);
        var sentinel = Path.Combine(workspace.Root, ".demo.scribe");
        File.WriteAllText(sentinel, "");
        (await workspace.RunAsync("build", "Top")).ShouldSucceed();
        File.Delete(sentinel);

        (await workspace.RunAsync("build", "Core")).ShouldSucceed();

        workspace.LocalPackages().ShouldHaveSingleItem().ShouldStartWith("Demo.Top.");
        File.Exists(Path.Combine(workspace.Artifacts, "Demo.Directory.Packages.targets")).ShouldBeFalse();
        File.Exists(Path.Combine(workspace.Artifacts, "Demo.Top.Directory.Packages.targets")).ShouldBeTrue();
    }

    [Fact]
    public async Task The_setup_in_the_docs_works_from_the_first_build()
    {
        using var workspace = sdk.CreateWorkspace();
        workspace.RemoveSourceMapping();
        foreach (var file in (string[])
            ["MyFramework/Directory.Build.props", "MyApp/Directory.Packages.props", "MyApp/Directory.Build.props", "MyApp/Directory.Build.targets"])
        {
            workspace.Write(file, FromDocs(file));
        }

        workspace.Project(
            "MyFramework", "Library", "<PackageId>Acme.MyFramework</PackageId>", code: "public class Greeting { public const int One = 1; }");
        workspace.Write(
            "MyApp/MyApp.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>netstandard2.0</TargetFramework>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Acme.MyFramework" />
              </ItemGroup>
            </Project>
            """);
        workspace.Write("MyApp/Code.cs", "internal class Uses { private const int X = Greeting.One; }");
        var sentinel = workspace.Write(".myframework.scribe", "");

        (await workspace.RunAsync("build", "MyFramework")).ShouldSucceed();
        (await workspace.RunAsync("build", "MyApp")).ShouldSucceed();

        // The app sees the next change, too.
        workspace.Write("MyFramework/Code.cs", "public class Greeting { public const int Two = 2; }");
        workspace.Write("MyApp/Code.cs", "internal class Uses { private const int X = Greeting.Two; }");
        (await workspace.RunAsync("build", "MyFramework")).ShouldSucceed();
        (await workspace.RunAsync("build", "MyApp")).ShouldSucceed();

        // Turned off, the app asks for the published version again, which doesn't exist here.
        File.Delete(sentinel);
        (await workspace.RunAsync("build", "MyFramework")).ShouldSucceed();
        var off = await workspace.RunAsync("build", "MyApp");
        off.ExitCode.ShouldNotBe(0);
        off.Output.ShouldContain("NU1101");
    }

    [Fact]
    public async Task A_project_with_the_SDK_can_share_its_repository_with_other_projects()
    {
        using var workspace = sdk.CreateWorkspace();
        Directory.CreateDirectory(workspace.Artifacts);
        workspace.Write("Directory.Build.props", FromDocs("MyApp/Directory.Build.props"));
        workspace.Write("Directory.Build.targets", FromDocs("MyApp/Directory.Build.targets"));
        workspace.Project("Lib", "Library");

        var build = await workspace.RunAsync("build", "Lib");

        build.ShouldSucceed();
        build.Output.ShouldNotContain("MSB4011"); // The same file imported twice.
    }

    /// <summary>The file of this name as the docs show it.</summary>
    private static string FromDocs(string file)
    {
        var docs = File.ReadAllText(Path.Combine(SdkPackage.RepositoryRoot, "docs", "project-setup.md")).ReplaceLineEndings("\n");
        var start = $"```xml\n<!-- {file} -->\n";
        var from = docs.IndexOf(start, StringComparison.Ordinal);
        from.ShouldBeGreaterThan(0, $"docs/project-setup.md doesn't show {file}");
        from += start.Length;
        return docs[from..docs.IndexOf("```", from, StringComparison.Ordinal)];
    }

    [Fact]
    public async Task Meta_generator_always_comes_from_local_source()
    {
        using var workspace = sdk.CreateWorkspace();
        workspace.Project(
            "Gen", "Meta", "<PackageId>Demo.Gen</PackageId>",
            """<PackageReference Include="Microsoft.CodeAnalysis.CSharp" Version="4.8.0" PrivateAssets="all" />""",
            Generator("One"));
        workspace.Project(
            "Lib", "Library", items: """<ScribeMeta Include="../Gen/Gen.csproj" PackageId="Demo.Gen" />""",
            code: "internal class Uses { private readonly int _x = Made.One; }");
        (await workspace.RunAsync("build", "Lib")).ShouldSucceed();

        workspace.Write("Gen/Code.cs", Generator("Two"));
        workspace.Write("Lib/Code.cs", "internal class Uses { private readonly int _x = Made.Two; }");
        (await workspace.RunAsync("build", "Lib")).ShouldSucceed();
    }

    private static string Generator(string constant) =>
        $$"""
        using Microsoft.CodeAnalysis;

        [Generator]
        public sealed class Gen : IIncrementalGenerator
        {
            public void Initialize(IncrementalGeneratorInitializationContext context) =>
                context.RegisterPostInitializationOutput(static c =>
                    c.AddSource("Made.g.cs", "internal static class Made { public const int {{constant}} = 1; }"));
        }
        """;

    private Workspace CreateProducer(bool importTwice)
    {
        var workspace = sdk.CreateWorkspace();
        var build = Path.Combine(SdkPackage.RepositoryRoot, "Scribe", "build");
        workspace.Write(
            "Directory.Build.props",
            $"""
            <Project>
              <PropertyGroup>
                <ScribeRoot>$(MSBuildThisFileDirectory)..</ScribeRoot>
                <ScribesName>Demo</ScribesName>
                <Version>2.3.4</Version>
              </PropertyGroup>
              <Import Project="{Path.Combine(build, "Scribe.LocalDev.props")}" Condition="{importTwice}" />
            </Project>
            """);
        workspace.Write(
            "Directory.Build.targets",
            $"""
            <Project>
              <Import Project="{Path.Combine(build, "Scribe.LocalDev.targets")}" Condition="{importTwice}" />
            </Project>
            """);
        workspace.Project("Core", "Library", "<PackageId>Demo</PackageId>");
        workspace.Project(
            "Top", "Library", "<PackageId>Demo.Top</PackageId>",
            """<ProjectReference Include="../Core/Core.csproj" />""");
        return workspace;
    }
}
