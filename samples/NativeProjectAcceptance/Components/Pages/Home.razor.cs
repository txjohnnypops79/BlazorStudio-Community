namespace NativeProjectAcceptance.Components.Pages;
public partial class Home
{
    // Hand-written C# lives independently of visual markup.
    public string NormalizeSku(string value) => value.Trim().ToUpperInvariant();
}
