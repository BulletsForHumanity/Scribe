using System.IO.Compression;
using System.Text.RegularExpressions;

namespace Scribe.Sdk.Tests;

/// <summary>A temporary directory laid out like the parent of a repository: <c>repo/</c> plus shared artifacts.</summary>
public sealed class Workspace : IDisposable
{
    private readonly string _nugetPackages;

    public Workspace(string root, string nugetPackages)
    {
        Root = root;
        _nugetPackages = nugetPackages;
        Directory.CreateDirectory(Repository);
        Write("Directory.Build.targets", "<Project />");
        Write("Directory.Build.props", "<Project />");
    }

    public string Root { get; }

    public string Repository => Path.Combine(Root, "repo");

    public string Artifacts => Path.Combine(Root, ".artifacts");

    public string Write(string path, string content)
    {
        var full = Path.Combine(Repository, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
        return full;
    }

    public void Project(
        string name, string type, string properties = "", string items = "", string code = "internal class Placeholder;")
    {
        Write(
            $"{name}/{name}.csproj",
            $"""
            <Project Sdk="BulletsForHumanity.Scribe.Sdk">
              <PropertyGroup>
                <ScribeSdkProjectType>{type}</ScribeSdkProjectType>
                {properties}
              </PropertyGroup>
              <ItemGroup>
                {items}
              </ItemGroup>
            </Project>
            """
        );
        Write($"{name}/Code.cs", code);
    }

    /// <summary>Take packages with these exact names from a local folder, and from nowhere else.</summary>
    public void AddFeed(string name, string directory, params string[] packages)
    {
        var path = Path.Combine(Repository, "nuget.config");
        var mapping = string.Concat(packages.Select(static package => $"<package pattern=\"{package}\" />"));
        File.WriteAllText(path, File.ReadAllText(path)
            .Replace("</packageSources>", $"<add key=\"{name}\" value=\"{directory}\" /></packageSources>", StringComparison.Ordinal)
            .Replace("</packageSourceMapping>", $"<packageSource key=\"{name}\">{mapping}</packageSource></packageSourceMapping>", StringComparison.Ordinal));
    }

    /// <summary>Lets every package come from every source, as in a project without its own <c>nuget.config</c>.</summary>
    public void RemoveSourceMapping()
    {
        var path = Path.Combine(Repository, "nuget.config");
        File.WriteAllText(path, Regex.Replace(File.ReadAllText(path), "<packageSourceMapping>.*</packageSourceMapping>", "", RegexOptions.Singleline));
    }

    /// <summary>Copies a published package into a local folder, for a project that needs an older version.</summary>
    public static async Task DownloadAsync(string package, string version, string directory)
    {
        using var client = new HttpClient();
        var id = package.ToLowerInvariant();
        var content = await client.GetByteArrayAsync(
            new Uri($"https://api.nuget.org/v3-flatcontainer/{id}/{version}/{id}.{version}.nupkg"), TestContext.Current.CancellationToken);
        await File.WriteAllBytesAsync(
            Path.Combine(directory, $"{package}.{version}.nupkg"), content, TestContext.Current.CancellationToken);
    }

    public Task<ToolResult> RunAsync(params string[] arguments) =>
        Tool.RunAsync(Repository, _nugetPackages, arguments);

    /// <summary>Runs <c>dotnet</c> in a folder of the repository, whose <c>global.json</c> can choose another SDK.</summary>
    public Task<ToolResult> RunInAsync(string folder, params string[] arguments) =>
        Tool.RunDotnetAsync(Path.Combine(Repository, folder), _nugetPackages, arguments);

    public async Task<bool> HasDotnetAsync(string version) =>
        (await Tool.RunDotnetAsync(Repository, _nugetPackages, "--list-sdks")).Output.Contains(version + " ", StringComparison.Ordinal);

    public async Task<string[]> PackAsync(string project, params string[] arguments)
    {
        var output = Path.Combine(Root, "out-" + project);
        (await RunAsync(["pack", project, "-o", output, .. arguments])).ShouldSucceed();
        return SdkPackage.FilesIn(output);
    }

    public string[] LocalPackages() =>
        Directory.Exists(Path.Combine(Artifacts, "packages"))
            ? [.. Directory.GetFiles(Path.Combine(Artifacts, "packages"), "*.nupkg").Select(p => Path.GetFileName(p)).Order(StringComparer.Ordinal)]
            : [];

    public string ReadNuspec(string package)
    {
        using var zip = ZipFile.OpenRead(Path.Combine(Artifacts, "packages", package));
        using var reader = new StreamReader(
            zip.Entries.Single(e => e.FullName.EndsWith(".nuspec", StringComparison.Ordinal)).Open()
        );
        return reader.ReadToEnd();
    }

    public void Dispose() => Delete(Root);

    internal static void Delete(string directory)
    {
        try
        {
            Directory.Delete(directory, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Windows keeps a file locked while a build process still winds down. It's in the temp folder.
        }
    }
}
