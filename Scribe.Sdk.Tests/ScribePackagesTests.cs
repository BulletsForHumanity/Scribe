namespace Scribe.Sdk.Tests;

/// <summary>Packs Scribe and Scribe.Fixes, and uses them like the author of a rule library.</summary>
public sealed class ScribePackagesTests(SdkPackage sdk)
{
    private const string Rules = """
        using Microsoft.CodeAnalysis;
        using Scribe.Output;
        using Scribe.Shapes;

        namespace Shop;

        [ScribeRules]
        public static class WidgetRules
        {
            public static readonly TypeShape Widget = Stencil.Types().Implementing("Shop.IWidget").MustBeSealed();
        }

        [Generator]
        public sealed class HubGenerator : IIncrementalGenerator
        {
            public void Initialize(IncrementalGeneratorInitializationContext context)
            {
                context.ReportUnless(!Condition.ProjectProperty("ShopHubs"), "HUBS1", "Hubs", "Hubs are on");
                context.RegisterPostInitializationOutput(static output =>
                    output.AddSource("Hub.g.cs", new Scribe.Quill().Line("internal static class Hub;").Inscribe()));
            }
        }
        """;

    private const string OldestSdk = "8.0.100";

    private static Task<ToolResult> BuildWithOldestSdkAsync(Workspace workspace)
    {
        workspace.Write(
            "Old/App.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net8.0</TargetFramework><ShopHubs>true</ShopHubs></PropertyGroup>
              <ItemGroup><PackageReference Include="Rules" Version="1.0.0" /></ItemGroup>
            </Project>
            """);
        workspace.Write("Old/Code.cs", "namespace Shop; public interface IWidget; public class Gear : IWidget;");
        workspace.Write("Old/global.json", $$"""{ "sdk": { "version": "{{OldestSdk}}", "rollForward": "disable" } }""");
        return workspace.RunInAsync("Old", "build");
    }

    private static async Task<string> PackScribeAsync(Workspace workspace)
    {
        var feed = Path.Combine(workspace.Root, "scribe");

        // Packing Scribe builds its companion, but doesn't restore it. A fresh checkout has nothing restored yet.
        (await Tool.RunAsync(
            SdkPackage.RepositoryRoot, null, "restore", Path.Combine("Scribe.Ink", "Scribe.Ink.csproj"))).ShouldSucceed();
        foreach (var project in new[] { "Scribe", "Scribe.Fixes" })
        {
            (await Tool.RunAsync(
                SdkPackage.RepositoryRoot, null, "pack", Path.Combine(project, project + ".csproj"), "-c", "Release", "-o", feed))
                .ShouldSucceed();
        }

        var version = Path.GetFileNameWithoutExtension(
            Directory.GetFiles(feed, "BulletsForHumanity.Scribe.Fixes.*.nupkg").Single())["BulletsForHumanity.Scribe.Fixes.".Length..];
        workspace.AddFeed("scribe", feed, "BulletsForHumanity.Scribe", "BulletsForHumanity.Scribe.Fixes");
        return version;
    }

    [Fact]
    public async Task The_quick_start_in_the_readme_works()
    {
        using var workspace = sdk.CreateWorkspace();
        var version = await PackScribeAsync(workspace);
        var readme = await File.ReadAllTextAsync(
            Path.Combine(SdkPackage.RepositoryRoot, "README.md"), TestContext.Current.CancellationToken);
        var blocks = readme[readme.IndexOf("## Getting Started", StringComparison.Ordinal)..].ReplaceLineEndings("\n")
            .Split("```").Where(static (_, index) => index % 2 == 1)
            .Select(static block => block[(block.IndexOf('\n', StringComparison.Ordinal) + 1)..]).ToArray();
        workspace.Write("Rules/Rules.csproj", blocks[1].Replace("0.6.*", version, StringComparison.Ordinal));
        workspace.Write("Rules/WidgetRules.cs", blocks[2]);
        workspace.Write(
            "App/App.csproj",
            $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <ItemGroup>{blocks[3]}</ItemGroup>
            </Project>
            """);
        workspace.Write("App/Code.cs", "namespace Shop; public interface IWidget; public class Gear : IWidget;");

        // A shared compiler remembers where another test's Scribe.dll was. That can hide that ours is missing, or
        // look in a folder that is deleted by now.
        var app = await workspace.RunAsync("build", "App", "-p:UseSharedCompilation=false");

        app.Output.ShouldContain("error SHOP001", customMessage: app.Output);
        app.Output.ShouldNotContain(": warning ", customMessage: app.Output);
    }

    [Fact]
    public async Task A_rule_library_ships_its_rules_and_fixes_under_its_own_prefix()
    {
        using var workspace = sdk.CreateWorkspace();
        var version = await PackScribeAsync(workspace);
        workspace.Project(
            "Rules", "Analyzer",
            "<ScribeRulePrefix>SHOP</ScribeRulePrefix><ScribeHeader>false</ScribeHeader><TreatWarningsAsErrors>true</TreatWarningsAsErrors><NoWarn>$(NoWarn);RS2008</NoWarn>",
            $"""
            <PackageReference Include="Microsoft.CodeAnalysis.CSharp.Workspaces" Version="4.8.0" PrivateAssets="all" />
            <PackageReference Include="BulletsForHumanity.Scribe.Fixes" Version="{version}" PrivateAssets="all" />
            <ScribeProjectProperty Include="ShopHubs" />
            """,
            Rules);
        workspace.Write(
            "App/App.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework><ShopHubs>true</ShopHubs></PropertyGroup>
              <ItemGroup><PackageReference Include="Rules" Version="1.0.0" /></ItemGroup>
            </Project>
            """);
        workspace.Write("App/Code.cs", "namespace Shop; public interface IWidget; public class Gear : IWidget;");

        var files = await workspace.PackAsync("Rules");
        workspace.AddFeed("rules", Path.Combine(workspace.Root, "out-Rules"), "Rules");
        var app = await workspace.RunAsync("build", "App", "-p:EmitCompilerGeneratedFiles=true");

        files.Where(static file => file.EndsWith(".dll", StringComparison.Ordinal)).ShouldBe(
        [
            "analyzers/dotnet/cs/Rules.dll", "analyzers/dotnet/cs/Scribe.Fixes.dll", "analyzers/dotnet/cs/Scribe.dll",
        ]);
        app.Output.ShouldContain("warning HUBS1: Hubs are on", customMessage: app.Output);
        app.Output.ShouldContain("error SHOP005", customMessage: app.Output);
        File.ReadAllText(Directory.GetFiles(Path.Combine(workspace.Repository, "App"), "Hub.g.cs", SearchOption.AllDirectories).Single())
            .ShouldBe("// <auto-generated/>\n#nullable enable\n\ninternal static class Hub;\n");

        // The oldest compiler that can load Scribe. CI installs it next to the current one.
        if (await workspace.HasDotnetAsync(OldestSdk))
        {
            var old = await BuildWithOldestSdkAsync(workspace);
            old.Output.ShouldContain("error SHOP005", customMessage: old.Output);
            old.Output.ShouldContain("warning HUBS1", customMessage: old.Output);
            old.Output.ShouldNotContain("CS9057");
        }
    }
}
