namespace AwaUiStudio;

/// <summary>User-visible strings: English, or Chinese when AwA.Code runs with a <c>zh*</c> UI locale.</summary>
public static class Text
{
    public static bool Chinese { get; private set; }

    public static void UseLocale(string? uiLocale) =>
        Chinese = uiLocale is not null && uiLocale.StartsWith("zh", StringComparison.OrdinalIgnoreCase);

    public static string L(string en, string zh) => Chinese ? zh : en;
}
