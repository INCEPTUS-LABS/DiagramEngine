using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.EditorState;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Organizational.Semantics;
using Inceptus.DiagramEngine.Runtime.Documents;

namespace Inceptus.DiagramEngine.UnitTests.Canvas2D;

public sealed partial class PublicBpmnSessionRegressionTests
{
    [Theory]
    [InlineData("x1")]
    [InlineData("x2")]
    [InlineData("x3")]
    public async Task A22UnassignmentSeparatesStandalonePoolAndKeepsRemainingLanesTogether(string source)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(await OrderingFixtureAsync());
        var before = fixture.Snapshot;
        var historyCount = fixture.Session.CaptureState().History.EntryCount;
        var poolId = new SemanticElementId(source);
        await fixture.IdleAsync();
        var result = await fixture.SetPropertyAsync(new TargetRef.SemanticElement(poolId), "participant", Inceptus.DiagramEngine.Contracts.Properties.PropertyValue.FromText(string.Empty));
        Assert.True(result.Commit.HasValue, string.Join(";", result.Diagnostics));
        var after = fixture.Snapshot;
        var refreshed = await fixture.InspectAsync(new TargetRef.SemanticElement(poolId));
        Assert.Equal(string.Empty, refreshed.Fields.Single(field => field.Id == "participant").Value!.TextValue);
        fixture.Session.Properties.Release(refreshed.Edit!);
        Assert.Null(OrganizationalSemantics.GetParticipantId(after.SemanticModel.Elements.Single(element => element.Id == poolId)));
        string[] expectedOrder = source == "x2"
            ? ["a", "x1", "x3", "x2", "b", "y1", "y2", "c"]
            : ["a", "x1", "x2", "x3", "b", "y1", "y2", "c"];
        Assert.Equal(expectedOrder, OrderingRegions(after).Select(region => region.ContainerSemanticElementId!.Value));
        var cursor = AssignmentRegion(before, "a").ContentBounds!.Value.Top;
        SemanticElementId? previousParticipant = null;
        foreach (var id in expectedOrder)
        {
            var original = AssignmentRegion(before, id);
            var current = AssignmentRegion(after, id);
            var participant = OrganizationalSemantics.GetParticipantId(after.SemanticModel.Elements.Single(element => element.Id.Value == id));
            if (id != expectedOrder[0] && (participant is null || participant != previousParticipant)) cursor += 40d;
            Assert.Equal(cursor, current.ContentBounds!.Value.Top);
            Assert.Equal(original.ExpandedHeight, current.ExpandedHeight);
            Assert.Equal(original.ContentBounds!.Value.X, current.ContentBounds.Value.X);
            Assert.Equal(original.ContentBounds.Value.Width, current.ContentBounds.Value.Width);
            Assert.Equal(original.LocalToScopeTransform!.Value.OffsetY + cursor - original.ContentBounds.Value.Top,
                current.LocalToScopeTransform!.Value.OffsetY);
            cursor = current.ContentBounds.Value.Bottom;
            previousParticipant = participant;
        }
        Assert.Equal(AssignmentRegion(before, "a"), AssignmentRegion(after, "a"));
        Assert.Equal(before.VisualModel.VisualStates.AsEnumerable(), after.VisualModel.VisualStates);
        Assert.Equal(before.SemanticModel.ProfileAssignments.AsEnumerable(), after.SemanticModel.ProfileAssignments);
        Assert.Equal(before.SemanticModel.Elements.Where(element => element.Id != poolId), after.SemanticModel.Elements.Where(element => element.Id != poolId));
        Assert.Equal(before.Revision.Increment(), after.Revision);
        Assert.Equal(historyCount + 1, fixture.Session.CaptureState().History.EntryCount);
        for (var index = 0; index < 2; index++)
        {
            await fixture.UndoAsync();
            Assert.Equal(before.SemanticModel.Elements.AsEnumerable(), fixture.Snapshot.SemanticModel.Elements);
            Assert.Equal(before.VisualModel.RoutingScopes!.Value.AsEnumerable(), fixture.Snapshot.VisualModel.RoutingScopes!.Value);
            await fixture.RedoAsync();
            Assert.Equal(after.SemanticModel.Elements.AsEnumerable(), fixture.Snapshot.SemanticModel.Elements);
            Assert.Equal(after.VisualModel.RoutingScopes!.Value.AsEnumerable(), fixture.Snapshot.VisualModel.RoutingScopes!.Value);
        }
        var restored = fixture.Snapshot;
        var opened = NativeDocumentSerializer.Import(NativeDocumentSerializer.Export(restored).AsMemory());
        Assert.True(opened.Succeeded);
        await using var reopened = await PublicBpmnSessionFixture.CreateAsync(opened.Document!.CaptureSnapshot());
        Assert.Equal(restored, reopened.Snapshot);
    }
}
