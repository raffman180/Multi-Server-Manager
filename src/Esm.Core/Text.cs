namespace Esm.Core;

/// <summary>Language for messages that Core shows to people (errors, progress). The app keeps it in step with its UI language.</summary>
public static class Text
{
    public static bool German { get; set; } = true;

    public static string T(string de, string en) => German ? de : en;
}
