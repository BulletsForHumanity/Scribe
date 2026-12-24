using System.IO.Compression;
using System.Reflection;

[assembly: AssemblyFixture(typeof(Scribe.Sdk.Tests.SdkPackage))]

namespace Scribe.Sdk.Tests;

/// <summary>Packs Scribe.Sdk once and gives every test an empty workspace that uses it.</summary>
public sealed class SdkPackage : IAsyncLifetime
{
    private static readonly string[] s_scribePackages = ["Scribe", "Scribe.Fixes", "Scribe.Testing", "Scribe.Templates"];

    private readonly string _root = Path.Combine(Path.GetTempPath(), "scribe-sdk-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly Lazy<Task<string>> _scribeFeed;
    private string _version = "";

    public SdkPackage() => _scribeFeed = new(PackScribeAsync);

    public static string RepositoryRoot { get; } = Path.GetFullPath(
        typeof(SdkPackage)
            .Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(a => a.Key == "RepositoryRoot")
            .Value!
    );

    private string Feed => Path.Combine(_root, "feed");

    public async ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(Feed);
        var sdkProject = Path.Combine(RepositoryRoot, "Scribe.Sdk", "Scribe.Sdk.csproj");
        var pack = await Tool.RunAsync(RepositoryRoot, null, "pack", sdkProject, "-c", "Release", "-o", Feed);
        pack.ShouldSucceed();

        const string id = "BulletsForHumanity.Scribe.Sdk.";
        _version = Path.GetFileNameWithoutExtension(Directory.GetFiles(Feed, id + "*.nupkg").Single())[id.Length..];

        // Unpacks the SDK before the tests start, so they don't all try to at the same moment.
        using var warmUp = CreateWorkspace();
        warmUp.Project("Lib", "Library");
        (await warmUp.RunAsync("restore", "Lib")).ShouldSucceed();
    }

    public Workspace CreateWorkspace()
    {
        var workspace = new Workspace(
            Path.Combine(_root, Guid.NewGuid().ToString("N")[..8]),
            Path.Combine(_root, "packages")
        );

        // The feed is the only source for the SDK, so a published version can't stand in for it.
        workspace.Write(
            "nuget.config",
            $"""
            <configuration>
              <packageSources>
                <clear />
                <add key="feed" value="{Feed}" />
                <add key="nuget" value="https://api.nuget.org/v3/index.json" />
              </packageSources>
              <packageSourceMapping>
                <packageSource key="feed"><package pattern="BulletsForHumanity.Scribe.Sdk" /></packageSource>
                <packageSource key="nuget"><package pattern="*" /></packageSource>
              </packageSourceMapping>
            </configuration>
            """
        );
        workspace.Write(
            "global.json",
            $$"""{ "msbuild-sdks": { "BulletsForHumanity.Scribe.Sdk": "{{_version}}" } }"""
        );
        return workspace;
    }

    /// <summary>Gives a workspace Scribe's own packages, in the folder <c>scribe</c>, and returns their version.</summary>
    public async Task<string> AddScribeAsync(Workspace workspace)
    {
        var feed = Path.Combine(workspace.Root, "scribe");
        Directory.CreateDirectory(feed);
        foreach (var package in Directory.GetFiles(await _scribeFeed.Value, "*.nupkg"))
        {
            File.Copy(package, Path.Combine(feed, Path.GetFileName(package)));
        }

        workspace.AddFeed("scribe", feed, [.. s_scribePackages.Select(static name => "BulletsForHumanity." + name)]);
        const string id = "BulletsForHumanity.Scribe.Fixes.";
        return Path.GetFileNameWithoutExtension(Directory.GetFiles(feed, id + "*.nupkg").Single())[id.Length..];
    }

    // Once for all tests: they run at the same time, and two builds of one project write the same files.
    private async Task<string> PackScribeAsync()
    {
        var feed = Path.Combine(_root, "scribe");

        // Packing Scribe builds its companion, but doesn't restore it. A fresh checkout has nothing restored yet.
        (await Tool.RunAsync(RepositoryRoot, null, "restore", Path.Combine("Scribe.Ink", "Scribe.Ink.csproj"))).ShouldSucceed();
        foreach (var project in s_scribePackages)
        {
            (await Tool.RunAsync(
                RepositoryRoot, null, "pack", Path.Combine(project, project + ".csproj"), "-c", "Release", "-o", feed,
                "-p:TemplateSdkVersion=" + _version))
                .ShouldSucceed();
        }

        return feed;
    }

    public ValueTask DisposeAsync()
    {
        Workspace.Delete(_root);
        return default;
    }

    /// <summary>The paths of the files in the one package in <paramref name="directory"/>.</summary>
    public static string[] FilesIn(string directory)
    {
        using var zip = ZipFile.OpenRead(Directory.GetFiles(directory, "*.nupkg").Single());
        return [.. zip.Entries.Select(e => e.FullName).Order(StringComparer.Ordinal)];
    }
}
