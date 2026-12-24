using System.Text.Json;
using Template_Rules;

// The library wrote Parse, the comparison and the JSON converter.
var id = OrderId.Parse("42", null);
Console.WriteLine($"{id} comes before 43: {id < new OrderId(43)}. As JSON: {JsonSerializer.Serialize(id)}");
Console.WriteLine(new CustomerId("ada"));

[Key]
public readonly partial record struct OrderId(int Value);

// TMPL002 on purpose: this one isn't readonly. The code fix adds it.
[Key]
public partial record struct CustomerId(string Value);
