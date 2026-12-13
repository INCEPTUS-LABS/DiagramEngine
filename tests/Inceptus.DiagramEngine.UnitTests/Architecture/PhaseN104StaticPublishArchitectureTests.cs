namespace Inceptus.DiagramEngine.UnitTests.Architecture;

public sealed class PhaseN104StaticPublishArchitectureTests
{
    [Fact]
    public void PublishControlUsesCoherentCaptureAndApplicationOwnedDelivery()
    {
        var component = ReadProductionFile("Inceptus.DiagramEngine.Demo", "Demo", "Editor.razor");
        var actions = ReadProductionFile("Inceptus.DiagramEngine.Demo", "Demo", "Editor.Artifacts.cs");
        Assert.Contains("Publish process", component, StringComparison.Ordinal);
        Assert.Contains("Presentation.CaptureAsync(view, _lifetime.Token)", actions, StringComparison.Ordinal);
        Assert.Contains("BpmnPublishingService().GenerateAsync", actions, StringComparison.Ordinal);
        Assert.Contains("DemoPublishedShell.Create()", actions, StringComparison.Ordinal);
        Assert.Contains("published-process.zip", actions, StringComparison.Ordinal);
        Assert.Contains("application/zip", actions, StringComparison.Ordinal);
        Assert.Contains("BrowserFileDownload.DownloadAsync(", actions, StringComparison.Ordinal);
        Assert.Contains("_artifactBusy", actions, StringComparison.Ordinal);
    }

    [Fact]
    public void PublishedFormatAndRendererStayNotationNeutralAndStaticBrowserOnly()
    {
        var builder = ReadProductionFile(
            "Inceptus.DiagramEngine.Canvas2D",
            "Publishing",
            "PublishedProcessPackageBuilder.cs");
        var format = ReadProductionFile(
            "Inceptus.DiagramEngine.Contracts",
            "Publishing",
            "PublishedProcessSnapshot.cs");
        var javascript = ReadProductionFile(
            "Inceptus.DiagramEngine.Canvas2D",
            "Publishing",
            "Assets",
            "inceptus.publish.js");
        var html = ReadProductionFile(
            "Inceptus.DiagramEngine.Demo",
            "Publishing",
            "index.html");

        Assert.Contains("Inceptus.PublishedProcess", builder, StringComparison.Ordinal);
        Assert.Contains("FormatVersion = 1", builder, StringComparison.Ordinal);
        Assert.Contains("index.html", builder, StringComparison.Ordinal);
        Assert.Contains("process.json", builder, StringComparison.Ordinal);
        Assert.Contains("process.data.js", builder, StringComparison.Ordinal);
        Assert.Contains("inceptus.publish.js", builder, StringComparison.Ordinal);
        Assert.Contains("styles.css", builder, StringComparison.Ordinal);
        Assert.Contains("CompressionLevel.NoCompression", builder, StringComparison.Ordinal);
        Assert.Contains("ArchiveTimestamp", builder, StringComparison.Ordinal);
        Assert.DoesNotContain("Bpmn", builder + format + javascript, StringComparison.Ordinal);
        Assert.DoesNotContain("Organizational", builder + format + javascript,
            StringComparison.Ordinal);
        Assert.Contains("CreateDataBootstrap(processJson)", builder, StringComparison.Ordinal);
        Assert.Contains("JavaScriptEncoder.Default", builder, StringComparison.Ordinal);
        Assert.Contains("globalThis.__INCEPTUS_PUBLISHED_PROCESS__", builder,
            StringComparison.Ordinal);
        Assert.DoesNotContain("fetch(", javascript, StringComparison.Ordinal);
        Assert.Contains("requestAnimationFrame", javascript, StringComparison.Ordinal);
        Assert.Contains("fillText", javascript, StringComparison.Ordinal);
        Assert.Contains("<script src=\"./process.data.js\"></script>", html,
            StringComparison.Ordinal);
        Assert.Contains("<script src=\"./inceptus.publish.js\"></script>", html,
            StringComparison.Ordinal);
        Assert.DoesNotContain("type=\"module\"", html, StringComparison.OrdinalIgnoreCase);
        Assert.True(
            html.IndexOf("./process.data.js", StringComparison.Ordinal) <
            html.IndexOf("./inceptus.publish.js", StringComparison.Ordinal));

        var staticRuntime = javascript + html;
        string[] forbidden =
        [
            "Blazor",
            "WebAssembly",
            "_framework",
            ".dll",
            ".wasm",
            "EditingSession",
            "Projection",
            "LayoutEngine",
            "RoutingEngine",
            "SignalR",
            "fetch(",
            "XMLHttpRequest",
            "import(",
            "WebSocket",
            "EventSource",
            "localStorage",
            "document.cookie",
            "innerHTML",
            "eval(",
            "new Function",
            "http://",
            "https://",
        ];
        Assert.All(forbidden, token => Assert.DoesNotContain(
            token,
            staticRuntime,
            StringComparison.OrdinalIgnoreCase));
    }



    [Fact]
    public void ViewerInteractionSurfaceCannotEditPublishedGeometry()
    {
        var javascript = ReadProductionFile(
            "Inceptus.DiagramEngine.Canvas2D",
            "Publishing",
            "Assets",
            "inceptus.publish.js");

        Assert.Contains("this.viewport.pan(", javascript, StringComparison.Ordinal);
        Assert.Contains("this.viewport.zoomAt(", javascript, StringComparison.Ordinal);
        Assert.Contains("case \"parallelSynchronize\"", javascript,
            StringComparison.Ordinal);
        Assert.Contains("this.#waitAtParallel(", javascript, StringComparison.Ordinal);
        Assert.Contains("node.incomingConnectorIds.every", javascript,
            StringComparison.Ordinal);
        Assert.Contains("-deltaX * horizontalMultiplier", javascript,
            StringComparison.Ordinal);
        Assert.Contains("-deltaY * verticalMultiplier", javascript,
            StringComparison.Ordinal);
        Assert.DoesNotContain("Math.exp(-event.deltaY", javascript,
            StringComparison.Ordinal);
        Assert.DoesNotContain("BPMN", javascript, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("this.runtime.activateStart(startId)", javascript, StringComparison.Ordinal);
        Assert.DoesNotContain("node.position =", javascript, StringComparison.Ordinal);
        Assert.DoesNotContain("node.bounds =", javascript, StringComparison.Ordinal);
        Assert.DoesNotContain("connector.points =", javascript, StringComparison.Ordinal);
        Assert.DoesNotContain("contextmenu", javascript, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("undo", javascript, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("redo", javascript, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("properties", javascript, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("toolbox", javascript, StringComparison.OrdinalIgnoreCase);
    }

    private static string ReadProductionFile(params string[] path) =>
        File.ReadAllText(Path.Combine([RepositoryRoot, "src", .. path]));

    private static string RepositoryRoot
    {
        get
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null)
            {
                if (File.Exists(Path.Combine(directory.FullName,
                        "Inceptus.DiagramEngine.sln")))
                {
                    return directory.FullName;
                }

                directory = directory.Parent;
            }

            throw new DirectoryNotFoundException("Could not locate the repository root.");
        }
    }
}
