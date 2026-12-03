namespace OpenGoTo.Core.Phone;

/// <summary>The phone page, embedded in this assembly.</summary>
public static class PhonePage
{
    private static readonly Lazy<string> Page = new(() =>
    {
        var asm = typeof(PhonePage).Assembly;
        string name = asm.GetManifestResourceNames().Single(n => n.EndsWith("phone.html", StringComparison.Ordinal));
        using var reader = new StreamReader(asm.GetManifestResourceStream(name)!);
        return reader.ReadToEnd();
    });

    public static string Html => Page.Value;
}
