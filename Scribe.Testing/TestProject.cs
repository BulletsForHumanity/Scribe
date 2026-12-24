using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Scribe.Testing;

/// <summary>
///     A small C# project to run an analyzer, a generator or a code fix on. Immutable: every
///     <c>With</c> method returns a new project.
/// </summary>
/// <remarks>
///     <para>It references the .NET framework that the test runs on. It doesn't reference anything else, and
///     compiles with preview language features and nullable enabled.</para>
///     <para>Mark the diagnostics that a source should have with <c>{|ID:code|}</c>, and check them
///     with <see cref="AssertDiagnosticsAsync"/>.</para>
/// </remarks>
public sealed partial class TestProject
{
    /// <summary>The path of the first source file, unless another one is given.</summary>
    public const string DefaultPath = "Test.cs";

    private static readonly Lazy<ImmutableArray<MetadataReference>> s_frameworkReferences =
        new(LoadFrameworkReferences);

    private readonly ImmutableArray<TestFile> _files;
    private readonly ImmutableArray<MetadataReference> _references;
    private readonly ImmutableDictionary<string, string> _properties;
    private readonly string _assemblyName;
    private readonly bool _allowsCompilerErrors;

    /// <summary>Create a project with one source file.</summary>
    /// <param name="source">C# code, optionally with <c>{|ID:code|}</c> marks.</param>
    public TestProject(string source)
        : this(
            [TestFile.Parse(DefaultPath, source)],
            s_frameworkReferences.Value,
            ImmutableDictionary<string, string>.Empty,
            "TestProject",
            allowsCompilerErrors: false)
    {
    }

    private TestProject(
        ImmutableArray<TestFile> files,
        ImmutableArray<MetadataReference> references,
        ImmutableDictionary<string, string> properties,
        string assemblyName,
        bool allowsCompilerErrors)
    {
        _files = files;
        _references = references;
        _properties = properties;
        _assemblyName = assemblyName;
        _allowsCompilerErrors = allowsCompilerErrors;
    }

    /// <summary>The code of the first file, without marks.</summary>
    public string Source => _files[0].Code;

    /// <summary>The paths of all files, in the order they were added.</summary>
    public IEnumerable<string> Paths => _files.Select(static file => file.Path);

    /// <summary>The code of the file at <paramref name="path"/>, without marks.</summary>
    /// <exception cref="ArgumentException">The project has no such file.</exception>
    public string this[string path] =>
        _files.FirstOrDefault(file => file.Path == path)?.Code
        ?? throw new ArgumentException(
            $"The project has no file '{path}'. It has: {string.Join(", ", Paths)}.", nameof(path));

    /// <summary>Add a file, or replace the one at the same path.</summary>
    public TestProject WithFile(string path, string source)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        var file = TestFile.Parse(path, source);
        var index = _files.ToList().FindIndex(existing => existing.Path == path);
        return With(files: index < 0 ? _files.Add(file) : _files.SetItem(index, file));
    }

    /// <summary>Reference the assembly that declares <paramref name="type"/>.</summary>
    public TestProject WithReference(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return WithReference(MetadataReference.CreateFromFile(type.Assembly.Location));
    }

    /// <summary>Reference another test project. It is compiled first, and has to compile.</summary>
    public TestProject WithReference(TestProject project)
    {
        ArgumentNullException.ThrowIfNull(project);
        var compilation = project.ToCompilation();
        CompilerErrors.ThrowIfAny(compilation, "The referenced project doesn't compile.");

        // As an image, not as a compilation reference: that is what a generator sees of a
        // project it doesn't have open, and it carries the references' own references.
        using var image = new MemoryStream();
        var result = compilation.Emit(image);
        if (!result.Success)
        {
            throw new TestFailedException("The referenced project can't be emitted.");
        }

        return With(references: _references
            .AddRange(project._references.Where(reference => !_references.Contains(reference)))
            .Add(MetadataReference.CreateFromImage(image.ToArray(), filePath: project._assemblyName + ".dll")));
    }

    /// <summary>Add a metadata reference.</summary>
    public TestProject WithReference(MetadataReference reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        return With(references: _references.Add(reference));
    }

    /// <summary>
    ///     Set an MSBuild property, as an analyzer or generator reads it from <c>build_property.*</c>.
    /// </summary>
    /// <remarks>
    ///     In a real project, the property only arrives when a <c>CompilerVisibleProperty</c> item names it.
    /// </remarks>
    public TestProject WithProperty(string name, string value)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        return With(properties: _properties.SetItem(name, value));
    }

    /// <summary>Set the assembly name. Projects that reference each other need different ones.</summary>
    public TestProject WithAssemblyName(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        return With(assemblyName: name);
    }

    /// <summary>
    ///     Accept source that doesn't compile. Without this, analyzing or fixing it fails the test,
    ///     because a typo in the source often hides the diagnostic that the test is about.
    /// </summary>
    public TestProject AllowingCompilerErrors() => With(allowsCompilerErrors: true);

    /// <summary>Compile the project, without running analyzers or generators.</summary>
    public CSharpCompilation ToCompilation() =>
        CSharpCompilation.Create(
            _assemblyName,
            _files.Select(static file => file.ToSyntaxTree()),
            _references,
            CompilationOptions);

    internal static CSharpParseOptions ParseOptions { get; } =
        CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);

    private static CSharpCompilationOptions CompilationOptions { get; } =
        new(OutputKind.DynamicallyLinkedLibrary,
            allowUnsafe: true,
            nullableContextOptions: NullableContextOptions.Enable);

    private TestProject With(
        ImmutableArray<TestFile>? files = null,
        ImmutableArray<MetadataReference>? references = null,
        ImmutableDictionary<string, string>? properties = null,
        string? assemblyName = null,
        bool? allowsCompilerErrors = null) =>
        new(files ?? _files,
            references ?? _references,
            properties ?? _properties,
            assemblyName ?? _assemblyName,
            allowsCompilerErrors ?? _allowsCompilerErrors);

    private void ThrowOnUnexpectedCompilerErrors(Compilation compilation)
    {
        if (!_allowsCompilerErrors)
        {
            CompilerErrors.ThrowIfAny(
                compilation,
                $"The source doesn't compile. Call {nameof(AllowingCompilerErrors)}() if that is intended.");
        }
    }

    private static ImmutableArray<MetadataReference> LoadFrameworkReferences()
    {
        var paths = AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string
            ?? throw new InvalidOperationException("The runtime doesn't list its assemblies.");

        // The list also holds the test's own dependencies. Those are left out, so a test
        // names what its source needs, and a missing reference shows.
        var framework = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        return
        [
            .. paths.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
                .Where(path => Path.GetDirectoryName(path) == framework)
                .Select(static path => MetadataReference.CreateFromFile(path)),
        ];
    }
}
