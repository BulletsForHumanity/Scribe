using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Scribe.Testing;
using Shouldly;
using Xunit;

namespace Scribe.Tests;

/// <summary>Compiles the examples of <c>docs/gallery.md</c> as one library, and uses each of them.</summary>
public class GalleryTests
{
    private static readonly Assembly s_library = DocumentLibrary.Compile("docs/gallery.md");

    private const string Contracts = """
        using System; using System.Collections.Generic; using System.ComponentModel; using System.Threading.Tasks;
        using Shop;
        namespace Shop
        {
            public class IdAttribute : Attribute; public class FastNamesAttribute : Attribute; public class NotifyAttribute : Attribute;
            public class ServiceAttribute : Attribute; public class AddServicesAttribute : Attribute;
            public interface IRequest; public interface IHandler<T>;
            public class IServiceCollection { public void AddScoped<T>() { } }
            public class FromTextAttribute : Attribute; public record OrderId { public static OrderId Parse(string text, IFormatProvider? provider) => new(); }
        }

        """;

    [Theory]
    [InlineData("IdGenerator", "[Id] public readonly partial record struct OrderId(Guid Value) { static bool Smaller(OrderId a) => a < Parse(\"\", null); }")]
    [InlineData("EnumGenerator", "class C { string Name = Color.Blue.ToName(); } [FastNames] enum Color { @event, Red, Blue, Rot = Red } namespace App { [FastNames] enum Color { None } class Door { [FastNames] internal enum Color { None } [FastNames] enum Hidden { None } } }")]
    [InlineData("NotifyGenerator", """
        namespace App
        {
            partial class Person : INotifyPropertyChanged
            {
                [Notify] private string? _name; [Notify] private List<int> _luckyNumbers = [];
                public event PropertyChangedEventHandler? PropertyChanged;
                int Count => LuckyNumbers.Count + Name!.Length;
            }
        }
        """)]
    [InlineData("ServiceGenerator", "static partial class Setup { [AddServices] public static partial void AddShop(IServiceCollection services); } [Service] class Basket;")]
    [InlineData("FromTextGenerator", """
        namespace App
        {
            static partial class Orders
            {
                [FromText] public static int Find(OrderId id, bool closed) => 1;
                [FromText] public static List<int> FindAll(OrderId first, OrderId last) => [];
                static object Used => (Find("42", true), FindAll("1", "2"));
            }
        }
        """)]
    public void A_generator_works(string generator, string code)
    {
        var project = new TestProject(Contracts + code);

        project.Generate(Create<IIncrementalGenerator>(generator)).AssertCompiles().Files.ShouldNotBeEmpty();
        project.AssertCached(Create<IIncrementalGenerator>(generator));
    }

    [Theory]
    [InlineData("IdRulesAnalyzer", "[Id] partial record struct {|SHOP002:OrderId|}(int Value); [Id] readonly {|SHOP001:record|} struct Other(int Value);")]
    [InlineData("RequestRulesAnalyzer", "class {|SHOP011:Lost|} : IRequest; class Pay : IRequest; {|SHOP010:class|} PayHandler : IHandler<Pay>;")]
    [InlineData("BannedRulesAnalyzer", """
        class C
        {
            object Now = DateTime.{|SHOP020:UtcNow|}, Client = new {|SHOP022:System.Net.Http.HttpClient|}();
            void Wait() => System.Threading.Thread.{|SHOP021:Sleep|}(1);
        }
        """)]
    [InlineData("AsyncRulesAnalyzer", "class C { Action Lost = {|SHOP030:async () =>|} await Task.Yield(); int Blocks(Task<int> task) => task.{|SHOP031:Result|}; }")]
    public Task A_rule_reports(string analyzer, string code) =>
        new TestProject(Contracts + code).AssertDiagnosticsAsync(Create<DiagnosticAnalyzer>(analyzer));

    private static T Create<T>(string name) => (T)Activator.CreateInstance(s_library.GetType(name)!)!;
}
