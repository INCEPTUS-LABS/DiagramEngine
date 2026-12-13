using Inceptus.DiagramEngine.Contracts.Visuals;
using Inceptus.DiagramEngine.Demo.Demo;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Canvas2D.EditingSession;
using Inceptus.DiagramEngine.Canvas2D.Rendering;
using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Contracts.Documents;
using Inceptus.DiagramEngine.Contracts.EditorState;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Profiles;
using Inceptus.DiagramEngine.Organizational.Commands;
using Inceptus.DiagramEngine.Organizational.Profiles;
using Inceptus.DiagramEngine.Organizational.Semantics;
using Inceptus.DiagramEngine.Runtime.Documents;

namespace Inceptus.DiagramEngine.IntegrationTests;

public sealed partial class PhaseN103NativeDocumentPresentationIntegrationTests
{
    private static readonly SemanticElementId PoolAId =
        new("inceptus:n10.3:organization:pool:a");
    private static readonly SemanticElementId PoolBId =
        new("inceptus:n10.3:organization:pool:b");

    [Fact]
    public async Task OrganizationalAndScopeDocumentReattachesWithExactNativeStateAndFreshAttachment()
    {
        var (source, unassigned) = await CreateSourceDocumentAsync();
        var expected = source.CaptureSnapshot();
        var bytes = NativeDocumentSerializer.Export(source);
        await using var fixture = await PublicSessionIntegrationFixture.CreateAsync(expected);
        var owner = fixture.Owner;
        var first = fixture.Guard;
        var model = fixture.Document.SemanticModel;
        Assert.NotEmpty(model.ProfileAssignments);
        Assert.Equal(2, fixture.Document.VisualModel.ProfileElementPresentations.Length);
        Assert.Equal(2, OrganizationalSemantics.GetOrderedPoolsInScope(fixture.Document, model.RootScopeId).Length);
        Assert.DoesNotContain(model.ProfileAssignments, a => a.SemanticElementId == unassigned);
        Assert.Contains(model.Elements, e => e.Id == unassigned);
        var pool = OrganizationalSemantics.GetOrderedPoolsInScope(fixture.Document, model.RootScopeId)[0];
        var choices = fixture.State.ProfileView.Value.Value.Choices;
        Assert.Equal(OperationStatus.Succeeded, (await fixture.Session.Presentation.SetProfileVisibilityAsync(choices with
        { Expanded = choices.Expanded.SetItem(new(OrganizationalModelProfile.Id, pool.Id), false) }, fixture.View)).Status);
        Assert.Equal(OperationStatus.Succeeded, (await fixture.Session.Presentation.SetProfileVisibilityAsync(new(
            choices.Visibility.SetItem(OrganizationalModelProfile.Id, false),
            System.Collections.Immutable.ImmutableDictionary<ModelProfileElementViewStateKey, bool>.Empty), fixture.View)).Status);
        var nested = model.NestedScopes.Single(scope => scope.ParentScopeId == model.RootScopeId);
        Assert.Equal(OperationStatus.Succeeded, (await fixture.Session.Navigation.NavigateAsync(new NavigationIntent.OpenScope(nested.Id), fixture.View)).Status);
        await fixture.IdleAsync();
        var visual = owner.CaptureState().CurrentScene!.Items.Select(i => i.Origin.VisualStateId).First(id => id is not null)!;
        Assert.Equal(OperationStatus.Succeeded, (await fixture.Session.Selection.SetAsync(new(SelectionMode.Replace, [fixture.Target(visual)]), fixture.View)).Status);
        Assert.Equal(OperationStatus.Succeeded, (await fixture.Session.Viewport.ApplyAsync(new ViewportIntent.Set(new(1.3, new(29, -17))), fixture.View)).Status);
        Assert.Equal(OperationStatus.Succeeded, (await fixture.Session.Documents.ValidateAsync(fixture.Guard)).Status);
        Assert.True(fixture.State.Validation.IsAvailable);
        Assert.True(owner.CaptureState().ModelProfileElementViewState.IsCollapsed(OrganizationalModelProfile.Id, pool.Id));
        await fixture.ReplaceAsync(expected);
        Assert.Same(owner, fixture.Owner);
        Assert.NotEqual(first.AttachmentId, fixture.Guard.AttachmentId);
        Assert.Equal(expected, fixture.Document);
        var fresh = owner.CaptureState();
        Assert.Equal(model.RootScopeId, fresh.ActiveScopeId);
        Assert.Equal(0, fresh.HistoryStatus.EntryCount);
        Assert.False(fresh.HistoryStatus.CanUndo);
        Assert.False(fresh.HistoryStatus.CanRedo);
        Assert.Empty(fresh.EditorState.Selection);
        Assert.Null(fresh.EditorState.SemanticSceneSelection);
        Assert.Null(fresh.EditorState.ActiveGesture);
        Assert.Equal(1d, fresh.EditorState.Viewport.Zoom);
        Assert.Equal(default, fresh.EditorState.Viewport.Pan);
        // The new attachment starts with the configured initial profile view.
        Assert.Equal(ModelProfileViewStateSnapshot.Empty, fresh.ModelProfileViewState);
        Assert.Equal(ModelProfileElementViewStateSnapshot.Empty, fresh.ModelProfileElementViewState);
        Assert.False(fixture.State.Validation.IsAvailable);
        Assert.Equal(EditingSessionStatus.Ready, fresh.Status);
        Assert.NotNull(fresh.CurrentScene);
        var save = await fixture.Session.Documents.CaptureNativeSaveAsync(fixture.Guard);
        Assert.Equal(OperationStatus.Succeeded, save.Status);
        Assert.Equal(bytes.AsEnumerable(), save.Value.Value.Bytes.AsEnumerable());
        fixture.Session.Documents.ReleaseSaveCheckpoint(save.Value.Value.Checkpoint);
    }

