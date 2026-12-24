using System.IO.Compression;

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

    public Task<ToolResult> RunAsync(params string[] arguments) =>
        Tool.RunAsync(Repository, _nugetPackages, arguments);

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
