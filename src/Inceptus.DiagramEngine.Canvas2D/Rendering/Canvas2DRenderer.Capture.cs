using System.Collections.Immutable;
using Inceptus.DiagramEngine.Canvas2D.Export;
using Inceptus.DiagramEngine.Contracts.Canvas2D;
using Inceptus.DiagramEngine.Contracts.Hosting;

namespace Inceptus.DiagramEngine.Canvas2D.Rendering;

public sealed partial class Canvas2DRenderer
{
    internal async ValueTask<FrozenPresentationResources> CaptureExportResourcesAsync(
        ImmutableArray<Canvas2DSceneItem> items, CancellationToken cancellationToken)
    {
        var imageIds = items.Where(i => i.Geometry.Kind == Canvas2DSceneGeometryKind.Image)
            .Select(i => i.Geometry.Content!).Distinct(StringComparer.Ordinal).ToImmutableHashSet(StringComparer.Ordinal);
        if (imageIds.Any(id => !_configuration.ImageResources.ContainsKey(id))) throw new InvalidOperationException("Unknown capture image.");
        var families = items.Where(i => i.Geometry.Kind == Canvas2DSceneGeometryKind.Text)
            .Select(i => i.Style.FontFamily ?? _configuration.DefaultFontFamily ?? "sans-serif").ToImmutableHashSet(StringComparer.Ordinal);
        var images = _configuration.ImageResources.Where(p => imageIds.Contains(p.Key)).ToImmutableSortedDictionary(StringComparer.Ordinal);
        var fonts = _configuration.FontResources.Where(f => families.Contains(f.FontFamily) && f.FontWeight == 400 && f.FontStyle == Contracts.Text.TextFontStyle.Normal).ToImmutableArray();
        var resources = images.IsEmpty && fonts.IsEmpty ? FrozenPresentationResources.Empty :
            await _execution.CaptureResourcesAsync(images, fonts, cancellationToken).ConfigureAwait(false);
        if (resources.Images.Values.Any(uri => !SvgGraphicalExporter.ValidDataUri(uri, false)) ||
            resources.Fonts.Values.Any(uri => !SvgGraphicalExporter.ValidDataUri(uri, true)) ||
            resources.Images.Values.Concat(resources.Fonts.Values).Sum(s => (long)System.Text.Encoding.UTF8.GetByteCount(s)) > 128L * 1024 * 1024)
            throw new InvalidOperationException("Invalid or oversized capture resources.");
        if (images.Keys.Any(id => !resources.Images.ContainsKey(id)) || fonts.Any(f => !resources.Fonts.ContainsKey(f.FontFamily)))
            throw new InvalidOperationException("Incomplete capture resources.");
        return resources with { DefaultFontFamily = _configuration.DefaultFontFamily ?? "sans-serif" };
    }
}
