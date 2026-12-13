using Inceptus.DiagramEngine.Canvas2D.Rendering;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Routing;
using Inceptus.DiagramEngine.Contracts.Visuals;
using Inceptus.DiagramEngine.Runtime.Documents;
using Microsoft.JSInterop;

namespace Inceptus.DiagramEngine.Demo.Demo;

internal static class WorkspaceSamples
{
    internal static async Task Install(EditorModel model, string name, IJSRuntime browser, string canvas, CancellationToken cancellation)
    {
        var expectation = model.ExpectedInstallation;
        try
        {
            var document = name switch
            {
                "pool" => await BpmnPoolDemoStartupDocumentProvider.GetInitialDocumentAsync(cancellation),
                "order" => await BpmnDemoStartupDocumentProvider.GetInitialDocumentAsync(cancellation),
                "vertical" => await BpmnVerticalFlowDemoStartupDocumentProvider.GetInitialDocumentAsync(cancellation),
                "message" => await BpmnMessageFlowDemoStartupDocumentProvider.GetInitialDocumentAsync(cancellation),
                "diagonal" => await BpmnDemoStartupDocumentProvider.ReadDocumentAsync("Inceptus.DiagramEngine.Demo.Demo.diagonal-message.inceptus.json", cancellation),
                _ => null
            };
            if (document is null) { model.Status = "Unknown sample."; return; }
            var snapshot = document.CaptureSnapshot();
            if (name is "pool" or "vertical" or "message" or "order")
            {
                await using var renderer = new Canvas2DRenderer(browser, DemoBpmnImportPreparation.RendererConfiguration);
                if (!(await renderer.InitializeAsync(canvas, new(1, 1, 1), cancellation)).Succeeded) { model.Status = "Sample measurement is unavailable."; return; }
                var routing = name switch
                {
                    "vertical" => await BpmnVerticalFlowDemoStartupDocumentProvider.PrepareAsync(snapshot, renderer, cancellation),
                    "message" => await BpmnMessageFlowDemoStartupDocumentProvider.PrepareAsync(snapshot, renderer, cancellation),
                    _ => await DemoBpmnImportPreparation.Create(renderer).PrepareAsync(new(snapshot, snapshot, [], [], null, false, name == "pool" ? ConnectorRoutingPreparationPurpose.InitialConstruction : ConnectorRoutingPreparationPurpose.RecoverSavedState), cancellation)
                };
                if (!routing.Succeeded) { model.Status = "Sample routing preparation failed."; return; }
                snapshot = new(snapshot.SemanticModel, new VisualModelSnapshot(snapshot.DocumentId, snapshot.Revision, snapshot.VisualModel.VisualStates,
                    snapshot.VisualModel.ProfileElementPresentations, routing.RoutingScopes, routing.DocumentRoutingStates), snapshot.Metadata, snapshot.Publication);
            }
            var prepared = await new NativeDocumentService(CanvasSurfaceTemplates.Contributions().AnchorPolicies).PrepareAsync(snapshot, new(), cancellation);
            model.Report(prepared);
            if (prepared.Value.HasValue) model.Report(await model.Session.Documents.ReplaceAsync(prepared.Value.Value, new(expectation, new()), cancellation));
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (JSException) { model.Status = "Sample measurement is unavailable."; }
    }
}
