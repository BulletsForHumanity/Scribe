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
| [Async mistakes](#async-mistakes) | AsyncFixer, VS Threading Analyzers |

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
public sealed record EnumModel(string Type, string Name, string FileName, EquatableArray<string> Members);

[Generator]
public sealed class EnumGenerator : IIncrementalGenerator
{
    private static readonly Shape<EnumModel> s_enums =
        Stencil.Types().OfKind(TypeKinds.Enum).WithAttribute("Shop.FastNamesAttribute").Select<EnumModel>(static found =>
            new EnumModel(found.Fqn, found.Name, found.FileName, EquatableArray.From(
                found.Symbol.GetMembers().OfType<IFieldSymbol>()
                    .GroupBy(static member => member.ConstantValue).Select(static same => same.First().Name))));

    public void Initialize(IncrementalGeneratorInitializationContext context) =>
        context.RegisterSourceOutput(s_enums.ToProvider(context), static (output, model) =>
        {
            var quill = new Quill();
            using (quill.Block($"internal static class {model.Name}Names"))
            using (quill.SwitchExpr($"public static string ToName(this {model.Type} value) => value switch"))
            {
                quill.LinesFor(model.Members, member => $"{model.Type}.{member} => \"{member}\",");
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
