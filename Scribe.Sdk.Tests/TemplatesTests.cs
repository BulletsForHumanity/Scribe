using System.Text.RegularExpressions;

namespace Scribe.Sdk.Tests;

/// <summary>Creates projects from the packed templates, builds them and runs their tests.</summary>
public sealed class TemplatesTests(SdkPackage sdk)
{
    [Fact]
    public async Task A_new_library_builds_tests_itself_and_shows_its_own_warning()
    {
        using var workspace = sdk.CreateWorkspace();
        var templates = await InstallAsync(workspace);
        await Task.WhenAll(
            CheckAsync("Shop.Rules", "SHOP", "42 comes before 43: True. As JSON: 42", 7, "--prefix", "SHOP"),
            CheckAsync("my-rules", "MY", "Handled", 6, "--no-generator"));

        async Task CheckAsync(string name, string prefix, string output, int tests, params string[] options)
        {
            await templates.NewAsync("scribe", ".", ["-n", name, .. options]);
            await templates.NewAsync("scribe-shape", name, "-n", "Order", "--rules", name);
            // See ScribePackagesTests: a shared compiler looks for Scribe where an earlier test run had it.
            var build = await workspace.RunInAsync(name, "build", "-p:UseSharedCompilation=false");
            var test = await workspace.RunInAsync(name, "test", "--no-build");
            var run = await workspace.RunInAsync(name, "run", "--no-build", "--project", name + ".Sample");

            build.ShouldSucceed();
            Regex.Matches(build.Output, @"warning (\w+)").Select(static found => found.Groups[1].Value).Distinct()
                .ShouldBe([prefix + "002"], build.Output);
            test.ShouldSucceed();
            test.Output.ShouldContain($"total: {tests}");
            run.Output.ShouldContain(output);
            FilesWithPlaceholders(Path.Combine(workspace.Repository, name)).ShouldBeEmpty();
        }
    }

    [Fact]
    public async Task Local_rules_join_the_solution_and_use_no_central_versions()
    {
        using var workspace = sdk.CreateWorkspace();
        var templates = await InstallAsync(workspace);
        workspace.Write("Shop.slnx", "<Solution />");
        workspace.Write("Directory.Packages.props", """
            <Project><PropertyGroup><ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally></PropertyGroup></Project>
            """);
        await templates.NewAsync("scribe", ".", "-n", "Shop.Rules", "--local", "--no-generator");
        await templates.NewAsync("scribe-shape", ".", "-n", "Order", "--rules", "Shop.Rules", "--no-test");
        workspace.Write("App/App.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <ItemGroup>
                <ProjectReference Include="../Shop.Rules/Shop.Rules.csproj" OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
              </ItemGroup>
            </Project>
            """);
        workspace.Write("App/Code.cs", "public class PayHandler; public class BigOrder;");

        var build = await workspace.RunInAsync("App", "build", "-p:UseSharedCompilation=false");

        File.ReadAllText(Path.Combine(workspace.Repository, "Shop.slnx")).ShouldContain("Shop.Rules/Shop.Rules.csproj");
        Directory.GetFiles(Path.Combine(workspace.Repository, "Shop.Rules")).Select(static file => Path.GetFileName(file))
            .Order(StringComparer.Ordinal).ShouldBe(["HandlerRules.cs", "OrderRules.cs", "Shop.Rules.csproj"]);
        build.ShouldSucceed();
        build.Output.ShouldContain("warning SHOP002");
        build.Output.ShouldContain("warning SHOP9005");
    }

    private static IEnumerable<string> FilesWithPlaceholders(string directory) =>
        Directory.GetFiles(directory, "*", SearchOption.AllDirectories)
            .Where(static file => !Regex.IsMatch(file, @"[\\/](obj|bin)[\\/]"))
            .Where(static file => Regex.IsMatch(file + File.ReadAllText(file), @"Template.Rules|TMPL|0\.0\.0-|#if|#endif"));

    private static async Task<Templates> InstallAsync(Workspace workspace)
    {
        await ScribePackagesTests.PackScribeAsync(workspace, "Scribe.Testing", "Scribe.Templates");
        var templates = new Templates(workspace);
        var package = Directory.GetFiles(Path.Combine(workspace.Root, "scribe"), "*.Templates.*.nupkg").Single();
        await templates.RunAsync(".", "install", package);
        return templates;
    }

    // Keeps the templates out of the developer's own `dotnet new`.
    private sealed class Templates(Workspace workspace)
    {
        public Task NewAsync(string template, string folder, params string[] options) => RunAsync(folder, [template, .. options]);

        public async Task RunAsync(string folder, params string[] arguments) =>
            (await workspace.RunInAsync(folder, ["new", .. arguments, "--debug:custom-hive", Path.Combine(workspace.Root, "hive")]))
                .ShouldSucceed();
    }
}
