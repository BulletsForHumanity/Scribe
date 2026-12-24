using System.Diagnostics;

namespace Scribe.Sdk.Tests;

public sealed record ToolResult(string Command, int ExitCode, string Output)
{
    public void ShouldSucceed() => ExitCode.ShouldBe(0, $"{Command}\n{Output}");
}

internal static class Tool
{
    public static bool IsVisualStudio => _msbuild is not null;

    // Set in CI to run the workspaces through Visual Studio's MSBuild, which runs on .NET Framework.
    private static readonly string? _msbuild = Environment.GetEnvironmentVariable("SCRIBE_SDK_TESTS_MSBUILD") is { Length: > 0 } path
        ? path
        : null;

    /// <summary>
    ///     Runs a <c>dotnet</c> command without the settings the surrounding test run put in the
    ///     environment. Only <c>build</c>, <c>restore</c> and <c>pack -o</c> translate to MSBuild.
    /// </summary>
    public static Task<ToolResult> RunAsync(string directory, string? nugetPackages, params string[] arguments) =>
        // The package under test itself (no nugetPackages) is always packed with dotnet.
        _msbuild is null || nugetPackages is null
            ? RunDotnetAsync(directory, nugetPackages, arguments)
            : RunAsync(new ProcessStartInfo(_msbuild, ToMSBuild(directory, arguments)), directory, nugetPackages);

    /// <summary>The same, always with <c>dotnet</c>.</summary>
    public static Task<ToolResult> RunDotnetAsync(string directory, string? nugetPackages, params string[] arguments) =>
        RunAsync(new ProcessStartInfo("dotnet", arguments), directory, nugetPackages);

    private static async Task<ToolResult> RunAsync(ProcessStartInfo start, string directory, string? nugetPackages)
    {
        start.WorkingDirectory = directory;
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;

        foreach (var name in start.Environment.Keys.Where(IsBuildSetting).ToArray())
            start.Environment.Remove(name);

        start.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        start.Environment["DOTNET_CLI_UI_LANGUAGE"] = "en";
        if (nugetPackages is not null)
            start.Environment["NUGET_PACKAGES"] = nugetPackages;

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return new ToolResult(
            $"{start.FileName} {string.Join(' ', start.ArgumentList)}", process.ExitCode, await output + await error);
    }

    private static string[] ToMSBuild(string directory, string[] arguments)
    {
        var project = Path.Combine(directory, arguments[1], arguments[1] + ".csproj");
        return arguments[0] switch
        {
            "restore" => [project, "-t:Restore", .. arguments[2..]],
            "build" => [project, "-restore", .. arguments[2..]],
            "pack" => [project, "-restore", "-t:Pack", "-p:Configuration=Release", "-p:PackageOutputPath=" + arguments[3], .. arguments[4..]],
            _ => throw new ArgumentException($"No MSBuild equivalent for 'dotnet {arguments[0]}'.", nameof(arguments)),
        };
    }

    // GITHUB_ACTIONS and CI turn on ContinuousIntegrationBuild, which changes what the SDK does.
    private static bool IsBuildSetting(string name) =>
        name.StartsWith("MSBUILD", StringComparison.OrdinalIgnoreCase)
        || name.Equals("GITHUB_ACTIONS", StringComparison.OrdinalIgnoreCase)
        || name.Equals("CI", StringComparison.OrdinalIgnoreCase);
}
