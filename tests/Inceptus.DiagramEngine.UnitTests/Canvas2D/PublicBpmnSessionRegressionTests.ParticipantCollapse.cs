using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Canvas2D.EditingSession;
using Inceptus.DiagramEngine.Contracts.Publishing;
using Inceptus.DiagramEngine.Bpmn.Commands;
using Inceptus.DiagramEngine.Bpmn.Publishing;
using Inceptus.DiagramEngine.Bpmn.Semantics;
using Inceptus.DiagramEngine.Canvas2D.Publishing;
using Inceptus.DiagramEngine.Canvas2D.Scene;
using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Contracts.EditorState;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Canvas2D;
using Inceptus.DiagramEngine.Contracts.Visuals;
using Inceptus.DiagramEngine.Organizational.Profiles;
using Inceptus.DiagramEngine.Organizational.Semantics;
using Inceptus.DiagramEngine.Organizational.Commands;
using Inceptus.DiagramEngine.Runtime.Documents;

namespace Inceptus.DiagramEngine.UnitTests.Canvas2D;

public sealed partial class PublicBpmnSessionRegressionTests
{
    [Fact]
    public async Task A22CompactGroupEnvelopeAndAnchorsFollowSceneMapWithoutPersistingGeometry()
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A22ConnectionSnapshot());
        await fixture.SelectAsync(A22ViewParticipantVisualId);
        await fixture.IdleAsync();
        var before = fixture.Snapshot;
        var original = A22ViewBody(fixture.State.CurrentScene!, A22ViewParticipantId).Bounds;
        var choices = fixture.Session.CaptureState().ProfileView.Value.Value.Choices;
        var collapsed = choices with { Expanded = choices.Expanded.SetItem(new(OrganizationalModelProfile.Id, A22ViewPoolId), false) };
        Assert.Equal(OperationStatus.Succeeded, (await fixture.Session.Presentation.SetProfileVisibilityAsync(collapsed, fixture.View)).Status);
        await fixture.IdleAsync();
        var scene = fixture.State.CurrentScene!;
        var body = A22ViewBody(scene, A22ViewParticipantId);
        Assert.True(body.Bounds.Height < original.Height);
        Assert.Equal(original, body.DerivedRegionMapping!.LogicalBounds);
        var anchor = Assert.Single(scene.Items, item => item.Metadata.TryGetValue(
            Inceptus.DiagramEngine.Canvas2D.Interaction.Canvas2DConnectorAnchorMetadata.AnchorId, out var id) &&
            id.TextValue == A22SourceAnchor(A22ViewParticipantVisualId).Value);
        Assert.Equal(scene.SpatialPresentationPlan!.MapLogicalToScene(new PointD(original.Left + original.Width / 2d, original.Bottom)), Center(anchor.Bounds));
        Assert.Same(before, fixture.Snapshot);
        var hidden = new ProfileViewRequest(System.Collections.Immutable.ImmutableDictionary<Inceptus.DiagramEngine.Contracts.Primitives.ModelProfileId, bool>.Empty.Add(OrganizationalModelProfile.Id, false),
            System.Collections.Immutable.ImmutableDictionary<Inceptus.DiagramEngine.Contracts.Profiles.ModelProfileElementViewStateKey, bool>.Empty);
        Assert.Equal(OperationStatus.Succeeded, (await fixture.Session.Presentation.SetProfileVisibilityAsync(hidden, fixture.View)).Status);
        await fixture.IdleAsync();
        Assert.False(A22ViewBody(fixture.State.CurrentScene!, A22ViewParticipantId).IsVisible);
        Assert.True(fixture.State.ModelProfileElementViewState.IsCollapsed(OrganizationalModelProfile.Id, A22ViewPoolId));
        Assert.Same(before, fixture.Snapshot);
    }
}