    private static async ValueTask<(Document Document, SemanticElementId UnassignedElementId)>
        CreateSourceDocumentAsync()
    {
        var composition = await NativeBpmnTestPipeline.CreateDemoAsync();
        var document = composition.Document;
        var renderer = CreateRenderer(
            new NativeRecordingRenderExecution());
        var initialization = await renderer.InitializeAsync(
            "phase-n103-source",
            new Canvas2DSurfaceSize(1600d, 1000d, 1d));
        Assert.True(initialization.Succeeded, Diagnostics(initialization.Diagnostics));
        document = await NativeBpmnTestPipeline.PrepareFreshDocumentAsync(document, composition.Configuration, renderer);
        var attachment = await EditingSession.AttachAsync(
            document,
            renderer,
            composition.Configuration);
        Assert.Equal(EditingSessionAttachStatus.Ready, attachment.Status);
        await using var session = Assert.IsType<EditingSession>(attachment.Session);
        var rootScopeId = session.CaptureState().ActiveScopeId;

        await ExecuteCommittedAsync(
            session,
            new SetModelProfileAvailabilityCommand(
                document.DocumentId,
                document.Revision,
                [new ModelProfileAvailabilityChange(
                    OrganizationalModelProfile.Id,
                    isAvailable: true)]));
        await ExecuteCommittedAsync(
            session,
            new CreateOrganizationalPoolCommand(
                document.DocumentId,
                document.Revision,
                PoolAId,
                rootScopeId,
                OrganizationalPoolCreationMode.AdoptEligibleUnassigned,
                "Operations"));
        await ExecuteCommittedAsync(
            session,
            new CreateOrganizationalPoolCommand(
                document.DocumentId,
                document.Revision,
                PoolBId,
                rootScopeId,
                OrganizationalPoolCreationMode.Empty,
                "Fulfilment"));
        await NativeBpmnTestPipeline.AssignSharedParticipantAsync(async command => await ExecuteCommittedAsync(session, command),
            document.CaptureSnapshot, PoolAId, PoolBId);
        var independentId = new SemanticElementId("native:presentation:independent");
        await ExecuteCommittedAsync(session, new Inceptus.DiagramEngine.Bpmn.Commands.CreateBpmnTaskCommand(document.DocumentId, document.Revision,
            independentId, new VisualStateId("native:presentation:independent:visual"),
            new PointD(100d, 100d), new SizeD(120d, 80d), "INDEPENDENT", "Independent", 998,
            VisualPlacementMode.Pinned, targetScopeId: rootScopeId));
        await ExecuteCommittedAsync(session, new AssignOrganizationalElementCommand(document.DocumentId, document.Revision, independentId, PoolAId));
        var assigned = document.SemanticModel.ProfileAssignments
            .Where(static assignment =>
                assignment.ProfileId == OrganizationalModelProfile.Id)
            .Select(static assignment => assignment.SemanticElementId)
            .Take(2)
            .ToArray();
        Assert.Equal(2, assigned.Length);
        var scope = document.CaptureSnapshot().VisualModel.RoutingScopes!.Value
            .Single(candidate => candidate.ScopeId == rootScopeId);
        var authoredCapacity = scope.Geometry.Regions.Single(region => region.ContainerSemanticElementId == PoolAId).ExpandedHeight;
        foreach (var region in scope.Geometry.Regions.Where(region => region.ContainerSemanticElementId != PoolAId &&
                     region.ExpandedHeight < authoredCapacity))
            await ExecuteCommittedAsync(session, new SetOrganizationalRegionExpandedHeightCommand(
                document.DocumentId, document.Revision, rootScopeId, region.Id, authoredCapacity));
        await ExecuteCommittedAsync(
            session,
            new AssignOrganizationalElementCommand(
                document.DocumentId,
                document.Revision,
                assigned[0],
                PoolBId));
        await ExecuteCommittedAsync(
            session,
            new UnassignOrganizationalElementCommand(
                document.DocumentId,
                document.Revision,
                independentId));

        return (document, independentId);
    }

    private static async ValueTask ExecuteCommittedAsync(
        EditingSession session,
        ICommand command)
    {
        var result = await session.ExecuteAsync(command);
        Assert.True(result.IsCommitted, Diagnostics(result.Diagnostics));
        await session.WaitForIdleAsync();
        var state = session.CaptureState();
        Assert.True(state.Status == EditingSessionStatus.Ready, Diagnostics(state.RuntimeDiagnostics.Concat(state.PresentationDiagnostics)));
    }

    private static Canvas2DRenderer CreateRenderer(
        NativeRecordingRenderExecution execution) =>
        new(
            execution,
            new Canvas2DRendererConfiguration(
                fontResources:
                [
                    new Canvas2DFontResource(
                        "org.dejavu.DejaVuSans",
                        "2.37",
                        "DejaVu Sans",
                        "fonts/DejaVuSans-2.37.ttf"),
                ],
                defaultFontFamily: "DejaVu Sans"));

    private static string Diagnostics(
        IEnumerable<Inceptus.DiagramEngine.Contracts.Diagnostics.Diagnostic> diagnostics) =>
        string.Join(
            Environment.NewLine,
            diagnostics.Select(static diagnostic =>
                $"{diagnostic.Code}: {diagnostic.Message}"));

}
