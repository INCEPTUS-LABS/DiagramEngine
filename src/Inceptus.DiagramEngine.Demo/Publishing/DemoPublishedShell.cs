using System.Collections.Immutable;
using System.Text;
using Inceptus.DiagramEngine.Contracts.Publishing;

namespace Inceptus.DiagramEngine.Demo.Publishing;

internal static class DemoPublishedShell
{
    internal static PublishedShellAssets Create() => new(
        [.. Encoding.UTF8.GetBytes(Read("index.html").Replace("/*APP_SHELL_SCRIPT*/", Read("published-shell.js"), StringComparison.Ordinal))],
        [.. Encoding.UTF8.GetBytes(Read("styles.css"))], "Inceptus.DiagramEngine.Demo", "2.0");
    private static string Read(string name)
    {
        using var stream = typeof(DemoPublishedShell).Assembly.GetManifestResourceStream("Inceptus.DiagramEngine.Demo.Publishing." + name)
            ?? throw new InvalidOperationException("The application publication shell is missing.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
