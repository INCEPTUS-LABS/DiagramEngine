using Inceptus.DiagramEngine.Canvas2D.Rendering;
using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Routing;
using Inceptus.DiagramEngine.Bpmn;
using Inceptus.DiagramEngine.Canvas2D.EditingSession;
using Inceptus.DiagramEngine.Canvas2D.Scene;
using Inceptus.DiagramEngine.Contracts.Canvas2D;
using Inceptus.DiagramEngine.Contracts.ConnectionCreation;
using Inceptus.DiagramEngine.Contracts.Creation;
using Inceptus.DiagramEngine.Contracts.Deletion;
using Inceptus.DiagramEngine.Contracts.Documents;
using Inceptus.DiagramEngine.Contracts.EndpointReconnection;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.ScopeNavigation;
using Inceptus.DiagramEngine.Contracts.Toolbox;
using Inceptus.DiagramEngine.Contracts.Visuals;
using Inceptus.DiagramEngine.Demo.Demo;
using Inceptus.DiagramEngine.Runtime.Documents;
using Inceptus.DiagramEngine.Runtime.Layout;
using Inceptus.DiagramEngine.Runtime.Projection;
using Inceptus.DiagramEngine.Runtime.Routing;

namespace Inceptus.DiagramEngine.Tests.Support;

// Test inputs for canonical lower-layer pipeline regressions. No component, UI,
// session wrapper, notification stream or independent state machine is involved.
internal sealed record NativePipelineFixture(Document Document, EditingSessionConfiguration Configuration,
    DiagramContributions Contributions)
{
    internal ToolboxPlacementCatalog ToolboxPlacementCatalog => Contributions.Placement;
    internal AnchorConnectionCreationCatalog AnchorConnectionCreationCatalog => Contributions.Connections;
    internal ConnectorEndpointReconnectionCatalog EndpointReconnectionCatalog => Contributions.Reconnection;
    internal DiagramDeletionCatalog DeletionCatalog => Contributions.Deletion;
    internal ScopeNavigationCatalog ScopeNavigationCatalog => Contributions.Navigation;
    internal Canvas2DSpatialEditPlannerCatalog SpatialEditPlanners => Contributions.SpatialEdits;
    internal IDocumentCreationIdentityProvider DocumentCreationIdentityProvider { get; } = new FixtureIdentities();

    private sealed class FixtureIdentities : IDocumentCreationIdentityProvider
    {
        public DocumentCreationIdentity CreateIdentity() => new(new("test:element:" + Guid.NewGuid().ToString("N")),
            new("test:visual:" + Guid.NewGuid().ToString("N")));
    }
}

internal static class NativeBpmnTestPipeline
{
    internal static NativePipelineFixture WithDocument(NativePipelineFixture source, Document document) => source with { Document = document };

    internal static NativePipelineFixture Create(Document document, EditingSessionAccessMode access = EditingSessionAccessMode.Editable)
    {
        var c = BpmnPlugin.CreateContributions(new());
        var p = c.Pipeline!;
        Assert.True(DocumentReconstructor.Reconstruct(document.CaptureSnapshot(), c.AnchorPolicies).Succeeded);
        var configuration = new EditingSessionConfiguration(new ProjectionEngine(p.Projection, c.PresentationViews),
            new LayoutEngine(p.Layout), p.LayoutAlgorithm, new RoutingEngine(p.Routing), p.RoutingAlgorithm,
            new Canvas2DSceneBuilder(contributors: p.Scene), commandHandlers: c.CommandHandlers,
            commandValidators: c.CommandValidators, historyPolicies: c.HistoryPolicies,
            connectorAnchorPolicyProvider: c.AnchorPolicies, modelProfileCatalog: c.Profiles,
            routingInputPreparer: p.RoutingInputs).WithAccessMode(access);
        return new(document, configuration, c);
    }

    internal static ValueTask<NativePipelineFixture> CreateAsync(DocumentSnapshot? initialDocument = null,
        EditingSessionAccessMode access = EditingSessionAccessMode.Editable, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var c = BpmnPlugin.CreateContributions(new());
        var construction = initialDocument is null
            ? DocumentFactory.CreateEmpty(new("test:" + Guid.NewGuid().ToString("N")), connectorAnchorPolicyProvider: c.AnchorPolicies)
            : DocumentReconstructor.Reconstruct(initialDocument, c.AnchorPolicies);
        Assert.True(construction.Succeeded);
        return ValueTask.FromResult(Create(construction.Document!, access));
    }

    internal static async ValueTask<NativePipelineFixture> CreateDemoAsync(CancellationToken cancellationToken = default) =>
        await CreateAsync(await FreshDemoSnapshotAsync(cancellationToken), cancellationToken: cancellationToken);

