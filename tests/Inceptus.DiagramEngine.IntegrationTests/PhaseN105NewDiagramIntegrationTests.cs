using System.Reflection;
using Inceptus.DiagramEngine.Demo.Demo;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Bpmn.Commands;
using Inceptus.DiagramEngine.Bpmn.Profiles;
using Inceptus.DiagramEngine.Bpmn.Semantics;
using Inceptus.DiagramEngine.Canvas2D.EditingSession;
using Inceptus.DiagramEngine.Canvas2D.Rendering;
using Inceptus.DiagramEngine.Contracts.Canvas2D;
using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Contracts.Routing;
using Inceptus.DiagramEngine.Contracts.EditorState;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Profiles;
using Inceptus.DiagramEngine.Contracts.Visuals;
using Inceptus.DiagramEngine.Organizational.Commands;
using Inceptus.DiagramEngine.Organizational.Semantics;
using Inceptus.DiagramEngine.Runtime.Documents;
using ViewportSnapshot = Inceptus.DiagramEngine.Contracts.EditorState.ViewportSnapshot;

namespace Inceptus.DiagramEngine.IntegrationTests;

public sealed class PhaseN105NewDiagramIntegrationTests
{
    [Fact]
    public async Task ComplexEditorResetThenFirstEditAndUndoStayInsideTheFreshDocument()
    {
        await using var native = await NativeSessionFixture.CreateAsync();
        await using var fixture = await PublicSessionIntegrationFixture.CreateAsync(native.Composition.Document.CaptureSnapshot());
        var oldSession = fixture.Owner;
        var oldDocument = Document(oldSession);

        await CommitAsync(oldSession, new SetModelProfileAvailabilityCommand(
            oldDocument.DocumentId,
            oldDocument.Revision,
            [new ModelProfileAvailabilityChange(BpmnModelProfiles.OrganizationalId, true)]));
        await CommitAsync(oldSession, new CreateOrganizationalPoolCommand(
            oldDocument.DocumentId,
            oldDocument.Revision,
            new SemanticElementId("test:n10.5:integration:pool-a"),
            oldDocument.SemanticModel.RootScopeId,
            OrganizationalPoolCreationMode.AdoptEligibleUnassigned,
            "Operations"));
        await CommitAsync(oldSession, new CreateOrganizationalPoolCommand(
            oldDocument.DocumentId,
            oldDocument.Revision,
            new SemanticElementId("test:n10.5:integration:pool-b"),
            oldDocument.SemanticModel.RootScopeId,
            OrganizationalPoolCreationMode.Empty,
            "Fulfilment"));
        await NativeBpmnTestPipeline.SetRoutingTypeAsync(oldSession,
            BpmnDemoPipeline.FirstSequenceFlowVisualId, ConnectorRoutingType.Manual);
        var route = NativeBpmnTestPipeline.SavedRoute(oldDocument.CaptureSnapshot(),
            BpmnDemoPipeline.FirstSequenceFlowVisualId).Path;
        await CommitAsync(oldSession, new UpdateConnectionRouteCommand(
            oldDocument.DocumentId,
            oldDocument.Revision,
            BpmnDemoPipeline.FirstSequenceFlowVisualId,
            [route[0], new PointD(route[0].X + 80d, route[0].Y + 55d), route[^1]]));
        Assert.True((await oldSession.UpdateModelProfileElementViewStateAsync(
            oldSession.CaptureState().ModelProfileElementViewState.WithCollapsed(
                BpmnModelProfiles.OrganizationalId,
                new SemanticElementId("test:n10.5:integration:pool-a"),
                isCollapsed: true))).Succeeded);
        await oldSession.WaitForIdleAsync();
        Assert.True((await oldSession.NavigateToScopeAsync(
            BpmnDemoPipeline.ProcessOrderScopeId)).Succeeded);
        await oldSession.WaitForIdleAsync();
        var oldScoped = oldSession.CaptureState();
        var oldSelection = oldScoped.CurrentScene!.Items
            .Select(static item => item.Origin.VisualStateId)
            .First(static id => id is not null)!;
        Assert.True((await oldSession.UpdateEditorStateAsync(new EditorStateSnapshot(
            selection: [oldSelection],
            activeToolId: "test:n10.5:integration:tool",
            viewport: new ViewportSnapshot(1.6d, new VectorD(90d, -35d))))).Succeeded);
        await oldSession.WaitForIdleAsync();
        var oldState = oldSession.CaptureState();
        var oldIdentity = oldDocument.DocumentId;
        Assert.NotEmpty(oldDocument.SemanticModel.Elements);
        Assert.NotEmpty(oldDocument.SemanticModel.Relationships);
        Assert.NotEmpty(oldDocument.SemanticModel.NestedScopes);
        Assert.NotEmpty(oldDocument.SemanticModel.ProfileAssignments);
        Assert.NotEmpty(oldDocument.VisualModel.ProfileElementPresentations);
        Assert.Contains(oldDocument.CaptureSnapshot().VisualModel.RoutingScopes!.Value.SelectMany(scope => scope.Connectors),
            static record => record.RoutingType == ConnectorRoutingType.Manual && !record.ManualDefinition!.Value.IsEmpty);
        Assert.All(oldDocument.VisualModel.VisualStates, static visual => Assert.Empty(visual.Route));
        Assert.NotEqual(oldDocument.SemanticModel.RootScopeId, oldState.ActiveScopeId);
        Assert.True(oldState.HistoryStatus.EntryCount >= 5);

        var oldAttachment = fixture.Guard.AttachmentId;
        var reset = await fixture.Session.Documents.CreateAsync(new("bpmn:empty", ActionArguments.Empty, new()),
            new DocumentInstallationExpectation.Active(fixture.Guard));
        await fixture.IdleAsync();

        Assert.True(reset.Status == OperationStatus.Succeeded, string.Join("; ", reset.Diagnostics));
        var newSession = fixture.Owner;
        var newDocument = Document(newSession);
        var fresh = newSession.CaptureState();
        Assert.NotEqual(oldIdentity, newDocument.DocumentId);
        Assert.Equal(DocumentRevision.Zero, fresh.DocumentRevision);
        Assert.Empty(newDocument.SemanticModel.Elements);
        Assert.Empty(newDocument.SemanticModel.Relationships);
        Assert.Empty(newDocument.SemanticModel.NestedScopes);
        Assert.Empty(newDocument.SemanticModel.ScopeMemberships);
        Assert.Empty(newDocument.SemanticModel.ModelProfiles.AvailableProfileIds);
        Assert.Empty(newDocument.SemanticModel.ProfileAssignments);
        Assert.Empty(newDocument.VisualModel.VisualStates);
        Assert.Empty(newDocument.VisualModel.ProfileElementPresentations);
        Assert.Equal(newDocument.SemanticModel.RootScopeId, fresh.ActiveScopeId);
        Assert.Equal(0, fresh.HistoryStatus.EntryCount);
        Assert.Empty(fresh.EditorState.Selection);
        Assert.Null(fresh.EditorState.ActiveToolId);
        Assert.Equal(1d, fresh.EditorState.Viewport.Zoom);
        Assert.Equal(default, fresh.EditorState.Viewport.Pan);
        Assert.Equal(EditingSessionStatus.Ready, fresh.Status);
        Assert.Same(oldSession, newSession);
        Assert.NotEqual(oldAttachment, fixture.Guard.AttachmentId);

        await CommitAsync(newSession, new CreateBpmnTaskCommand(
            newDocument.DocumentId,
            newDocument.Revision,
            new SemanticElementId("test:n10.5:integration:first-task"),
            new VisualStateId("test:n10.5:integration:first-task:visual"),
            new PointD(240d, 180d),
            new SizeD(160d, 100d),
            "TASK-1",
            "First task",
            1,
            VisualPlacementMode.Pinned,
            targetScopeId: newDocument.SemanticModel.RootScopeId));
        Assert.Single(newDocument.SemanticModel.Elements);
        Assert.Equal(1, newSession.CaptureState().HistoryStatus.EntryCount);

        var undo = await newSession.UndoAsync();
        Assert.True(undo.Succeeded, Format(undo.Diagnostics));
        await newSession.WaitForIdleAsync();
        Assert.Equal(newDocument.DocumentId, newSession.CaptureState().DocumentId);
        Assert.Empty(newDocument.SemanticModel.Elements);
        Assert.NotEqual(oldIdentity, newSession.CaptureState().DocumentId);
    }

    private static async ValueTask CommitAsync(EditingSession session, ICommand command)
    {
        var result = await session.ExecuteAsync(command);
        Assert.True(result.IsCommitted, Format(result.Diagnostics));
        await session.WaitForIdleAsync();
        Assert.Equal(EditingSessionStatus.Ready, session.CaptureState().Status);
    }

    private static Document Document(EditingSession session) =>
        Assert.IsType<Document>(typeof(EditingSession)
            .GetField("_document", BindingFlags.NonPublic | BindingFlags.Instance)!
            .GetValue(session));

    private static string Format(
        IEnumerable<Inceptus.DiagramEngine.Contracts.Diagnostics.Diagnostic> diagnostics) =>
        string.Join(Environment.NewLine, diagnostics.Select(static diagnostic =>
            $"{diagnostic.Code}: {diagnostic.Message}"));

}
