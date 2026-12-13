using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Canvas2D.EditingSession;
using Inceptus.DiagramEngine.Bpmn;
using Inceptus.DiagramEngine.Bpmn.Presentation;
using Inceptus.DiagramEngine.Bpmn.Profiles;
using Inceptus.DiagramEngine.Bpmn.Semantics;
using Inceptus.DiagramEngine.Organizational.Semantics;
using Inceptus.DiagramEngine.Organizational.Profiles;
using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Canvas2D.Scene;
using Inceptus.DiagramEngine.Canvas2D.Interaction;
using Inceptus.DiagramEngine.Canvas2D.Rendering;
using Inceptus.DiagramEngine.Contracts.Canvas2D;
using Inceptus.DiagramEngine.Contracts.Documents;
using Inceptus.DiagramEngine.Contracts.EditorState;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Inceptus.DiagramEngine.Contracts.Metadata;
using Inceptus.DiagramEngine.Contracts.Presentation;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Profiles;
using Inceptus.DiagramEngine.Contracts.Properties;
using Inceptus.DiagramEngine.Contracts.Semantics;
using Inceptus.DiagramEngine.Contracts.Toolbox;
using Inceptus.DiagramEngine.Contracts.Visuals;
using Inceptus.DiagramEngine.Runtime.Documents;

namespace Inceptus.DiagramEngine.UnitTests.Canvas2D;

