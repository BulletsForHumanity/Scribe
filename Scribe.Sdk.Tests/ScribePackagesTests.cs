namespace Scribe.Sdk.Tests;

/// <summary>Packs Scribe and Scribe.Fixes, and uses them like the author of a rule library.</summary>
public sealed class ScribePackagesTests(SdkPackage sdk)
{
    private const string Rules = """
        using Microsoft.CodeAnalysis;
        using Scribe;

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
                context.Implement(Stencil.Types().WithAttribute("Shop.KeyAttribute"), ValueFeatures.All);
                context.Implement(
                    Stencil.Types().WithAttribute("Shop.OldAttribute"),
                    ValueFeatures.Equality | ValueFeatures.Comparison | ValueFeatures.Formatting);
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
              <PropertyGroup><TargetFrameworks>net8.0;netstandard2.0</TargetFrameworks><LangVersion>12</LangVersion><ShopHubs>true</ShopHubs></PropertyGroup>
              <ItemGroup><PackageReference Include="Rules" Version="1.0.0" /></ItemGroup>
            </Project>
            """);
        // The generated implementations have to work with older frameworks, too.
        workspace.Write("Old/Code.cs", """
            namespace Shop
            {
                public interface IWidget { }
                public class Gear : IWidget { }
                public class KeyAttribute : System.Attribute { }
                public class OldAttribute : System.Attribute { }
                [Old] public readonly partial struct Amount { public Amount(decimal value) { Value = value; } public decimal Value { get; } }
                [Old] public sealed partial class Label { public string Text { get; set; } }
            #if NET8_0
                [Key] public readonly partial record struct Id(int Value);
                [Key] public readonly partial record struct Name(string Value);
            #endif
            }
            """);
        workspace.Write("Old/global.json", $$"""{ "sdk": { "version": "{{OldestSdk}}", "rollForward": "disable" } }""");
        return workspace.RunInAsync("Old", "build");
    }

    internal static async Task<string> PackScribeAsync(Workspace workspace, params string[] others)
    {
        var feed = Path.Combine(workspace.Root, "scribe");

        // Packing Scribe builds its companion, but doesn't restore it. A fresh checkout has nothing restored yet.
        (await Tool.RunAsync(
            SdkPackage.RepositoryRoot, null, "restore", Path.Combine("Scribe.Ink", "Scribe.Ink.csproj"))).ShouldSucceed();
        foreach (var project in others.Prepend("Scribe.Fixes").Prepend("Scribe"))
        {
            (await Tool.RunAsync(
                SdkPackage.RepositoryRoot, null, "pack", Path.Combine(project, project + ".csproj"), "-c", "Release", "-o", feed,
                "-p:TemplateSdkVersion=" + workspace.SdkVersion))
                .ShouldSucceed();
        }

        var version = Path.GetFileNameWithoutExtension(
            Directory.GetFiles(feed, "BulletsForHumanity.Scribe.Fixes.*.nupkg").Single())["BulletsForHumanity.Scribe.Fixes.".Length..];
        workspace.AddFeed("scribe", feed, ["BulletsForHumanity.Scribe", "BulletsForHumanity.Scribe.Fixes", .. others.Select(static other => "BulletsForHumanity." + other)]);
        return version;
    }

    [Fact]
    public async Task The_quick_start_in_the_readme_works()
    {
        using var workspace = sdk.CreateWorkspace();
        var version = await PackScribeAsync(workspace);
        using (var package = await System.IO.Compression.ZipFile.OpenReadAsync(
            Path.Combine(workspace.Root, "scribe", $"BulletsForHumanity.Scribe.{version}.nupkg"), TestContext.Current.CancellationToken))
        {
            package.GetEntry("skills/scribe/SKILL.md").ShouldNotBeNull("The skill for coding agents is missing");
        }

        var readme = await File.ReadAllTextAsync(
            Path.Combine(SdkPackage.RepositoryRoot, "README.md"), TestContext.Current.CancellationToken);
        var blocks = readme[readme.IndexOf("### Step by Step", StringComparison.Ordinal)..].ReplaceLineEndings("\n")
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

    /// <summary>
    ///     The .NET SDK keeps one analyzer DLL of each name, so without a version in Scribe's name one of the
    ///     libraries would run with the other's Scribe.
    /// </summary>
    [Fact]
    public async Task Libraries_with_incompatible_versions_of_Scribe_work_in_one_app()
    {
        using var workspace = sdk.CreateWorkspace();
        var version = await PackScribeAsync(workspace);
        await Workspace.DownloadAsync("BulletsForHumanity.Scribe", "0.5.11", Path.Combine(workspace.Root, "scribe"));
        foreach (var (name, scribe, roslyn, ns, shape) in new[]
        {
            // Each generator needs a method that the other's Scribe doesn't have.
            ("New", version, "4.8.0", "Scribe", "Stencil.Types()"),
            ("Old", "0.5.11", "5.3.0", "Scribe.Shapes", "Stencil.ExposeAnyType()"),
        })
        {
            workspace.Project(
                name, "Analyzer", "",
                $"""
                <PackageReference Include="BulletsForHumanity.Scribe" Version="{scribe}" PrivateAssets="all" />
                <PackageReference Include="Microsoft.CodeAnalysis.CSharp" Version="{roslyn}" PrivateAssets="all" />
                """,
                $$"""
                using Microsoft.CodeAnalysis;
                using {{ns}};

                [Generator]
                public sealed class {{name}}Generator : IIncrementalGenerator
                {
                    private static readonly TypeShape s_shape = {{shape}};

                    public void Initialize(IncrementalGeneratorInitializationContext context) =>
                        context.RegisterPostInitializationOutput(static output => output.AddSource(
                            "{{name}}.g.cs", "internal static class {{name}}; // " + s_shape.GetType().Name));
                }
                """);
            await workspace.PackAsync(name);
            workspace.AddFeed(name, Path.Combine(workspace.Root, "out-" + name), name);
        }

        workspace.Write(
            "App/App.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <ItemGroup>
                <PackageReference Include="New" Version="1.0.0" />
                <PackageReference Include="Old" Version="1.0.0" />
              </ItemGroup>
            </Project>
            """);
        workspace.Write("App/Code.cs", "public class Uses { public object[] Both = [typeof(New), typeof(Old)]; }");

        (await workspace.RunAsync("build", "App")).ShouldSucceed();
    }

    [Fact]
    public async Task A_setting_that_would_disable_the_rules_stops_the_build_of_the_library()
    {
        using var workspace = sdk.CreateWorkspace();
        var version = await PackScribeAsync(workspace);
        workspace.Project(
            "Rules", "Analyzer", "<ScribeRuleIds>SHOP9500</ScribeRuleIds>",
            $"""
            <PackageReference Include="Microsoft.CodeAnalysis.CSharp.Workspaces" Version="4.8.0" PrivateAssets="all" />
            <PackageReference Include="BulletsForHumanity.Scribe.Fixes" Version="{version}" PrivateAssets="all" />
            """);

        (await workspace.RunAsync("build", "Rules")).Output.ShouldContain("error SCRIBE906");
    }

    [Fact]
    public async Task A_rule_library_ships_its_rules_and_fixes_under_its_own_IDs()
    {
        using var workspace = sdk.CreateWorkspace();
        var version = await PackScribeAsync(workspace);
        workspace.Project(
            "Rules", "Analyzer",
            "<ScribeRuleIds>SHOP9000</ScribeRuleIds><ScribeHeader>false</ScribeHeader><TreatWarningsAsErrors>true</TreatWarningsAsErrors><NoWarn>$(NoWarn);RS2008</NoWarn>",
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
            "analyzers/dotnet/cs/Rules.dll", $"analyzers/dotnet/cs/Scribe.{version}.dll", $"analyzers/dotnet/cs/Scribe.Fixes.{version}.dll",
        ]);
        app.Output.ShouldContain("warning HUBS1: Hubs are on", customMessage: app.Output);
        app.Output.ShouldContain("error SHOP9005", customMessage: app.Output);
        File.ReadAllText(Directory.GetFiles(Path.Combine(workspace.Repository, "App"), "Hub.g.cs", SearchOption.AllDirectories).Single())
            .ShouldBe("// <auto-generated/>\n#nullable enable\n\ninternal static class Hub;\n");

        // The oldest compiler that can load Scribe. CI installs it next to the current one.
        if (await workspace.HasDotnetAsync(OldestSdk))
        {
            var old = await BuildWithOldestSdkAsync(workspace);
            old.Output.ShouldContain("error SHOP9005", customMessage: old.Output);
            old.Output.ShouldContain("warning HUBS1", customMessage: old.Output);
            old.Output.ShouldNotContain("CS9057");
            old.Output.ShouldNotContain("error CS", customMessage: old.Output);
        }
    }
}
