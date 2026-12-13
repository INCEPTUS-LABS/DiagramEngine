using System.Reflection;
using System.Text.RegularExpressions;
using Inceptus.DiagramEngine.Blazor.Components;
using Inceptus.DiagramEngine.Blazor.Composition;
using Inceptus.DiagramEngine.Bpmn;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;

namespace Inceptus.DiagramEngine.UnitTests.Blazor;

public sealed class DiagramCanvasStage4Tests
{
    [Fact]
    public async Task Stage4InfrastructureIsIdempotentAndSessionsAreIndependent()
    {
        using var services = new ServiceCollection().AddDiagramEngine(new()).AddDiagramEngine(new()).AddDiagramCanvas().BuildServiceProvider();
        var factory = services.GetRequiredService<IDiagramSessionFactory>();
        await using var a = (await factory.CreateAsync(new(NativeAccessMode.Editable, BpmnPlugin.CreateContributions(new()), new()))).Value.Value;
        await using var b = (await factory.CreateAsync(new(NativeAccessMode.ReadOnly, BpmnPlugin.CreateContributions(new()), new()))).Value.Value;
        Assert.NotEqual(a.CaptureState().SessionId, b.CaptureState().SessionId);
        Assert.Equal(DiagramSurfaceStatus.Detached, a.CaptureState().Surface);
        var registrations = new ServiceCollection().AddDiagramEngine(new());
        var defaults = new DiagramEngineOptions().Renderer;
        Assert.Throws<InvalidOperationException>(() => registrations.AddDiagramEngine(new()
        {
            Renderer = new(fontResources: defaults.FontResources,
            defaultFontFamily: defaults.DefaultFontFamily, textMeasurementConfigurationVersion: "different")
        }));
        Assert.Single(registrations, d => d.ServiceType == typeof(IDiagramSessionFactory));
    }

    [Fact]
    public void CanvasRemainsTheOnlyComponentAlongsideCompositionAndOptionalArtwork()
    {
        var assembly = typeof(DiagramCanvas).Assembly;
        Assert.Equal(new[] { typeof(DiagramCanvas), typeof(Inceptus.DiagramEngine.Blazor.DiagramEditorIcons), typeof(DiagramEngineOptions), typeof(DiagramEngineServiceCollectionExtensions) }.OrderBy(t => t.FullName),
            assembly.GetExportedTypes().OrderBy(t => t.FullName));
        Assert.DoesNotContain(assembly.GetReferencedAssemblies(), a => a.Name!.Contains("Bpmn", StringComparison.Ordinal) || a.Name.Contains("Demo", StringComparison.Ordinal));
        Assert.Equal(["AccessibleName", "AdditionalAttributes", "Class", "Session", "Style"],
            typeof(DiagramCanvas).GetProperties().Where(p => p.IsDefined(typeof(ParameterAttribute))).Select(p => p.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Stage4StaticCanvasIsInertAccessibleAndContainsNoEngineControls()
    {
        using var services = Services();
        await using var session = await NewSession(services);
        await using var renderer = new HtmlRenderer(services, NullLoggerFactory.Instance);
        var html = await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var component = await renderer.RenderComponentAsync<DiagramCanvas>(Parameters(session, new Dictionary<string, string> { ["data-example"] = "host", ["aria-describedby"] = "host-help" }));
            return component.ToHtmlString();
        });
        Assert.Single(Regex.Matches(html, "<canvas\\b"));
        Assert.Contains("aria-label=\"Diagram test\"", html, StringComparison.Ordinal);
        Assert.Contains("tabindex=\"0\"", html, StringComparison.Ordinal);
        Assert.Contains("data-example=\"host\"", html, StringComparison.Ordinal);
        Assert.DoesNotMatch("<(button|input|select|dialog|form|menu)\\b", html);
        Assert.Equal(DiagramSurfaceStatus.Detached, session.CaptureState().Surface);
        await renderer.DisposeAsync();
        Assert.Equal(DiagramLifecycle.Empty, session.CaptureState().Lifecycle);
    }

    [Theory]
    [InlineData("onclick")]
    [InlineData("style")]
    [InlineData("id")]
    [InlineData("role")]
    [InlineData("tabindex")]
    [InlineData("aria-label")]
    [InlineData("data-viewport-input-enabled")]
    public async Task Stage4AttributesCannotReplaceInputIdentityOrFocusAuthority(string attribute)
    {
        using var services = Services(); await using var session = await NewSession(services);
        await using var renderer = new HtmlRenderer(services, NullLoggerFactory.Instance);
        await Assert.ThrowsAsync<ArgumentException>(() => renderer.Dispatcher.InvokeAsync(() =>
            renderer.RenderComponentAsync<DiagramCanvas>(Parameters(session, new Dictionary<string, string> { [attribute] = "value" }))));
    }

    private static ServiceProvider Services() => new ServiceCollection().AddLogging().AddDiagramEngine(new()).AddDiagramCanvas()
        .AddSingleton<IJSRuntime, NoBrowser>().BuildServiceProvider();
    private static async Task<IDiagramSession> NewSession(IServiceProvider services) =>
        (await services.GetRequiredService<IDiagramSessionFactory>().CreateAsync(new(NativeAccessMode.Editable, BpmnPlugin.CreateContributions(new()), new()))).Value.Value;
    private static ParameterView Parameters(IDiagramSession session, IReadOnlyDictionary<string, string> attributes) => ParameterView.FromDictionary(
        new Dictionary<string, object?> { [nameof(DiagramCanvas.Session)] = session, [nameof(DiagramCanvas.AccessibleName)] = "Diagram test", [nameof(DiagramCanvas.AdditionalAttributes)] = attributes });
    private sealed class NoBrowser : IJSRuntime
    {
        public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args) => throw new InvalidOperationException("Static rendering must not initialize browser resources.");
        public ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken cancellationToken, object?[]? args) => InvokeAsync<T>(identifier, args);
    }
}
