using Microsoft.CodeAnalysis;
using Scribe;

namespace Template_Rules;

/// <summary>Writes <c>[Key]</c>, and the code of every type that has it.</summary>
[Generator]
public sealed class KeyGenerator : IIncrementalGenerator
{
    /// <inheritdoc/>
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        context.RegisterPostInitializationOutput(static output => output.AddSource("KeyAttribute.g.cs", """
            namespace Template_Rules
            {
                /// <summary>Gives a type that wraps one value parsing, formatting, comparison and JSON.</summary>
                [global::System.AttributeUsage(global::System.AttributeTargets.Struct | global::System.AttributeTargets.Class)]
                internal sealed class KeyAttribute : global::System.Attribute
                {
                }
            }
            """));

        // The same shape as in the rules. For code of your own, use KeyRules.Key.Select(...) and Quill.
        context.Implement(KeyRules.Key, ValueFeatures.All);
    }
}