    internal static async ValueTask<DocumentSnapshot> FreshDemoSnapshotAsync(CancellationToken cancellationToken = default)
    {
        var saved = (await BpmnDemoStartupDocumentProvider.GetInitialDocumentAsync(cancellationToken)).CaptureSnapshot();
        // Synthetic metrics are deliberately prepared in each regression's actual renderer.
        // Native byte-roundtrip tests independently retain matching prepared geometry.
        return new(saved.SemanticModel, new VisualModelSnapshot(saved.DocumentId, saved.Revision,
            saved.VisualModel.VisualStates, saved.VisualModel.ProfileElementPresentations), saved.Metadata, saved.Publication);
    }
    // Cross-Pool routing regressions explicitly model Lanes of one Participant.
    internal static async Task AssignSharedParticipantAsync(
        Func<Inceptus.DiagramEngine.Contracts.Commands.ICommand, Task> execute,
        Func<DocumentSnapshot> capture,
        params Inceptus.DiagramEngine.Contracts.Primitives.SemanticElementId[] pools)
    {
        var collaboration = new Inceptus.DiagramEngine.Contracts.Primitives.SemanticElementId("test:lane-collaboration");
        var participant = new Inceptus.DiagramEngine.Contracts.Primitives.SemanticElementId("test:lane-participant");
        var snapshot = capture();
        if (!snapshot.SemanticModel.ModelProfiles.IsAvailable(Inceptus.DiagramEngine.Bpmn.Profiles.BpmnModelProfiles.OrganizationalId))
            await execute(new Inceptus.DiagramEngine.Contracts.Commands.SetModelProfileAvailabilityCommand(snapshot.DocumentId, snapshot.Revision,
                [new(Inceptus.DiagramEngine.Bpmn.Profiles.BpmnModelProfiles.OrganizationalId, true)]));
        snapshot = capture();
        await execute(new Inceptus.DiagramEngine.Bpmn.Commands.CreateBpmnCollaborationCommand(snapshot.DocumentId, snapshot.Revision, collaboration, "Test collaboration"));
        snapshot = capture();
        await execute(new Inceptus.DiagramEngine.Bpmn.Commands.CreateBpmnParticipantCommand(snapshot.DocumentId, snapshot.Revision, participant, collaboration, name: "Shared participant"));
        foreach (var pool in pools)
        {
            snapshot = capture();
            await execute(new Inceptus.DiagramEngine.Bpmn.Commands.SetBpmnPoolParticipantCommand(snapshot.DocumentId, snapshot.Revision, pool, participant));
        }
    }

    internal static async Task<Document> PrepareFreshDocumentAsync(Document document,
        EditingSessionConfiguration configuration, Canvas2DRenderer renderer)
    {
        var snapshot = document.CaptureSnapshot();
        if (snapshot.VisualModel.RoutingScopes is not null) return document;
        var prepared = await new ConnectorRoutingStatePreparer(configuration, renderer).PrepareAsync(
            new(snapshot, snapshot, [], [], null, false, ConnectorRoutingPreparationPurpose.InitialConstruction),
            CancellationToken.None);
        Assert.True(prepared.Succeeded, string.Join("; ", prepared.Diagnostics.Select(static diagnostic => diagnostic.Message)));
        var reconstructed = DocumentReconstructor.Reconstruct(new DocumentSnapshot(snapshot.SemanticModel,
            new VisualModelSnapshot(snapshot.DocumentId, snapshot.Revision, snapshot.VisualModel.VisualStates,
                snapshot.VisualModel.ProfileElementPresentations, prepared.RoutingScopes,
                prepared.DocumentRoutingStates), snapshot.Metadata, snapshot.Publication),
            configuration.ConnectorAnchorPolicyProvider);
        Assert.True(reconstructed.Succeeded);
        return reconstructed.Document!;
    }

    internal static ConnectorRoutingRecord SavedRoute(DocumentSnapshot document, VisualStateId id) =>
        document.VisualModel.RoutingScopes!.Value.SelectMany(scope => scope.Connectors)
            .Single(record => record.VisualStateId == id);

    internal static async Task SetRoutingTypeAsync(EditingSession session, VisualStateId id, ConnectorRoutingType type)
    {
        var state = session.CaptureState();
        var result = await session.ExecuteAsync(new SetConnectorRoutingTypeCommand(state.DocumentId, state.DocumentRevision, id, type));
        Assert.True(result.Succeeded, string.Join("; ", result.Diagnostics.Select(diagnostic => diagnostic.Message)));
        await session.WaitForIdleAsync();
    }

}
