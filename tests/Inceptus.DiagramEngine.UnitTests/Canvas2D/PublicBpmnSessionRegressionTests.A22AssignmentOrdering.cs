using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Bpmn.Commands;
using Inceptus.DiagramEngine.Contracts.Documents;
using Inceptus.DiagramEngine.Contracts.EditorState;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Routing;
using Inceptus.DiagramEngine.Organizational.Commands;
using Inceptus.DiagramEngine.Organizational.Semantics;
using Inceptus.DiagramEngine.Runtime.Documents;

namespace Inceptus.DiagramEngine.UnitTests.Canvas2D;

public sealed partial class PublicBpmnSessionRegressionTests
{
    private static readonly string[] AssignmentSourceOrder = ["a", "x1", "x2", "x3", "b", "y1", "y2"];

    [Theory]
    [InlineData("new")]
    [InlineData("below")]
    [InlineData("above")]
    public async Task A22AssignmentAppendsPoolAfterExistingLanesAndClosesVacatedSlotAbove(string scenario)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A22PoolSnapshot());
        var poolId = new SemanticElementId(scenario == "new" ? "new-pool" : "supplier");
        if (scenario == "new")
        {
            var initial = fixture.Snapshot;
            Assert.True((await fixture.ExecuteAsync(new CreateOrganizationalPoolCommand(fixture.Guard.DocumentId, fixture.Guard.Revision,
                poolId, initial.SemanticModel.RootScopeId, OrganizationalPoolCreationMode.Empty, "New Pool"))).Commit.HasValue);
            await fixture.IdleAsync();
            Assert.Equal(AssignmentRegion(initial, "sales"), AssignmentRegion(fixture.Snapshot, "sales"));
            Assert.Equal(AssignmentRegion(initial, "warehouse"), AssignmentRegion(fixture.Snapshot, "warehouse"));
        }
        else if (scenario == "above")
        {
            Assert.True((await fixture.ExecuteAsync(new MoveOrganizationalPoolCommand(fixture.Guard.DocumentId, fixture.Guard.Revision,
                poolId, OrganizationalPoolMoveDirection.Up))).Commit.HasValue);
            await fixture.IdleAsync();
        }
        var before = fixture.Snapshot;
        var history = fixture.Session.CaptureState().History.EntryCount;
        var oldGroupBottom = AssignmentRegion(before, "warehouse").ContentBounds!.Value.Bottom;
        var height = AssignmentRegion(before, poolId.Value).ExpandedHeight;
        await fixture.IdleAsync();
        var result = await fixture.SetPropertyAsync(new TargetRef.SemanticElement(poolId), "participant", Inceptus.DiagramEngine.Contracts.Properties.PropertyValue.FromText("company"));
        Assert.True(result.Commit.HasValue, string.Join(";", result.Diagnostics));
        var after = fixture.Snapshot;
        var refreshed = await fixture.InspectAsync(new TargetRef.SemanticElement(poolId));
        Assert.Equal("company", refreshed.Fields.Single(field => field.Id == "participant").Value!.TextValue);
        fixture.Session.Properties.Release(refreshed.Edit!);
        var offset = scenario == "above" ? -(height + 40d) : 0d;
        foreach (var id in new[] { "sales", "warehouse" })
        {
            var original = AssignmentRegion(before, id);
            var current = AssignmentRegion(after, id);
            Assert.Equal(original.ContentBounds!.Value.Top + offset, current.ContentBounds!.Value.Top);
            Assert.Equal(original.ExpandedHeight, current.ExpandedHeight);
            Assert.Equal(original.LocalToScopeTransform!.Value.OffsetY + offset, current.LocalToScopeTransform!.Value.OffsetY);
        }
        Assert.Equal(oldGroupBottom + offset, AssignmentRegion(after, poolId.Value).ContentBounds!.Value.Top);
        Assert.Equal(height, AssignmentRegion(after, poolId.Value).ExpandedHeight);
        Assert.Equal(before.VisualModel.VisualStates.AsEnumerable(), after.VisualModel.VisualStates);
        Assert.Equal(before.SemanticModel.ProfileAssignments.AsEnumerable(), after.SemanticModel.ProfileAssignments);
        Assert.Equal(before.SemanticModel.Elements.Where(element => element.Id != poolId), after.SemanticModel.Elements.Where(element => element.Id != poolId));
        Assert.Equal(before.Revision.Increment(), after.Revision);
        Assert.Equal(history + 1, fixture.Session.CaptureState().History.EntryCount);
        Assert.Single(fixture.Scene.Items, item => item.Geometry.Content == "Company A");
        var cursor = oldGroupBottom + offset + height + 40d;
        foreach (var region in before.VisualModel.RoutingScopes!.Value.Single().Geometry.Regions
                     .Where(region => region.ContainerSemanticElementId is { } id && id != poolId &&
                         id.Value is not "sales" and not "warehouse").OrderBy(region => region.ContentBounds!.Value.Top))
        {
            var current = AssignmentRegion(after, region.ContainerSemanticElementId!.Value);
            Assert.Equal(scenario == "above" ? cursor : Math.Max(cursor, region.ContentBounds!.Value.Top), current.ContentBounds!.Value.Top);
            Assert.Equal(region.ExpandedHeight, current.ExpandedHeight);
            cursor = current.ContentBounds.Value.Bottom + 40d;
        }
        await fixture.UndoAsync();
        Assert.Equal(before.SemanticModel.Elements.AsEnumerable(), fixture.Snapshot.SemanticModel.Elements);
        Assert.Equal(before.VisualModel.RoutingScopes!.Value.AsEnumerable(), fixture.Snapshot.VisualModel.RoutingScopes!.Value);
        await fixture.RedoAsync();
        Assert.Equal(after.SemanticModel.Elements.AsEnumerable(), fixture.Snapshot.SemanticModel.Elements);
        Assert.Equal(after.VisualModel.RoutingScopes!.Value.AsEnumerable(), fixture.Snapshot.VisualModel.RoutingScopes!.Value);
        var restored = fixture.Snapshot;
        var opened = NativeDocumentSerializer.Import(NativeDocumentSerializer.Export(restored).AsMemory());
        Assert.True(opened.Succeeded);
        await using var reopened = await PublicBpmnSessionFixture.CreateAsync(opened.Document!.CaptureSnapshot());
        Assert.Equal(restored, reopened.Snapshot);
    }



    [Theory]
    [InlineData("a")]
    [InlineData("x1")]
    [InlineData("x2")]
    [InlineData("x3")]
    [InlineData("b")]
    public async Task A22AssignmentFromAboveClosesSourceSlotAcrossUnequalParticipantBlocks(string source)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(await OrderingFixtureAsync());
        var before = fixture.Snapshot;
        Assert.True((await fixture.ExecuteAsync(new SetBpmnPoolParticipantCommand(fixture.Guard.DocumentId, fixture.Guard.Revision,
            new(source), new("participant-Y")))).Commit.HasValue);
        await fixture.IdleAsync();
        var after = fixture.Snapshot;
        var expectedOrder = AssignmentSourceOrder
            .Where(id => id != source).Append(source).Append("c").ToArray();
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
        Assert.Equal(before.VisualModel.VisualStates.AsEnumerable(), after.VisualModel.VisualStates);
        Assert.Equal(before.SemanticModel.ProfileAssignments.AsEnumerable(), after.SemanticModel.ProfileAssignments);
        await fixture.UndoAsync();
        Assert.Equal(before.VisualModel.RoutingScopes!.Value.AsEnumerable(), fixture.Snapshot.VisualModel.RoutingScopes!.Value);
        await fixture.RedoAsync();
        Assert.Equal(after.VisualModel.RoutingScopes!.Value.AsEnumerable(), fixture.Snapshot.VisualModel.RoutingScopes!.Value);
    }

    [Fact]
    public async Task A22AssignmentRepeatedAppendPreservesUnequalLanesAndMovesFollowingParticipantTogether()
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(await OrderingFixtureAsync());
        var initial = fixture.Snapshot;
        for (var index = 1; index <= 2; index++)
        {
            var pool = new SemanticElementId("added-" + index);
            Assert.True((await fixture.ExecuteAsync(new CreateOrganizationalPoolCommand(fixture.Guard.DocumentId, fixture.Guard.Revision,
                pool, initial.SemanticModel.RootScopeId, OrganizationalPoolCreationMode.Empty))).Commit.HasValue);
            await fixture.IdleAsync();
            var before = fixture.Snapshot;
            var lastLane = index == 1 ? "x3" : "added-1";
            Assert.True((await fixture.ExecuteAsync(new SetBpmnPoolParticipantCommand(fixture.Guard.DocumentId, fixture.Guard.Revision,
                pool, new("participant-X")))).Commit.HasValue);
            await fixture.IdleAsync();
            var after = fixture.Snapshot;
            foreach (var id in new[] { "a", "x1", "x2", "x3", lastLane })
                Assert.Equal(AssignmentRegion(before, id), AssignmentRegion(after, id));
            Assert.Equal(AssignmentRegion(before, lastLane).ContentBounds!.Value.Bottom,
                AssignmentRegion(after, pool.Value).ContentBounds!.Value.Top);
            var offset = AssignmentRegion(after, pool.Value).ExpandedHeight;
            foreach (var id in new[] { "b", "y1", "y2", "c" })
            {
                var oldRegion = AssignmentRegion(before, id);
                var changed = AssignmentRegion(after, id);
                Assert.Equal(oldRegion.ContentBounds!.Value.Top + offset, changed.ContentBounds!.Value.Top);
                Assert.Equal(oldRegion.ExpandedHeight, changed.ExpandedHeight);
            }
            Assert.Equal(before.VisualModel.VisualStates.AsEnumerable(), after.VisualModel.VisualStates);
            await fixture.UndoAsync();
            Assert.Equal(before.VisualModel.RoutingScopes!.Value.AsEnumerable(), fixture.Snapshot.VisualModel.RoutingScopes!.Value);
            await fixture.RedoAsync();
            Assert.Equal(after.VisualModel.RoutingScopes!.Value.AsEnumerable(), fixture.Snapshot.VisualModel.RoutingScopes!.Value);
        }
        Assert.Equal<string>(["a", "x1", "x2", "x3", "added-1", "added-2", "b", "y1", "y2", "c"],
            OrderingRegions(fixture.Snapshot).Select(region => region.ContainerSemanticElementId!.Value));
    }

    [Fact]
    public async Task A22UnassignOnlyLaneKeepsGeometryAndHistoryWithNoRegionDelta()
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A22PoolSnapshot());
        Assert.True((await fixture.ExecuteAsync(new SetBpmnPoolParticipantCommand(fixture.Guard.DocumentId, fixture.Guard.Revision,
            new("warehouse"), null))).Commit.HasValue);
        await fixture.IdleAsync();
        var before = fixture.Snapshot;
        Assert.True((await fixture.ExecuteAsync(new SetBpmnPoolParticipantCommand(fixture.Guard.DocumentId, fixture.Guard.Revision,
            new("sales"), null))).Commit.HasValue);
        await fixture.IdleAsync();
        var after = fixture.Snapshot;
        Assert.Equal(before.VisualModel.RoutingScopes!.Value.Single().Geometry.Regions.AsEnumerable(),
            after.VisualModel.RoutingScopes!.Value.Single().Geometry.Regions);
        await fixture.UndoAsync();
        Assert.Equal(before.SemanticModel.Elements.AsEnumerable(), fixture.Snapshot.SemanticModel.Elements);
        Assert.Equal(before.VisualModel.RoutingScopes!.Value.AsEnumerable(), fixture.Snapshot.VisualModel.RoutingScopes!.Value);
        await fixture.RedoAsync();
        Assert.Equal(after.SemanticModel.Elements.AsEnumerable(), fixture.Snapshot.SemanticModel.Elements);
        Assert.Equal(after.VisualModel.RoutingScopes!.Value.AsEnumerable(), fixture.Snapshot.VisualModel.RoutingScopes!.Value);
    }
    private static SpatialRegionGeometrySnapshot AssignmentRegion(DocumentSnapshot document, string pool) =>
        document.VisualModel.RoutingScopes!.Value.Single().Geometry.Regions.Single(region => region.ContainerSemanticElementId?.Value == pool);
}
