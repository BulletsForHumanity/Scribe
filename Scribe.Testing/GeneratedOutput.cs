using Microsoft.CodeAnalysis;

namespace Scribe.Testing;

/// <summary>What a generator produced for a <see cref="TestProject"/>.</summary>
public sealed class GeneratedOutput
{
    internal GeneratedOutput(GeneratorDriverRunResult result, Compilation compilation)
    {
        Result = result;
        Compilation = compilation;
        Files = result.Results
            .SelectMany(static generator => generator.GeneratedSources)
            .ToDictionary(
                static source => source.HintName,
                static source => source.SourceText.ToString(),
                StringComparer.Ordinal);
    }

    /// <summary>The generated code by hint name, such as <c>Widget.g.cs</c>.</summary>
    public IReadOnlyDictionary<string, string> Files { get; }

    /// <summary>The project's compilation with the generated code in it.</summary>
    public Compilation Compilation { get; }

    /// <summary>Roslyn's own result, with diagnostics and tracked steps.</summary>
    public GeneratorDriverRunResult Result { get; }

    /// <summary>The code of the only generated file.</summary>
    /// <exception cref="TestFailedException">There are no files, or several.</exception>
    public string SingleFile() =>
        Files.Count == 1
            ? Files.Values.First()
            : throw new TestFailedException(
                $"Expected one generated file, but there are {Files.Count}: {string.Join(", ", Files.Keys)}.");

    /// <summary>Check that the project compiles together with the generated code.</summary>
    /// <exception cref="TestFailedException">It doesn't.</exception>
    public GeneratedOutput AssertCompiles()
    {
        CompilerErrors.ThrowIfAny(Compilation, "The project doesn't compile with the generated code.");
        return this;
    }
}
