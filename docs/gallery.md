# Gallery

Well-known kinds of generators and analyzers, each written with Scribe in a few lines. They show the idea and leave out many options of the originals. A test compiles and runs every example on this page.

| Example | Known from |
| --- | --- |
| [Typed IDs](#typed-ids) | StronglyTypedId, Vogen |
| [Fast enum names](#fast-enum-names) | NetEscapades.EnumGenerators |
| [Properties that notify](#properties-that-notify) | CommunityToolkit.Mvvm |
| [Register services](#register-services) | Injectio, Scrutor |
| [Every request has one handler](#every-request-has-one-handler) | MediatR, Mediator |
| [Banned APIs](#banned-apis) | BannedApiAnalyzers |
| [Architecture rules](#architecture-rules) | ArchUnitNET, NetArchTest |
| [Async mistakes](#async-mistakes) | AsyncFixer, VS Threading Analyzers |
| [Overloads nobody writes](#overloads-nobody-writes) | Scribe itself, for the code of your own project |

To start a library of your own, run `dotnet new scribe`, see [Scribe.Templates](../Scribe.Templates/README.md).

---

## Typed IDs

`[Id] public readonly partial record struct OrderId(Guid Value);` gets parsing, formatting, comparison and JSON. The rule tells the user when something is missing, and fixes it.

```csharp
[ScribeRules]
public static class IdRules
{
    public static readonly TypeShape Id =
        Stencil.Types().WithAttribute("Shop.IdAttribute").MustBePartial("SHOP001").ShouldBeReadOnly("SHOP002");
}

[Generator]
public sealed class IdGenerator : IIncrementalGenerator
{
    public void Initialize(IncrementalGeneratorInitializationContext context) =>
        context.Implement(IdRules.Id, ValueFeatures.All);
}
```

## Fast enum names

`color.ToName()` without the reflection that `ToString()` uses on an enum:

```csharp
public sealed record EnumModel(string Type, string Namespace, string Name, string FileName, EquatableArray<string> Members);

[Generator]
public sealed class EnumGenerator : IIncrementalGenerator
{
    private static readonly Shape<EnumModel> s_enums =
        Stencil.Types().OfKind(TypeKinds.Enum).WithAttribute("Shop.FastNamesAttribute")
            // The generated class can't see a private enum.
            .Matching(static type => type.DeclaredAccessibility is Accessibility.Public or Accessibility.Internal)
            .Select<EnumModel>(static found => new EnumModel(
                found.Fqn,
                found.Symbol.ContainingNamespace is { IsGlobalNamespace: false } space ? space.ToDisplayString() : "",
                found.Symbol.ContainingType?.Name + found.Name,
                found.FileName,
                // Two members can have the same value, and a member can be called @event.
                EquatableArray.From(found.Symbol.GetMembers().OfType<IFieldSymbol>()
                    .GroupBy(static member => member.ConstantValue)
                    .Select(static same => Naming.EscapeIdentifier(same.First().Name)))));

    public void Initialize(IncrementalGeneratorInitializationContext context) =>
        context.RegisterSourceOutput(s_enums.ToProvider(context), static (output, model) =>
        {
            var quill = new Quill();
            if (model.Namespace != "")
            {
                quill.FileNamespace(model.Namespace);
            }

            using (quill.Block($"internal static class {model.Name}Names"))
            using (quill.SwitchExpr($"public static string ToName(this {model.Type} value) => value switch"))
            {
                quill.LinesFor(model.Members, member => $"{model.Type}.{member} => nameof({model.Type}.{member}),");
                quill.Line("_ => value.ToString(),");
            }

            output.AddSource(model.FileName + ".Names.g.cs", quill.Inscribe());
        });
}
```

## Properties that notify

`[Notify] private string _name;` becomes a property `Name` that raises `PropertyChanged`:

```csharp
public sealed record NotifyModel(string Namespace, string Class, string Field, string Property, string Type);

[Generator]
public sealed class NotifyGenerator : IIncrementalGenerator
{
    private static readonly Shape<NotifyModel> s_fields =
        Stencil.Fields().WithAttribute("Shop.NotifyAttribute").Select<NotifyModel>(static found =>
            new NotifyModel(
                found.Symbol.ContainingNamespace.ToDisplayString(),
                found.Symbol.ContainingType.Name,
                found.Name,
                char.ToUpperInvariant(found.Name[1]) + found.Name.Substring(2),
                found.Symbol.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)));

    public void Initialize(IncrementalGeneratorInitializationContext context) =>
        context.RegisterSourceOutput(s_fields.ToProvider(context), static (output, model) =>
        {
            var quill = new Quill().FileNamespace(model.Namespace);
            using (quill.Block($"partial class {model.Class}"))
            using (quill.Block($"public {model.Type} {model.Property}"))
            {
                quill.Line($"get => {model.Field};");
                using (quill.Block("set"))
                {
                    quill.Line($"if (global::System.Collections.Generic.@EqualityComparer<{model.Type}>.Default.Equals({model.Field}, value)) return;");
                    quill.Line($"{model.Field} = value;");
                    quill.Line($"PropertyChanged?.Invoke(this, new global::System.ComponentModel.@PropertyChangedEventArgs(nameof({model.Property})));");
                }
            }

            output.AddSource($"{model.Namespace}.{model.Class}.{model.Property}.g.cs", quill.Inscribe());
        });
}
```

## Register services

The user writes `[AddServices] public static partial void AddShop(IServiceCollection services);`. Scribe fills in one line for each class with `[Service]`:

```csharp
public sealed record ServiceModel(string Type);

[Generator]
public sealed class ServiceGenerator : IIncrementalGenerator
{
    private static readonly Shape<ServiceModel> s_services =
        Stencil.Types().WithAttribute("Shop.ServiceAttribute").Concrete()
            .Select<ServiceModel>(static found => new ServiceModel(found.Fqn));

    public void Initialize(IncrementalGeneratorInitializationContext context) =>
        context.FillMarkedMethods(
            "Shop.AddServicesAttribute",
            s_services.ToCollectedProvider(context),
            static (quill, method, services) => quill.LinesFor(
                services, service => $"{method.Parameters[0].Name}.AddScoped<{service.Type}>();"));
}
```

## Every request has one handler

A request without a handler is an error in the editor, not an exception at runtime:

```csharp
[ScribeRules]
public static class RequestRules
{
    public static readonly TypeShape Request =
        Stencil.Types().Implementing("Shop.IRequest").Concrete();

    public static readonly TypeShape Handler =
        Stencil.Types().Implementing("Shop.IHandler`1").Concrete().MustBeSealed("SHOP010");

    public static readonly Relation Handles =
        Handler.RelatedTo(Request, via => via.Interface("Shop.IHandler`1").TypeArgument(0));

    public static readonly TypeShape HandledRequest =
        Request.MustHaveExactly(1, Handles, "SHOP011");
}
```

## Banned APIs

```csharp
[ScribeRules]
public static class BannedRules
{
    public static readonly AccessShape Clock =
        Stencil.Reads().On("System.DateTime").Named("^(Utc)?Now$").ShouldNotExist("SHOP020");

    public static readonly CallShape Sleep =
        Stencil.Calls().On("System.Threading.Thread").Named("^Sleep$").MustNotExist("SHOP021");

    public static readonly CreationShape Client =
        Stencil.Creations().Of("System.Net.Http.HttpClient").ShouldNotExist("SHOP022");
}
```

## Architecture rules

Tests with ArchUnitNET or NetArchTest report a forbidden dependency when they run. As rules, the same checks show up while you type and stop the build. They usually belong to one solution, so start with `dotnet new scribe --local`.

```csharp
[ScribeRules]
public static class ArchitectureRules
{
    private static readonly TypeShape s_domain = Stencil.Types().InNamespace(@"^Shop\.Domain(\.|$)");
    private static readonly TypeShape s_infrastructure = Stencil.Types().InNamespace(@"^Shop\.Infrastructure(\.|$)");
    private static readonly TypeShape s_feature = Stencil.Types().InNamespace(@"^Shop\.Features\.");
    private static readonly TypeShape s_service = Stencil.Types().OfKind(TypeKinds.Class).InNamespace(@"^Shop(\.|$)");

    // Layers: the domain doesn't know the infrastructure.
    public static readonly TypeUseShape DomainTypes =
        Stencil.TypeUses().Of(s_infrastructure).Inside(s_domain).MustNotExist("SHOP050", "The domain must not use '{0}'");

    public static readonly CallShape DomainCalls =
        Stencil.Calls().On(s_infrastructure).Inside(s_domain).MustNotExist("SHOP051", "The domain must not call '{1}.{0}'");

    public static readonly AccessShape DomainReads =
        Stencil.Reads().On(s_infrastructure).Inside(s_domain).MustNotExist("SHOP052", "The domain must not read '{1}.{0}'");

    // Features: Shop.Features.Orders doesn't use Shop.Features.Invoices.
    public static readonly TypeUseShape Features =
        Stencil.TypeUses().Of(s_feature).Inside(s_feature).Check(
            static (use, member) => FeatureOf(use.Type) == FeatureOf(member),
            "SHOP053", "Features stay separate", "'{0}' belongs to another feature", DiagnosticSeverity.Error);

    // Names and places
    public static readonly TypeShape Repository =
        Stencil.Types().Implementing("Shop.IRepository").Concrete()
            .MustBeInNamespace(@"^Shop\.Infrastructure(\.|$)", "SHOP054")
            .MustBeNamed("Repository$", "SHOP055")
            .MustBeSealed("SHOP056");

    // Exceptions: the clock itself, one namespace, and methods with an attribute.
    public static readonly AccessShape RealTime =
        Stencil.Reads().On("System.DateTime", "System.DateTimeOffset").Named("^(Utc)?Now$")
            .NotInside(
                Stencil.Types().Implementing("Shop.IClock"),
                Stencil.Types().InNamespace(@"^Shop\.Telemetry(\.|$)"),
                Stencil.Methods().WithAttribute("Shop.UsesRealTimeAttribute"))
            .MustNotExist("SHOP057", "Use IClock instead of '{1}.{0}'");

    // No service needs itself, also not through the constructors of others.
    public static readonly Relation Needs =
        s_service.Through(Stencil.Constructors()).RelatedTo(s_service, via => via.Parameters()).MustNotLoop("SHOP058");

    // Project references
    public static readonly AssemblyShape DomainProject =
        Stencil.Assembly().Matching(static project => project.Name == "Shop.Domain").Check(
            static (project, _, _) => project.Modules.First().ReferencedAssemblies.All(static used => used.Name != "Shop.Infrastructure"),
            "SHOP059", "The domain stands alone", "'{0}' must not reference Shop.Infrastructure", DiagnosticSeverity.Error);

    private static string? FeatureOf(ISymbol symbol) =>
        symbol.ContainingNamespace.ToDisplayString().Split('.').ElementAtOrDefault(2);
}
```

- **A layer needs all three rules.** `TypeUses` finds the names that are written. In `var store = Locator.Find(); store.Save();` no name of the infrastructure is written, and `Calls` finds the `Save`. It also finds extension methods.
- **A `using` alone isn't reported**, only what the code does with it.
- **A single exception** needs no change to the rule: `#pragma warning disable SHOP057`, `[SuppressMessage]`, or a severity for a folder in `.editorconfig` work as for any other analyzer.
- **Test each rule with code that breaks it.** After a namespace is renamed, a rule for the old name matches nothing and stays silent.
- **An analyzer sees one project at a time.** A layer in another project is found, because the code that uses it is in this one. A count such as "every request has one handler" goes wrong when the handler is in another project. Keep a test for that.
- **Loops between namespaces** need an [analyzer of your own](dsl.md#in-an-analyzer-of-your-own). `MustNotLoop` follows what declarations name, such as parameters and base types, not what code inside methods uses.

## Async mistakes

```csharp
[ScribeRules]
public static class AsyncRules
{
    public static readonly LambdaShape LostErrors =
        Stencil.Lambdas().Async().ReturningVoid().MustNotExist("SHOP030");

    public static readonly AccessShape Blocking =
        Stencil.Reads().On("System.Threading.Tasks.Task`1").Named("^Result$").ShouldNotExist("SHOP031");
}
```

## Overloads nobody writes

A generator doesn't have to be a library. A small one in your own solution can take over code that is tedious to write and easy to forget. Scribe does it for itself: every rule takes a `DiagnosticSpec`, and a generator adds the overload that takes an ID and a message instead.

Here, a method that takes an `OrderId` also gets a version that takes text. You write this:

```text
public static partial class Orders
{
    [FromText] public static Order Find(OrderId id) => ...;
}
```

and can call `Orders.Find("42")`:

```csharp
public sealed record OverloadModel(
    string Namespace, string Class, string Method, string Returns, string Parameters, string Arguments);

[Generator]
public sealed class FromTextGenerator : IIncrementalGenerator
{
    private const string Text = "global::Shop.OrderId";

    private static readonly Shape<OverloadModel> s_methods =
        Stencil.Methods().WithAttribute("Shop.FromTextAttribute").MustBeStatic("SHOP040").Select<OverloadModel>(static found =>
            new OverloadModel(
                found.Symbol.ContainingNamespace.ToDisplayString(),
                found.Symbol.ContainingType.Name,
                found.Name,
                TypeOf(found.Symbol.ReturnType),
                string.Join(", ", found.Symbol.Parameters.Select(static parameter =>
                    $"{(TypeOf(parameter.Type) == Text ? "string" : TypeOf(parameter.Type))} {parameter.Name}")),
                string.Join(", ", found.Symbol.Parameters.Select(static parameter =>
                    TypeOf(parameter.Type) == Text ? $"{Text}.Parse({parameter.Name}, null)" : parameter.Name))));

    public void Initialize(IncrementalGeneratorInitializationContext context) =>
        context.RegisterSourceOutput(s_methods.ToCollectedProvider(context), static (output, methods) =>
        {
            foreach (var type in methods.GroupBy(static method => (method.Namespace, method.Class)))
            {
                var quill = new Quill().FileNamespace(type.Key.Namespace);
                using (quill.Block($"partial class {type.Key.Class}"))
                {
                    foreach (var method in type)
                    {
                        quill.Line($"public static {method.Returns} {method.Method}({method.Parameters}) =>")
                            .Line($"    {method.Method}({method.Arguments});");
                    }
                }

                output.AddSource($"{type.Key.Namespace}.{type.Key.Class}.FromText.g.cs", quill.Inscribe());
            }
        });

    private static string TypeOf(ITypeSymbol type) => type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
}
```

`dotnet new scribe --local` sets up a project for this next to your code. Nothing gets published. The next method with `[FromText]` has its overload as soon as you save.
