using Inceptus.DiagramEngine.Bpmn.Commands;
using Inceptus.DiagramEngine.Bpmn.Semantics;
using Inceptus.DiagramEngine.Contracts.Documents;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Properties;
using Inceptus.DiagramEngine.Contracts.Semantics;

namespace Inceptus.DiagramEngine.UnitTests.Canvas2D;

public sealed partial class PublicBpmnSessionRegressionTests
{
    [Fact]
    public async Task SmartCreateDescriptionStartsEmptyAndCanBeEditedWithoutCopyingSourceDescription()
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A24Snapshot());
        const string original = "Existing source instructions.";
        Assert.True((await fixture.ExecuteAsync(new UpdateBpmnElementDescriptionCommand(fixture.Guard.DocumentId,
            fixture.Guard.Revision, new("source"), original))).Commit.HasValue);
        await fixture.SelectAsync(new Inceptus.DiagramEngine.Contracts.Primitives.VisualStateId("v-source"));
        var before = fixture.Snapshot;
        Assert.True((await fixture.InvokeAsync("bpmn:smart-next", selected: true, variant: "bpmn:toolbox:task")).Commit.HasValue);
        var created = fixture.Snapshot;
        var selected = Assert.Single(fixture.SelectionIds);
        var target = fixture.Target(selected);
        var element = created.SemanticModel.Elements.Single(e => e.Id == target.OwnerId);
        Assert.False(element.Properties.ContainsKey(BpmnSemanticProperties.Description));
        Assert.Equal(before.SemanticModel.Elements.Single(), created.SemanticModel.Elements.Single(e => e.Id.Value == "source"));
        Assert.Equal(2, fixture.Session.CaptureState().History.EntryCount);
        var sheet = await fixture.InspectAsync(target);
        var field = sheet.Fields.Single(f => f.Id == "description");
        Assert.False(field.ReadOnly);
        Assert.Equal(string.Empty, field.Value!.TextValue);
        fixture.Session.Properties.Release(sheet.Edit!);
        const string description = "New task instructions.\nSecond line.";
        Assert.True((await fixture.SetPropertyAsync(target, "description", PropertyValue.FromText(description))).Commit.HasValue);
        Assert.Equal(description, fixture.Snapshot.SemanticModel.Elements.Single(e => e.Id == target.OwnerId).Properties[BpmnSemanticProperties.Description].TextValue);
        Assert.Equal(3, fixture.Session.CaptureState().History.EntryCount);
        await fixture.UndoAsync();
        Assert.Equal(created.SemanticModel.Elements.AsEnumerable(), fixture.Snapshot.SemanticModel.Elements);
        await fixture.RedoAsync();
        Assert.Equal(description, fixture.Snapshot.SemanticModel.Elements.Single(e => e.Id == target.OwnerId).Properties[BpmnSemanticProperties.Description].TextValue);
        Assert.Equal(original, fixture.Snapshot.SemanticModel.Elements.Single(e => e.Id.Value == "source").Properties[BpmnSemanticProperties.Description].TextValue);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DescriptionCancelOrEmptyPatchDoesNotCreateMissingProperty(bool cancel)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(DescriptionPropertiesSnapshot("BPMN.Task", null));
        var before = fixture.Snapshot;
        var sheet = await fixture.InspectAsync(fixture.Target(PropertiesUxVisualId));
        if (!cancel) Assert.Equal(OperationStatus.NoChange, (await fixture.Session.Properties.ApplyAsync(sheet.Edit!,
            new(System.Collections.Immutable.ImmutableDictionary<string, PropertyValue>.Empty))).Status);
        fixture.Session.Properties.Release(sheet.Edit!);
        Assert.Same(before, fixture.Snapshot);
        Assert.Equal(0, fixture.Session.CaptureState().History.EntryCount);
    }

    [Theory]
    [InlineData("BPMN.Task", null)]
    [InlineData("BPMN.UserTask", null)]
    [InlineData("BPMN.ManualTask", null)]
    [InlineData("BPMN.ServiceTask", null)]
    [InlineData("BPMN.SendTask", null)]
    [InlineData("BPMN.ReceiveTask", null)]
    [InlineData("BPMN.SubProcess", null)]
    [InlineData("BPMN.ExclusiveGateway", null)]
    [InlineData("BPMN.ParallelGateway", null)]
    [InlineData("BPMN.InclusiveGateway", null)]
    [InlineData("BPMN.EventBasedGateway", null)]
    [InlineData("BPMN.Task", "")]
    [InlineData("BPMN.Task", "Original\nDescription")]
    public async Task DescriptionFirstApplyClearAndExactUndoRedoPreserveOtherNativeState(string type, string? original)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(DescriptionPropertiesSnapshot(type,
            original is null ? null : PropertyValue.FromText(original)));
        var target = fixture.Target(PropertiesUxVisualId);
        var sheet = await fixture.InspectAsync(target);
        var field = Assert.Single(sheet.Fields, field => field.Id == "description");
        Assert.False(field.ReadOnly);
        Assert.Equal(original ?? string.Empty, field.Value!.TextValue);
        fixture.Session.Properties.Release(sheet.Edit!);
        var before = fixture.Snapshot;
        const string description = "  Pack carefully.\nInclude invoice.\nZażółć — 東京  ";
        Assert.True((await fixture.SetPropertyAsync(target, "description", PropertyValue.FromText(description))).Commit.HasValue);
        Assert.Equal(before.Revision.Increment(), fixture.Guard.Revision);
        Assert.Equal(1, fixture.Session.CaptureState().History.EntryCount);
        AssertDescription(description);
        var reopened = await fixture.InspectAsync(target);
        Assert.Equal(description, reopened.Fields.Single(field => field.Id == "description").Value!.TextValue);
        fixture.Session.Properties.Release(reopened.Edit!);
        await fixture.UndoAsync(); AssertDescription(original);
        await fixture.RedoAsync(); AssertDescription(description);
        Assert.True((await fixture.SetPropertyAsync(target, "description", PropertyValue.FromText(string.Empty))).Commit.HasValue);
        AssertDescription(string.Empty);
        Assert.Equal(2, fixture.Session.CaptureState().History.EntryCount);
        await fixture.UndoAsync(); AssertDescription(description);

        void AssertDescription(string? expected)
        {
            var saved = fixture.Snapshot;
            var element = saved.SemanticModel.Elements.Single(e => e.Id == PropertiesUxElementId);
            Assert.Equal(expected is not null, element.Properties.TryGetValue(BpmnSemanticProperties.Description, out var value));
            Assert.Equal(expected, value?.TextValue);
            var initial = before.SemanticModel.Elements.Single(e => e.Id == PropertiesUxElementId);
            Assert.Equal(initial.TypeId, element.TypeId);
            Assert.Equal(initial.AttachedToElementId, element.AttachedToElementId);
            Assert.Equal(initial.ContainmentKind, element.ContainmentKind);
            Assert.Equal(initial.Properties.Where(p => p.Key != BpmnSemanticProperties.Description),
                element.Properties.Where(p => p.Key != BpmnSemanticProperties.Description));
            Assert.Equal(before.VisualModel.VisualStates.AsEnumerable(), saved.VisualModel.VisualStates);
            Assert.Equal(before.SemanticModel.ScopeMemberships, saved.SemanticModel.ScopeMemberships);
        }
    }

    [Theory]
    [InlineData("wrong-value-kind")]
    [InlineData("event")]
    [InlineData("missing")]
    [InlineData("stale")]
    [InlineData("unchanged")]
    [InlineData("cancelled")]
    public async Task PropertiesDescriptionInvalidCommandIsAtomic(string failure)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(DescriptionPropertiesSnapshot(
            failure == "event" ? "BPMN.StartEvent" : "BPMN.Task",
            failure == "wrong-value-kind" ? PropertyValue.FromBoolean(true) : null));
        var before = fixture.Snapshot;
        if (failure == "wrong-value-kind")
        {
            var sheet = await fixture.InspectAsync(fixture.Target(PropertiesUxVisualId));
            Assert.True(sheet.Fields.Single(field => field.Id == "description").ReadOnly);
            if (sheet.Edit is { } edit) fixture.Session.Properties.Release(edit);
        }
        using var cancellation = new CancellationTokenSource();
        if (failure == "cancelled") await cancellation.CancelAsync();
        var command = new UpdateBpmnElementDescriptionCommand(before.DocumentId,
            failure == "stale" ? before.Revision.Increment() : before.Revision,
            failure == "missing" ? new("description:missing") : PropertiesUxElementId,
            failure == "unchanged" ? null : "New description");
        Assert.False((await fixture.Session.Commands.ExecuteAsync(command, fixture.Guard, cancellation.Token)).Commit.HasValue);
        Assert.Same(before, fixture.Snapshot);
        Assert.Equal(0, fixture.Session.CaptureState().History.EntryCount);
    }
    private static DocumentSnapshot DescriptionPropertiesSnapshot(string type, PropertyValue? description)
    {
        var snapshot = CreatePropertiesUxSnapshot(type);
        var semantic = snapshot.SemanticModel;
        return new DocumentSnapshot(new SemanticModelSnapshot(snapshot.DocumentId, snapshot.Revision,
            semantic.Elements.Select(element => element.Id == PropertiesUxElementId
                ? new SemanticElementSnapshot(element.Id, element.TypeId,
                    element.Properties.Where(item => item.Key != BpmnSemanticProperties.Description).Concat(
                        description is null ? [] : [KeyValuePair.Create(BpmnSemanticProperties.Description, description)]),
                    element.AttachedToElementId, element.ContainmentKind) : element),
            semantic.Relationships, semantic.NestedScopes, semantic.ScopeMemberships,
            semantic.ModelProfiles, semantic.ProfileAssignments), snapshot.VisualModel, snapshot.Metadata, snapshot.Publication);
    }
}
