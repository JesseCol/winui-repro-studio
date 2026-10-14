namespace ReproStudio.Shared;

/// <summary>Native choices retain their meaning independently of resolved package versions.</summary>
public static class RuntimeSelection
{
    public static string NormalizeWinAppRuntime(string? value)
    {
        string token = NormalizeDefault(value);
        if (token is "match" or "latest" or "from-winui") return token;
        RuntimeHeaderEdit.ValidateChoice("wasdk", token);
        return token;
    }

    public static string NormalizeWinUiRuntime(string? value)
    {
        string token = NormalizeDefault(value);
        if (token is "match" or "runtime") return token;
        RuntimeHeaderEdit.ValidateChoice("winui", token);
        return token;
    }

    private static string NormalizeDefault(string? value) =>
        string.IsNullOrWhiteSpace(value) || value.Equals("default", StringComparison.OrdinalIgnoreCase)
            ? "match" : value.ToLowerInvariant() is "match" or "latest" or "runtime" or "from-winui"
                ? value.ToLowerInvariant() : value;
}