public sealed partial class PublicBpmnSessionRegressionTests
{
    [Fact]
    public async Task A22HostNormalProcessIncludesAssignedParticipantsWithoutIndependentBounds()
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A22ViewSnapshot());
        var state = fixture.State;
        Assert.NotNull(state.CurrentScene);
        Assert.Equal(A22ViewContext, state.PresentationContext);
        Assert.Equal(6, state.ProjectedGraph!.Nodes.Length);
        Assert.True(state.PresentationPlan!.Contains(A22ViewParticipantId));
        Assert.All(state.ProjectedGraph.Nodes.Where(node => node.Source.SemanticTypeId == BpmnSemanticTypes.Participant),
            node => Assert.NotNull(node.RegionEnvelope));
        var before = fixture.Snapshot;
        var history = state.HistoryStatus;
        Assert.DoesNotContain((await fixture.Session.Navigation.GetTargetsAsync(fixture.View)).Value.Value.Targets, choice => choice.View is DocumentPresentationContext);
        var rejected = await fixture.Session.Navigation.NavigateAsync(new NavigationIntent.OpenPresentation(new DocumentPresentationContext(A22ViewCollaborationId)), fixture.View);
        Assert.NotNull(rejected);
        Assert.Equal(OperationStatus.Unavailable, rejected.Status);
        Assert.Same(before, fixture.Snapshot);
        Assert.Equal(history, fixture.State.HistoryStatus);
        Assert.Equal(A22ViewContext, fixture.State.PresentationContext);
    }

    [Fact]
    public async Task A22HostPoolTaskPropertiesUseLocalBoundsAndTypeHistoryKeepsProcessView()
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A22ViewSnapshot());
        await fixture.SelectAsync(A22ViewTaskVisualId);
        await fixture.IdleAsync();
        var original = await fixture.InspectAsync(fixture.Target(A22ViewTaskVisualId));
        Assert.Equal(new RectD(50d, 60d, 120d, 80d), ReadBounds(original));
        Assert.Equal(A22ViewContext, fixture.View.Context);
        var before = fixture.Snapshot;
        var patch = new PropertyPatch(System.Collections.Immutable.ImmutableDictionary<string, PropertyValue>.Empty, BpmnSemanticTypes.UserTask);

        var result = await fixture.Session.Editing.ApplyAsync(new EditIntent.ApplyProperties(original.Edit!, patch), new EditGuard.Document(original.Guard));
        fixture.Session.Properties.Release(original.Edit!);
        await fixture.IdleAsync();
        Assert.True(result.Commit.HasValue);
        Assert.Equal(BpmnSemanticTypes.UserTask, fixture.Snapshot.SemanticModel.Elements.Single(e => e.Id == A22ViewTaskId).TypeId);
        var updated = await fixture.InspectAsync(fixture.Target(A22ViewTaskVisualId));
        Assert.Equal(ReadBounds(original), ReadBounds(updated));
        fixture.Session.Properties.Release(updated.Edit!);
        Assert.Equal(before.VisualModel.VisualStates.AsEnumerable(), fixture.Snapshot.VisualModel.VisualStates);
        Assert.Equal(A22ViewContext, fixture.State.PresentationContext);

        await fixture.UndoAsync();
        Assert.Equal(BpmnSemanticTypes.Task, fixture.Snapshot.SemanticModel.Elements.Single(e => e.Id == A22ViewTaskId).TypeId);
        Assert.Equal(A22ViewContext, fixture.State.PresentationContext);
        await fixture.RedoAsync();
        Assert.Equal(BpmnSemanticTypes.UserTask, fixture.Snapshot.SemanticModel.Elements.Single(e => e.Id == A22ViewTaskId).TypeId);
        Assert.Equal(A22ViewContext, fixture.State.PresentationContext);
    }

    [Fact]
    public async Task A22SharedParticipantLabelAndInternalTaskHaveIndependentSelection()
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A22ViewSnapshot());
        var scene = fixture.State.CurrentScene!;
        var label = A22ViewBody(scene, A22ViewParticipantId);
        Assert.Equal(Canvas2DHitTestMode.FillOrStroke, label.HitTestPolicy.Mode);
        await fixture.ClickAsync(Center(label.Bounds));
        await fixture.IdleAsync();
        Assert.Equal(A22ViewParticipantVisualId, Assert.Single(fixture.State.EditorState.Selection));
        scene = fixture.State.CurrentScene!;
        await fixture.ClickAsync(Center(A22ViewBody(scene, A22ViewTaskId).Bounds));
        await fixture.IdleAsync();
        Assert.Equal(A22ViewTaskVisualId, Assert.Single(fixture.State.EditorState.Selection));
    }

    [Fact]
    public async Task A22PropertiesDraftCannotCrossProcessContextAtSameRevision()
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A22ViewSnapshot());
        await fixture.SelectAsync(A22ViewTaskVisualId);
        await fixture.IdleAsync();
        var original = await fixture.InspectAsync(fixture.Target(A22ViewTaskVisualId));
        var patch = new PropertyPatch(System.Collections.Immutable.ImmutableDictionary<string, PropertyValue>.Empty, BpmnSemanticTypes.UserTask);
        Assert.Equal(OperationStatus.Succeeded, (await fixture.Session.Navigation.NavigateAsync(new NavigationIntent.OpenScope(new("a22:host:peer")), fixture.View)).Status);
        await fixture.IdleAsync();
        var before = fixture.Snapshot;
        Assert.Equal(original.Guard.Revision, before.Revision);
        var result = await fixture.Session.Editing.ApplyAsync(new EditIntent.ApplyProperties(original.Edit!, patch), new EditGuard.Document(original.Guard));
        fixture.Session.Properties.Release(original.Edit!);
        await fixture.IdleAsync();
        Assert.Equal(OperationStatus.Stale, result.Status);
        Assert.Same(before, fixture.Snapshot);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A22DerivedParticipantAnchorOwnerCannotBeMovedOrResized(bool resize)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A22ViewSnapshot());
        var before = fixture.Snapshot;
        ICommand command = resize
            ? new ResizeVisualStateCommand(before.DocumentId, before.Revision, A22ViewParticipantVisualId, new RectD(0d, 0d, 600d, 300d))
            : new MoveVisualStateCommand(before.DocumentId, before.Revision, A22ViewParticipantVisualId, new PointD(100d, 100d), VisualPlacementMode.Pinned);
        Assert.False((await fixture.ExecuteAsync(command)).Commit.HasValue);
        Assert.Same(before, fixture.Snapshot);
        Assert.Equal(0, fixture.State.HistoryStatus.EntryCount);
    }

    [Fact]
    public async Task A22ParticipantWithoutAnchorOwnerStillProjectsAndNativeRoundTrips()
    {
        var source = A22ViewSnapshot();
        var snapshot = new DocumentSnapshot(source.SemanticModel, new VisualModelSnapshot(source.DocumentId, source.Revision,
            source.VisualModel.VisualStates.Where(visual => visual.PlacementMode != VisualPlacementMode.Derived)), source.Metadata);
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(snapshot);
        var scene = fixture.Scene;
        Assert.Null(A22ViewBody(scene, A22ViewParticipantId).Origin.VisualStateId);
        var saved = (await fixture.Session.Documents.CaptureNativeSaveAsync(fixture.Guard)).Value.Value;
        fixture.Session.Documents.ReleaseSaveCheckpoint(saved.Checkpoint);
        var imported = NativeDocumentSerializer.Import(saved.Bytes.AsMemory(),
            new ElementConnectorAnchorPolicyRegistry(BpmnPluginRegistration.N100.ConnectorAnchorPolicies));
        Assert.True(imported.Succeeded);
        Assert.Equal(saved.Bytes.ToArray(), NativeDocumentSerializer.Export(imported.Document!).ToArray());
        Assert.DoesNotContain(imported.Document!.VisualModel.VisualStates, visual => visual.PlacementMode == VisualPlacementMode.Derived);
    }

    private static RectD ReadBounds(PropertySheet sheet) => new(
        sheet.Fields.Single(f => f.Id == "visual:x").Value!.NumberValue,
        sheet.Fields.Single(f => f.Id == "visual:y").Value!.NumberValue,
        sheet.Fields.Single(f => f.Id == "visual:width").Value!.NumberValue,
        sheet.Fields.Single(f => f.Id == "visual:height").Value!.NumberValue);
}
