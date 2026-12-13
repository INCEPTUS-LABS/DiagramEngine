using System.Collections.Immutable;
using Inceptus.DiagramEngine.Bpmn.Commands;
using Inceptus.DiagramEngine.Bpmn.Semantics;
using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Contracts.Documents;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Properties;
using Inceptus.DiagramEngine.Contracts.Routing;
using Inceptus.DiagramEngine.Demo.Demo;

namespace Inceptus.DiagramEngine.UnitTests.Canvas2D;

public sealed partial class PublicBpmnSessionRegressionTests
{
    [Theory]
    [InlineData(ConnectorRoutingType.Automatic, ConnectorRoutingType.Manual)]
    [InlineData(ConnectorRoutingType.Automatic, ConnectorRoutingType.Straight)]
    [InlineData(ConnectorRoutingType.Manual, ConnectorRoutingType.Automatic)]
    [InlineData(ConnectorRoutingType.Manual, ConnectorRoutingType.Straight)]
    [InlineData(ConnectorRoutingType.Straight, ConnectorRoutingType.Manual)]
    [InlineData(ConnectorRoutingType.Straight, ConnectorRoutingType.Automatic)]
    public async Task ConnectorPropertyPatchCommitsNameAndRouteWithOneRevisionAndHistoryEntry(
        ConnectorRoutingType initial, ConnectorRoutingType target)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(await Inceptus.DiagramEngine.Tests.Support.NativeBpmnTestPipeline.FreshDemoSnapshotAsync());
        var id = BpmnDemoPipeline.SixthSequenceFlowVisualId;
        if (ConnectorPropertiesRoute(fixture.Snapshot).RoutingType != initial)
            Assert.True((await fixture.ExecuteAsync(new SetConnectorRoutingTypeCommand(fixture.Guard.DocumentId,
                fixture.Guard.Revision, id, initial))).Commit.HasValue);
        if (initial == ConnectorRoutingType.Manual)
        {
            var path = ConnectorPropertiesRoute(fixture.Snapshot).Path;
            Assert.True((await fixture.ExecuteAsync(new UpdateConnectionRouteCommand(fixture.Guard.DocumentId,
                fixture.Guard.Revision, id, [path[0], new PointD(470, 180), new PointD(490, 220), path[^1]]))).Commit.HasValue);
        }
        var sheet = await fixture.InspectAsync(fixture.Target(id));
        Assert.Empty(sheet.AllowedTypes);
        Assert.Contains(sheet.SupportedPatchGroups, group => group.FieldIds.Contains("name") && group.FieldIds.Contains("visual:routing"));
        var before = fixture.Snapshot;
        var history = fixture.Session.CaptureState().History;
        await using var observer = fixture.Session.WatchAsync(new()).GetAsyncEnumerator();
        Assert.True(await observer.MoveNextAsync());
        Assert.Equal(DiagramNotificationKind.Initial, observer.Current.Kind);
        var events = CollectCommitsAsync(observer);
        var applied = await fixture.Session.Editing.ApplyAsync(new EditIntent.ApplyProperties(sheet.Edit!,
            new(ImmutableDictionary<string, PropertyValue>.Empty.Add("name", PropertyValue.FromText("Approved path"))
                .Add("visual:routing", PropertyValue.FromText(target.ToString())))), new EditGuard.Document(sheet.Guard));
        fixture.Session.Properties.Release(sheet.Edit!);
        Assert.True(applied.Commit.HasValue, string.Join(";", applied.Diagnostics));
        await fixture.IdleAsync();
        var committed = fixture.Snapshot;
        Assert.Equal(before.Revision.Increment(), committed.Revision);
        Assert.Equal(history.EntryCount + 1, fixture.Session.CaptureState().History.EntryCount);
        Assert.Equal(target, ConnectorPropertiesRoute(committed).RoutingType);
        Assert.Equal("Approved path", committed.SemanticModel.Relationships.Single(
            relationship => relationship.Id == fixture.Target(id).OwnerId).Properties[BpmnSemanticProperties.Name].TextValue);
        AssertConnectorPropertiesIdentities(before, committed);
        await fixture.UndoAsync();
        var undone = fixture.Snapshot;
        Assert.Equal(committed.Revision.Increment(), undone.Revision);
        Assert.Equal(before.SemanticModel.Relationships.AsEnumerable(), undone.SemanticModel.Relationships);
        Assert.Equal(initial, ConnectorPropertiesRoute(undone).RoutingType);
        Assert.Equal(ConnectorPropertiesRoute(before).Path.AsEnumerable(), ConnectorPropertiesRoute(undone).Path);
        if (initial == ConnectorRoutingType.Manual) Assert.Equal(ConnectorPropertiesRoute(before), ConnectorPropertiesRoute(undone));
        Assert.Equal(history.EntryCount + 1, fixture.Session.CaptureState().History.EntryCount);
        AssertConnectorPropertiesIdentities(before, undone);
        await fixture.RedoAsync();
        var redone = fixture.Snapshot;
        Assert.Equal(undone.Revision.Increment(), redone.Revision);
        Assert.Equal(committed.SemanticModel.Relationships.AsEnumerable(), redone.SemanticModel.Relationships);
        Assert.Equal(ConnectorPropertiesRoute(committed), ConnectorPropertiesRoute(redone));
        AssertConnectorPropertiesIdentities(before, redone);
        await fixture.Session.DisposeAsync();
        var commits = await events.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(new[] { committed.Revision, undone.Revision, redone.Revision }, commits.Select(e => e.Commit.Value.AfterRevision));
    }

    [Theory]
    [InlineData("name")]
    [InlineData("routing")]
    [InlineData("unchanged")]
    [InlineData("invalid-routing")]
    [InlineData("stale")]
    public async Task ConnectorPropertySingleNoOpAndRejectedPatchRetainNativeSemantics(string edit)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(await Inceptus.DiagramEngine.Tests.Support.NativeBpmnTestPipeline.FreshDemoSnapshotAsync());
        var id = BpmnDemoPipeline.SixthSequenceFlowVisualId;
        var target = fixture.Target(id);
        var sheet = await fixture.InspectAsync(target);
        var fields = ImmutableDictionary<string, PropertyValue>.Empty;
        if (edit is "name" or "invalid-routing" or "stale") fields = fields.Add("name", PropertyValue.FromText("Approved path"));
        if (edit is "routing" or "stale") fields = fields.Add("visual:routing", PropertyValue.FromText("Manual"));
        if (edit == "invalid-routing") fields = fields.Add("visual:routing", PropertyValue.FromText("unsupported"));
        if (edit == "stale")
            Assert.True((await fixture.ExecuteAsync(new UpdateBpmnSequenceFlowNameCommand(fixture.Guard.DocumentId,
                fixture.Guard.Revision, target.OwnerId, "External edit"))).Commit.HasValue);
        var before = fixture.Snapshot;
        var history = fixture.Session.CaptureState().History;
        var result = await fixture.Session.Editing.ApplyAsync(new EditIntent.ApplyProperties(sheet.Edit!, new(fields)), new EditGuard.Document(sheet.Guard));
        fixture.Session.Properties.Release(sheet.Edit!);
        if (result.Commit.HasValue) await fixture.IdleAsync();
        var commits = edit is "name" or "routing";
        Assert.Equal(edit switch
        {
            "unchanged" => OperationStatus.NoChange,
            "invalid-routing" => OperationStatus.Rejected,
            "stale" => OperationStatus.Stale,
            _ => OperationStatus.Succeeded
        }, result.Status);
        Assert.Equal(commits, result.Commit.HasValue);
        Assert.Equal(history.EntryCount + (commits ? 1 : 0), fixture.Session.CaptureState().History.EntryCount);
        if (!commits) Assert.Same(before, fixture.Snapshot);
        else
        {
            Assert.Equal(before.Revision.Increment(), fixture.Snapshot.Revision);
            if (edit == "name") Assert.Equal(ConnectorPropertiesRoute(before), ConnectorPropertiesRoute(fixture.Snapshot));
            else Assert.Equal(before.SemanticModel.Relationships.AsEnumerable(), fixture.Snapshot.SemanticModel.Relationships);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ConnectorCompoundRejectsEitherInvalidChildAtomically(bool invalidName)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(await Inceptus.DiagramEngine.Tests.Support.NativeBpmnTestPipeline.FreshDemoSnapshotAsync());
        var before = fixture.Snapshot;
        var history = fixture.Session.CaptureState().History;
        var id = BpmnDemoPipeline.SixthSequenceFlowVisualId;
        var owner = fixture.Target(id).OwnerId;
        var result = await fixture.ExecuteAsync(new CompoundDocumentCommand(before.DocumentId, before.Revision,
        [
            new UpdateBpmnSequenceFlowNameCommand(before.DocumentId, before.Revision, invalidName ? BpmnDemoPipeline.TaskId : owner, "Approved path"),
            new SetConnectorRoutingTypeCommand(before.DocumentId, before.Revision, invalidName ? id : BpmnDemoPipeline.TaskVisualId, ConnectorRoutingType.Manual)
        ]));
        Assert.False(result.Commit.HasValue);
        Assert.NotEmpty(result.Diagnostics);
        Assert.Same(before, fixture.Snapshot);
        Assert.Equal(history, fixture.Session.CaptureState().History);
        Assert.True((await fixture.ExecuteAsync(new UpdateBpmnSequenceFlowNameCommand(before.DocumentId, before.Revision, owner, "Still usable"))).Commit.HasValue);
    }

    private static async Task<List<DiagramNotification>> CollectCommitsAsync(IAsyncEnumerator<DiagramNotification> observer)
    {
        var result = new List<DiagramNotification>();
        while (await observer.MoveNextAsync())
        {
            Assert.NotEqual(DiagramNotificationKind.ObservationOverflow, observer.Current.Kind);
            if (observer.Current.Kind == DiagramNotificationKind.DocumentCommitted) result.Add(observer.Current);
        }
        return result;
    }

    private static ConnectorRoutingRecord ConnectorPropertiesRoute(DocumentSnapshot snapshot) =>
        snapshot.VisualModel.RoutingScopes!.Value.SelectMany(scope => scope.Connectors).Single(route => route.VisualStateId == BpmnDemoPipeline.SixthSequenceFlowVisualId);

    private static void AssertConnectorPropertiesIdentities(DocumentSnapshot before, DocumentSnapshot after)
    {
        var id = BpmnDemoPipeline.SixthSequenceFlowVisualId;
        Assert.Equal(before.VisualModel.VisualStates.Select(item => item.Id), after.VisualModel.VisualStates.Select(item => item.Id));
        foreach (var (oldVisual, newVisual) in before.VisualModel.VisualStates.Zip(after.VisualModel.VisualStates))
        {
            if (oldVisual.Id != id) Assert.Equal(oldVisual, newVisual);
            Assert.Equal(oldVisual.SemanticElementId, newVisual.SemanticElementId);
            Assert.Equal(oldVisual.SourceAnchorId, newVisual.SourceAnchorId);
            Assert.Equal(oldVisual.TargetAnchorId, newVisual.TargetAnchorId);
            Assert.Equal(oldVisual.ConnectorAnchors.Select(a => (a.Id, a.Role, a.Side, a.Order)), newVisual.ConnectorAnchors.Select(a => (a.Id, a.Role, a.Side, a.Order)));
        }
        Assert.Equal(before.SemanticModel.Elements.AsEnumerable(), after.SemanticModel.Elements);
        foreach (var (oldRelationship, newRelationship) in before.SemanticModel.Relationships.Zip(after.SemanticModel.Relationships))
        {
            Assert.Equal(oldRelationship.Id, newRelationship.Id);
            Assert.Equal(oldRelationship.TypeId, newRelationship.TypeId);
            Assert.Equal(oldRelationship.SourceId, newRelationship.SourceId);
            Assert.Equal(oldRelationship.TargetId, newRelationship.TargetId);
        }
        var oldRoutes = before.VisualModel.RoutingScopes!.Value.SelectMany(scope => scope.Connectors).ToArray();
        var newRoutes = after.VisualModel.RoutingScopes!.Value.SelectMany(scope => scope.Connectors).ToArray();
        Assert.Equal(oldRoutes.Select(r => r.VisualStateId).OrderBy(v => v.Value), newRoutes.Select(r => r.VisualStateId).OrderBy(v => v.Value));
        Assert.Equal(oldRoutes.Where(r => r.VisualStateId != id), newRoutes.Where(r => r.VisualStateId != id));
    }
}
