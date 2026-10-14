using System.Globalization;
using Microsoft.Windows.ApplicationModel.Resources;

namespace ReproStudio_Runner;

internal static class VersionStrings
{
    // The Runner's PRI also contains framework themes. Never create or prefer resources.pri.
    private static readonly Lazy<ResourceLoader> Loader = new(() =>
        new ResourceLoader(System.IO.Path.Combine(AppContext.BaseDirectory, "ReproStudio.Runner.pri"), "Resources"));

    public static string GetString(string key) => Loader.Value.GetString(key);

    public static string Format(string key, params object?[] values) =>
        string.Format(CultureInfo.CurrentCulture, GetString(key), values);
}
