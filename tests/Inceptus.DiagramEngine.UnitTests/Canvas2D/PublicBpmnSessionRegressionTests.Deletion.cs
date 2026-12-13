using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Visuals;
using Inceptus.DiagramEngine.Runtime.Documents;

namespace Inceptus.DiagramEngine.UnitTests.Canvas2D;

public sealed partial class PublicBpmnSessionRegressionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NativeDeletionActionIsOneCommitAndRestoresExactNodeOrConnection(bool connection)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A23Snapshot(A23Edges("linear")));
        var visual = connection ? fixture.Snapshot.VisualModel.VisualStates.First(v => v.SourceAnchorId is not null)
            : fixture.Snapshot.VisualModel.VisualStates.Single(v => v.SemanticElementId.Value == "a");
        var target = fixture.Target(visual.Id);
        await fixture.SelectAsync(visual.Id);
        var before = fixture.Snapshot;
        Assert.True((await fixture.InvokeAsync("bpmn:delete", target: target)).Commit.HasValue);
        Assert.Equal(before.Revision.Increment(), fixture.Guard.Revision);
        Assert.Equal(1, fixture.Session.CaptureState().History.EntryCount);
        Assert.DoesNotContain(fixture.Snapshot.VisualModel.VisualStates, v => v.Id == visual.Id);
        Assert.Empty(fixture.SelectionIds);
        if (connection)
        {
            Assert.False(fixture.Snapshot.SemanticModel.TryGetRelationship(visual.SemanticElementId, out _));
            Assert.False(ConnectorAnchorOccupancy.IsOccupied(fixture.Snapshot.VisualModel, visual.SourceAnchorId!));
            Assert.False(ConnectorAnchorOccupancy.IsOccupied(fixture.Snapshot.VisualModel, visual.TargetAnchorId!));
        }
        else
        {
            Assert.False(fixture.Snapshot.SemanticModel.TryGetElement(visual.SemanticElementId, out _));
            Assert.DoesNotContain(fixture.Snapshot.SemanticModel.Relationships, r => r.SourceId == visual.SemanticElementId || r.TargetId == visual.SemanticElementId);
        }
        var deleted = fixture.Snapshot;
        await fixture.UndoAsync();
        Assert.Equal(before.SemanticModel.Elements.AsEnumerable(), fixture.Snapshot.SemanticModel.Elements);
        Assert.Equal(before.SemanticModel.Relationships.AsEnumerable(), fixture.Snapshot.SemanticModel.Relationships);
        AssertDeletionGeometry(before, fixture.Snapshot);
        await fixture.RedoAsync();
        Assert.Equal(deleted.SemanticModel.Elements.AsEnumerable(), fixture.Snapshot.SemanticModel.Elements);
        Assert.Equal(deleted.SemanticModel.Relationships.AsEnumerable(), fixture.Snapshot.SemanticModel.Relationships);
        AssertDeletionGeometry(deleted, fixture.Snapshot);
        Assert.True(NativeDocumentSerializer.Import(NativeDocumentSerializer.Export(fixture.Snapshot).AsMemory()).Succeeded);
    }

    private static void AssertDeletionGeometry(Inceptus.DiagramEngine.Contracts.Documents.DocumentSnapshot expected,
        Inceptus.DiagramEngine.Contracts.Documents.DocumentSnapshot actual)
    {
        Assert.Equal(expected.VisualModel.VisualStates.AsEnumerable(), actual.VisualModel.VisualStates);
        Assert.Equal(expected.VisualModel.RoutingScopes!.Value.Select(scope => scope.ScopeId), actual.VisualModel.RoutingScopes!.Value.Select(scope => scope.ScopeId));
        foreach (var scope in expected.VisualModel.RoutingScopes.Value)
        {
            var restored = actual.VisualModel.RoutingScopes.Value.Single(item => item.ScopeId == scope.ScopeId);
            Assert.Equal(scope.Geometry, restored.Geometry);
            // Deletion History restores route records by identity. Collection insertion
            // order is not route identity and is canonicalized by native serialization.
            Assert.Equal(scope.Connectors.OrderBy(route => route.VisualStateId.Value, StringComparer.Ordinal),
                restored.Connectors.OrderBy(route => route.VisualStateId.Value, StringComparer.Ordinal));
        }
        Assert.Equal(expected.VisualModel.DocumentRoutingStates.AsEnumerable(), actual.VisualModel.DocumentRoutingStates);
    }
}
