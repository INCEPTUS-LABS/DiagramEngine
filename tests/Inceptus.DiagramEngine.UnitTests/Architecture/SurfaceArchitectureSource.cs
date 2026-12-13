namespace Inceptus.DiagramEngine.UnitTests.Architecture;

// Existing input-boundary assertions follow the extracted implementation as well as
// its temporary old-host caller. This does not change canonical test discovery.
internal static class SurfaceArchitectureSource
{
    internal static string Read(string path)
    {
        var source = File.ReadAllText(path);
        if (Path.GetFileName(path) != "inceptus.presentation.js") return source;
        var project = Directory.GetParent(Path.GetFullPath(path))!.Parent!;
        return source + Environment.NewLine + File.ReadAllText(Path.Combine(project.Parent!.FullName,
            "Inceptus.DiagramEngine.Canvas2D", "wwwroot", "inceptus.surface.js"));
    }
}
