using Inceptus.DiagramEngine.Canvas2D.EditingSession;
using Inceptus.DiagramEngine.Canvas2D.Rendering;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Inceptus.DiagramEngine.Blazor.Composition;

public sealed record DiagramEngineOptions
{
    public Canvas2DRendererConfiguration Renderer { get; init; } = new(
        fontResources: [new Canvas2DFontResource("org.dejavu.DejaVuSans", "2.37", "DejaVu Sans",
            "_content/Inceptus.DiagramEngine.Blazor/fonts/DejaVuSans-2.37.ttf", 400, TextFontStyle.Normal)], defaultFontFamily: "DejaVu Sans");
}
public static class DiagramEngineServiceCollectionExtensions
{
    public static IServiceCollection AddDiagramEngine(this IServiceCollection services, DiagramEngineOptions options)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(options.Renderer);
        var existing = services.FirstOrDefault(d => d.ServiceType == typeof(DiagramEngineOptions));
        if (existing is not null && (existing.ImplementationInstance is not DiagramEngineOptions registered || registered != options))
            throw new InvalidOperationException("Conflicting DiagramEngine infrastructure registration.");
        services.TryAddSingleton(options);
        services.TryAddSingleton<IDiagramSessionFactory, DiagramSessionFactory>();
        return services;
    }
    public static IServiceCollection AddDiagramCanvas(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(new DiagramEngineOptions());
        services.TryAddSingleton<IDiagramSessionFactory, DiagramSessionFactory>();
        return services;
    }
}
