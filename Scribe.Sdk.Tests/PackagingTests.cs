namespace Scribe.Sdk.Tests;

public sealed class PackagingTests(SdkPackage sdk)
{
    private const string Roslyn = """
        <PackageReference Include="Microsoft.CodeAnalysis.CSharp.Workspaces" Version="4.8.0" PrivateAssets="all" />
        """;

    private const string PrivateDependency = """
        <PackageReference Include="System.IO.Hashing" Version="9.0.0" PrivateAssets="all" />
        """;

    [Theory]
    [InlineData("4.8.0")]
    [InlineData("4.14.0")]
    [InlineData("5.3.0")]
    public async Task Analyzer_bundles_only_what_the_compiler_lacks(string roslyn)
    {
        using var workspace = sdk.CreateWorkspace();
        workspace.Project("Ana", "Analyzer", items: Roslyn.Replace("4.8.0", roslyn, StringComparison.Ordinal) + PrivateDependency);

        var files = await workspace.PackAsync("Ana");

        files.Where(f => f.EndsWith(".dll", StringComparison.Ordinal))
            .ShouldBe(["analyzers/dotnet/cs/Ana.dll", "analyzers/dotnet/cs/System.IO.Hashing.dll"]);
    }

    [Fact]
    public async Task Analyzer_keeps_a_dependency_newer_than_the_compiler_has()
    {
        using var workspace = sdk.CreateWorkspace();
        workspace.Project(
            "Ana", "Analyzer",
            items: Roslyn + """<PackageReference Include="System.Memory" Version="4.6.3" PrivateAssets="all" />""");

        (await workspace.PackAsync("Ana")).ShouldContain("analyzers/dotnet/cs/System.Memory.dll");
    }

    [Fact]
    public async Task Packing_a_library_alone_restores_and_embeds_its_companions()
    {
        using var workspace = sdk.CreateWorkspace();
        workspace.Project("Lib", "Library", items: """<ScribeCompanion Include="../Gen/Gen.csproj" />""");
        workspace.Project(
            "Gen", "Companion", items: Roslyn + """<ProjectReference Include="../Lib/Lib.csproj" PrivateAssets="all" />""");

        var files = await workspace.PackAsync("Lib");

        files.ShouldContain("lib/netstandard2.0/Lib.dll");
        files.ShouldContain("lib/netstandard2.0/Lib.xml");
        files.Where(f => f.StartsWith("analyzers/", StringComparison.Ordinal))
            .ShouldBe(["analyzers/dotnet/cs/Gen.dll"]);
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("<IsPackable>true</IsPackable>", true)]
    public async Task Packing_leaves_out_a_solution_local_generator_unless_it_asks(string property, bool isPacked)
    {
        using var workspace = sdk.CreateWorkspace();
        workspace.Project("Gen", "Meta", property, Roslyn);
        var output = Path.Combine(workspace.Root, "out");

        (await workspace.RunAsync("pack", "Gen", "-o", output, $"-p:ScribeRoot={workspace.Root}")).ShouldSucceed();

        Directory.Exists(output).ShouldBe(isPacked);
        File.Exists(Path.Combine(workspace.Artifacts, "Gen.Directory.Packages.targets")).ShouldBe(isPacked);
    }

    [Theory]
    [InlineData("", false, 0)]
    [InlineData("<ScribeMetaAsPackage>true</ScribeMetaAsPackage>", false, 1)]
    [InlineData("<ScribeMetaAsPackage>true</ScribeMetaAsPackage>", true, 0)]
    public async Task A_debug_build_packs_a_solution_local_generator_only_on_request_and_outside_of_ci(
        string property, bool isCi, int packages)
    {
        using var workspace = sdk.CreateWorkspace();
        workspace.Write("Directory.Build.props", $"<Project><PropertyGroup>{property}</PropertyGroup></Project>");
        workspace.Project("Gen", "Meta", items: Roslyn);

        (await workspace.RunAsync(
            "build", "Gen", $"-p:ScribeRoot={workspace.Root}", $"-p:ContinuousIntegrationBuild={(isCi ? "true" : "false")}")).ShouldSucceed();

        workspace.LocalPackages().Length.ShouldBe(packages);
    }

