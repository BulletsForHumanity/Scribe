namespace Scribe.Testing;

/// <summary>An assertion of the test kit failed. Every test framework reports it as a failed test.</summary>
public sealed class TestFailedException : Exception
{
    /// <summary>Create the exception without a message.</summary>
    public TestFailedException()
    {
    }

    /// <summary>Create the exception with a message.</summary>
    public TestFailedException(string message)
        : base(message)
    {
    }

    /// <summary>Create the exception with a message and its cause.</summary>
    public TestFailedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
