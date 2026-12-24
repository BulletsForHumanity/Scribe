using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Scribe.Testing;

public sealed partial class TestProject
{
    private const string UnrelatedPath = "Unrelated.cs";

    /// <summary>Run a generator and return its output.</summary>
    /// <remarks>
    ///     Call <see cref="GeneratedOutput.AssertCompiles"/> on the result, or broken output goes unnoticed.
    /// </remarks>
    /// <exception cref="TestFailedException">The generator throws.</exception>
    public GeneratedOutput Generate(IIncrementalGenerator generator)
    {
        ArgumentNullException.ThrowIfNull(generator);
        var driver = CreateDriver(generator)
            .RunGeneratorsAndUpdateCompilation(ToCompilation(), out var updated, out _);
        return new GeneratedOutput(ResultOf(driver), updated);
    }

    /// <summary>
    ///     Check that an edit to an unrelated file runs nothing again that produces output. A model
    ///     that holds a symbol, or doesn't compare by value, fails this.
    /// </summary>
    /// <param name="generator">The generator. It has to produce something for this project.</param>
    /// <param name="steps">
    ///     Names from <c>WithTrackingName</c> of steps that must be cached too.
    /// </param>
    /// <exception cref="TestFailedException">A step ran again, or there was no output to check.</exception>
    public void AssertCached(IIncrementalGenerator generator, params string[] steps)
    {
        var before = ParseUnrelated("class Unrelated { void M() { _ = 1; } }");
        var after = ParseUnrelated("class Unrelated { void M() { _ = 2; } void N() { } }");
        var compilation = ToCompilation().AddSyntaxTrees(before);
        AssertCached(
            generator, steps, compilation, compilation.ReplaceSyntaxTree(before, after), "an unrelated edit");
    }

    /// <summary>
    ///     Check that a blank line at the top of every file runs nothing again that produces output. A
    ///     model that holds a source location fails this, because everything below an edit moves.
    /// </summary>
    /// <inheritdoc cref="AssertCached(IIncrementalGenerator, string[])"/>
    public void AssertCachedWhenMoved(IIncrementalGenerator generator, params string[] steps)
    {
        var before = ToCompilation();
        var after = before.SyntaxTrees.Aggregate(before, static (compilation, tree) => compilation.ReplaceSyntaxTree(
            tree, tree.WithChangedText(tree.GetText().Replace(0, 0, "\n"))));
        AssertCached(generator, steps, before, after, "adding a blank line");
    }

    private void AssertCached(
        IIncrementalGenerator generator, string[] steps, Compilation before, Compilation after, string edit)
    {
        ArgumentNullException.ThrowIfNull(generator);
        ArgumentNullException.ThrowIfNull(steps);

        GeneratorDriver driver = CreateDriver(generator).RunGenerators(before);
        var first = ResultOf(driver);
        driver = driver.RunGenerators(after);
        var second = ResultOf(driver);

        if (first.GeneratedTrees.IsEmpty)
        {
            throw new TestFailedException("The generator produced no output, so there is nothing to check.");
        }

        var result = second.Results[0];
        var ranAgain = result.TrackedOutputSteps
            .SelectMany(static step => step.Value, static (step, run) => (step.Key, run))
            .Where(static step => RanAgain(step.run))
            .Select(static step => step.Key)
            .ToList();
        foreach (var name in steps)
        {
            if (!result.TrackedSteps.TryGetValue(name, out var runs))
            {
                throw new TestFailedException(
                    $"There is no step named '{name}'. Named steps: "
                    + string.Join(", ", result.TrackedSteps.Keys.Order(StringComparer.Ordinal)) + ".");
            }

            if (runs.Any(RanAgain))
            {
                ranAgain.Add(name);
            }
        }

        if (ranAgain.Count > 0)
        {
            throw new TestFailedException(
                $"These steps ran again after {edit}: " + string.Join(", ", ranAgain.Distinct()) + ".");
        }
    }

    // Unchanged means the step ran, but its result compared equal and nothing after it ran.
    private static bool RanAgain(IncrementalGeneratorRunStep step) =>
        step.Outputs.Any(static output =>
            output.Reason is not (IncrementalStepRunReason.Cached or IncrementalStepRunReason.Unchanged));

    private static SyntaxTree ParseUnrelated(string code) =>
        CSharpSyntaxTree.ParseText(code, ParseOptions, UnrelatedPath);

    private CSharpGeneratorDriver CreateDriver(IIncrementalGenerator generator) =>
        CSharpGeneratorDriver.Create(
            [generator.AsSourceGenerator()],
            parseOptions: ParseOptions,
            optionsProvider: new BuildProperties(_properties),
            driverOptions: new GeneratorDriverOptions(
                IncrementalGeneratorOutputKind.None,
                trackIncrementalGeneratorSteps: true));

    private static GeneratorDriverRunResult ResultOf(GeneratorDriver driver)
    {
        // Roslyn turns an exception into a warning and no output.
        var result = driver.GetRunResult();
        return result.Results.Select(static generator => generator.Exception).FirstOrDefault(static e => e is not null)
            is { } exception
                ? throw new TestFailedException("The generator threw an exception: " + exception.Message, exception)
                : result;
    }
}