    [Fact]
    public async Task Project_properties_of_a_library_and_its_companions_reach_the_package()
    {
        using var workspace = sdk.CreateWorkspace();
        workspace.Project(
            "Lib", "Library",
            items: """<ScribeCompanion Include="../Gen/Gen.csproj" /><ScribeProjectProperty Include="ShopHubs" />""");
        workspace.Project(
            "Gen", "Companion",
            items: Roslyn + """<ScribeProjectProperty Include="ShopHubs" /><ScribeProjectProperty Include="ShopCarts" />""");

        var files = await workspace.PackAsync("Lib");
        files.ShouldContain("build/Lib.props");
        files.ShouldContain("buildTransitive/Lib.props");
        File.ReadAllLines(Directory.GetFiles(workspace.Root, "scribe.properties.props", SearchOption.AllDirectories).Single())
            .Select(static line => line.Trim()).Where(static line => line.StartsWith("<Compiler", StringComparison.Ordinal))
            .ShouldBe(["<CompilerVisibleProperty Include=\"ShopHubs\" />", "<CompilerVisibleProperty Include=\"ShopCarts\" />"]);
    }

    [Fact]
    public async Task An_older_SDK_gets_an_error_that_names_the_one_it_needs()
    {
        using var workspace = sdk.CreateWorkspace();
        workspace.Project("Ana", "Analyzer", items: Roslyn);

        var build = await workspace.RunAsync("build", "Ana", "-p:NETCoreSdkVersion=9.0.306");

        // Visual Studio compiles with its own compiler, so there the SDK's age doesn't matter.
        if (Tool.IsVisualStudio)
        {
            build.Output.ShouldNotContain("needs the .NET SDK 10");
            return;
        }

        build.Output.ShouldContain("needs the .NET SDK 10 or newer, and this is 9.0.306");
        build.Output.ShouldNotContain("CS1617");
    }

    [Fact]
    public async Task Companions_of_a_referenced_library_are_restored_too()
    {
        using var workspace = sdk.CreateWorkspace();
        const string pack = "<GeneratePackageOnBuild>true</GeneratePackageOnBuild>";
        workspace.Project("Top", "Library", items: """<ProjectReference Include="../Lib/Lib.csproj" />""");
        workspace.Project("Lib", "Library", pack, """<ScribeCompanion Include="../Gen/Gen.csproj" />""");
        workspace.Project("Gen", "Companion", items: Roslyn);

        (await workspace.RunAsync("build", "Top")).ShouldSucceed();
    }

    [Fact]
    public async Task List_patterns_and_ranges_compile()
    {
        using var workspace = sdk.CreateWorkspace();
        workspace.Project(
            "Ana", "Analyzer", items: Roslyn,
            code: "public static class Ends { public static string Trim(string text) => text is ['(', .., ')'] ? text[1..^1] : text; }");

        (await workspace.RunAsync("build", "Ana")).ShouldSucceed();
    }

    [Fact]
    public async Task Polyfills_dont_clash_when_a_project_sees_the_internals_of_another()
    {
        using var workspace = sdk.CreateWorkspace();
        workspace.Project("Rules", "Analyzer", items: Roslyn + """<InternalsVisibleTo Include="Fixes" />""");
        workspace.Project(
            "Fixes", "Analyzer", "<TreatWarningsAsErrors>true</TreatWarningsAsErrors>",
            Roslyn + """<ProjectReference Include="../Rules/Rules.csproj" />""",
            "public static class Ends { public static string Trim(string text) => text[1..^1]; }");

        (await workspace.RunAsync("build", "Fixes")).ShouldSucceed();
    }

    [Fact]
    public async Task Packaging_defaults_can_be_overridden()
    {
        using var workspace = sdk.CreateWorkspace();
        workspace.Project("Ana", "Analyzer", "<IncludeBuildOutput>true</IncludeBuildOutput>", Roslyn);

        (await workspace.PackAsync("Ana")).ShouldContain("lib/netstandard2.0/Ana.dll");
    }

    [Fact]
    public async Task Target_frameworks_and_polyfills_work_together()
    {
        using var workspace = sdk.CreateWorkspace();
        workspace.Project(
            "Lib", "Library", "<TargetFrameworks>netstandard2.0;net6.0;net10.0</TargetFrameworks>",
            code: "public record Thing(int Id) { public required string Name { get; init; } }");

        var files = await workspace.PackAsync("Lib");

        files.Count(f => f.EndsWith("/Lib.dll", StringComparison.Ordinal)).ShouldBe(3);
    }

    [Fact]
    public async Task Project_type_is_required()
    {
        using var workspace = sdk.CreateWorkspace();
        workspace.Project("Lib", "");

        var result = await workspace.RunAsync("build", "Lib");

        result.ExitCode.ShouldNotBe(0);
        result.Output.ShouldContain("<ScribeSdkProjectType> is required");
    }
}
