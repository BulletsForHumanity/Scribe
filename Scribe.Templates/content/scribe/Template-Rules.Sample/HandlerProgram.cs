Console.WriteLine(new OrderHandler().Handle());

// TMPL002 on purpose: this one isn't sealed. The code fix adds it.
public class OrderHandler
{
    public string Handle() => "Handled";
}
