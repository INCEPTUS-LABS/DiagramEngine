using System.Collections.Immutable;
using Inceptus.DiagramEngine.Bpmn.Commands;
using Inceptus.DiagramEngine.Bpmn.Semantics;
using Inceptus.DiagramEngine.Contracts.Canvas2D;
using Inceptus.DiagramEngine.Contracts.Documents;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Properties;
using Inceptus.DiagramEngine.Contracts.Semantics;
using Inceptus.DiagramEngine.Runtime.Documents;

namespace Inceptus.DiagramEngine.UnitTests.Canvas2D;

public sealed partial class PublicBpmnSessionRegressionTests
{
    [Theory]
    [InlineData("StartEvent", null)]
    [InlineData("EndEvent", null)]
    [InlineData("StartEvent", "")]
    [InlineData("EndEvent", "")]
    [InlineData("StartEvent", "  ")]
    [InlineData("EndEvent", "  ")]
    [InlineData("StartEvent", "Old name")]
    [InlineData("EndEvent", "Old name")]
    [InlineData("MessageCatchEvent", null)]
    [InlineData("TimerCatchEvent", null)]
    [InlineData("SignalCatchEvent", null)]
    [InlineData("MessageThrowEvent", null)]
    [InlineData("SignalThrowEvent", null)]
    [InlineData("MessageBoundaryEvent", null)]
    [InlineData("TimerBoundaryEvent", null)]
    [InlineData("SignalBoundaryEvent", null)]
    public async Task EventNamesPropertiesAddEditClearAndRestoreExactOptionalState(string type, string? original)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(EventNameSnapshot(type,
            original is null ? null : PropertyValue.FromText(original)), proportionalText: true);
        var target = fixture.Target(PropertiesUxVisualId);
        var before = fixture.Snapshot;
        var sheet = await fixture.InspectAsync(target);
        Assert.All(sheet.Fields.Where(f => f.Id.StartsWith("visual:", StringComparison.Ordinal)), f => Assert.True(f.ReadOnly));
        Assert.Equal(type is "StartEvent" or "EndEvent", sheet.AllowedTypes.IsEmpty);
        var name = Assert.Single(sheet.Fields.Where(f => !f.Id.StartsWith("visual:", StringComparison.Ordinal)));
        Assert.Equal("name", name.Id);
        Assert.False(name.ReadOnly);
        Assert.Equal(original ?? string.Empty, name.Value!.TextValue);
        fixture.Session.Properties.Release(sheet.Edit!);
        const string savedName = "Order completed after all requested items have been carefully packed";
        Assert.True((await fixture.SetPropertyAsync(target, "name", PropertyValue.FromText(savedName))).Commit.HasValue);
        Assert.Equal(1, fixture.Session.CaptureState().History.EntryCount);
        Assert.Equal(savedName, EventName(fixture.Snapshot));
        Assert.Equal(before.VisualModel.VisualStates.AsEnumerable(), fixture.Snapshot.VisualModel.VisualStates);
        Assert.Equal(before.SemanticModel.Elements.Single(e => e.Id == PropertiesUxElementId).Properties.Where(p => p.Key != BpmnSemanticProperties.Name),
            fixture.Snapshot.SemanticModel.Elements.Single(e => e.Id == PropertiesUxElementId).Properties.Where(p => p.Key != BpmnSemanticProperties.Name));
        var body = fixture.Scene.Items.Single(i => i.Origin.VisualStateId == PropertiesUxVisualId && i.Layer == Canvas2DSceneLayer.Content);
        var labels = fixture.Scene.Items.Where(i => i.Origin.VisualStateId == PropertiesUxVisualId && i.Geometry.Kind == Canvas2DSceneGeometryKind.Text).ToArray();
        Assert.True(labels.Length > 1);
        Assert.All(labels, label => Assert.True(label.Bounds.Top >= body.Bounds.Bottom));
        await fixture.UndoAsync();
        Assert.Equal(original, EventName(fixture.Snapshot));
        await fixture.RedoAsync();
        Assert.Equal(savedName, EventName(fixture.Snapshot));
        var bytes = NativeDocumentSerializer.Export(fixture.Snapshot);
        var imported = NativeDocumentSerializer.Import(bytes.AsMemory());
        Assert.True(imported.Succeeded);
        Assert.Equal(savedName, EventName(imported.Document!.CaptureSnapshot()));
        Assert.Equal(bytes.ToArray(), NativeDocumentSerializer.Export(imported.Document).ToArray());
        Assert.True((await fixture.SetPropertyAsync(target, "name", PropertyValue.FromText(original is null ? "   " : string.Empty))).Commit.HasValue);
        Assert.Null(EventName(fixture.Snapshot));
        Assert.DoesNotContain(fixture.Scene.Items, i => i.Origin.VisualStateId == PropertiesUxVisualId && i.Geometry.Kind == Canvas2DSceneGeometryKind.Text);
        Assert.Equal(2, fixture.Session.CaptureState().History.EntryCount);
        await fixture.UndoAsync();
        Assert.Equal(savedName, EventName(fixture.Snapshot));
    }

    [Theory]
    [InlineData("StartEvent", true)]
    [InlineData("EndEvent", true)]
    [InlineData("StartEvent", false)]
    [InlineData("EndEvent", false)]
    public async Task EventNamesCancelAndUnchangedApplyDoNotCreateName(string type, bool cancel)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(EventNameSnapshot(type, null));
        var before = fixture.Snapshot;
        var sheet = await fixture.InspectAsync(fixture.Target(PropertiesUxVisualId));
        if (!cancel) Assert.Equal(OperationStatus.NoChange, (await fixture.Session.Properties.ApplyAsync(sheet.Edit!,
            new(ImmutableDictionary<string, PropertyValue>.Empty))).Status);
        fixture.Session.Properties.Release(sheet.Edit!);
        Assert.Same(before, fixture.Snapshot);
        Assert.Equal(0, fixture.Session.CaptureState().History.EntryCount);
    }

    [Theory]
    [InlineData("wrong-type")]
    [InlineData("unsupported-gateway")]
    [InlineData("unsupported-task")]
    [InlineData("missing")]
    [InlineData("unchanged")]
    [InlineData("cancelled")]
    [InlineData("stale")]
    public async Task EventNamesInvalidCommandsAreAtomic(string failure)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(EventNameSnapshot(
            failure == "unsupported-gateway" ? "ExclusiveGateway" : failure == "unsupported-task" ? "Task" : "StartEvent",
            failure == "wrong-type" ? PropertyValue.FromBoolean(true) :
                failure is "unsupported-task" or "unsupported-gateway" ? PropertyValue.FromText("Non-event") : null));
        var before = fixture.Snapshot;
        using var cancellation = new CancellationTokenSource();
        if (failure == "cancelled") await cancellation.CancelAsync();
        var command = new UpdateBpmnEventNameCommand(before.DocumentId,
            failure == "stale" ? before.Revision.Increment() : before.Revision,
            failure == "missing" ? new("missing") : PropertiesUxElementId, failure == "unchanged" ? null : "New name");
        Assert.False((await fixture.Session.Commands.ExecuteAsync(command, fixture.Guard, cancellation.Token)).Commit.HasValue);
        Assert.Same(before, fixture.Snapshot);
        Assert.Equal(0, fixture.Session.CaptureState().History.EntryCount);
    }

    private static DocumentSnapshot EventNameSnapshot(string type, PropertyValue? name)
    {
        var snapshot = CreatePropertiesUxSnapshot("BPMN." + type);
        var semantic = snapshot.SemanticModel;
        return new(new SemanticModelSnapshot(snapshot.DocumentId, snapshot.Revision,
            semantic.Elements.Select(e => e.Id == PropertiesUxElementId ? new SemanticElementSnapshot(e.Id, e.TypeId,
                e.Properties.Where(p => p.Key != BpmnSemanticProperties.Name).Concat(name is null ? [] :
                    new[] { KeyValuePair.Create(BpmnSemanticProperties.Name, name) }), e.AttachedToElementId, e.ContainmentKind) : e),
            semantic.Relationships, semantic.NestedScopes, semantic.ScopeMemberships, semantic.ModelProfiles, semantic.ProfileAssignments),
            snapshot.VisualModel, snapshot.Metadata, snapshot.Publication);
    }
}
