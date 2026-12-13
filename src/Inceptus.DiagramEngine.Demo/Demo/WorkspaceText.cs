using System.Globalization;
using System.Resources;

namespace Inceptus.DiagramEngine.Demo.Demo;

internal static class WorkspaceText
{
    // Bundle every Demo language in the host so a live language switch preserves the session.
    private static readonly Dictionary<string, ResourceManager> Languages = new[] { "en", "de", "es", "fr", "pl" }
        .ToDictionary(language => language, language => new ResourceManager(
            "Inceptus.DiagramEngine.Demo.Demo.WorkspaceStrings" + (language == "en" ? "" : "_" + language), typeof(WorkspaceText).Assembly)
        { IgnoreCase = true }, StringComparer.Ordinal);

    internal static string Get(string label, string language) =>
        Languages[language].GetString(label, CultureInfo.InvariantCulture) ?? label;
}
