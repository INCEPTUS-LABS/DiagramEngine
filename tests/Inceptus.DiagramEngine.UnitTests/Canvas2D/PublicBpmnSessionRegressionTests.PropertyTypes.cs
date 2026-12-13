using System.Collections.Immutable;
using Inceptus.DiagramEngine.Bpmn;
using Inceptus.DiagramEngine.Bpmn.Semantics;
using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Properties;

namespace Inceptus.DiagramEngine.UnitTests.Canvas2D;

public sealed partial class PublicBpmnSessionRegressionTests
{
    [Theory]
    [InlineData("BPMN.MessageCatchEvent")]
    [InlineData("BPMN.MessageThrowEvent")]
    [InlineData("BPMN.MessageBoundaryEvent")]
    [InlineData("BPMN.Task")]
    [InlineData("BPMN.ExclusiveGateway")]
    public async Task PropertyTypeOptionsAndEditabilityFollowNativeSchema(string originalType)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(CreatePropertiesUxSnapshot(originalType));
        var sheet = await fixture.InspectAsync(fixture.Target(PropertiesUxVisualId));
        Assert.Equal(BpmnElementTypeSwitching.GetSwitchableTypes(new(originalType)), sheet.AllowedTypes);
        Assert.Contains(new SemanticTypeId(originalType), sheet.AllowedTypes);
        Assert.NotEmpty(sheet.Fields.Where(field => !field.ReadOnly));
        if (BpmnSemanticTypes.IsEvent(new(originalType)))
        {
            Assert.All(sheet.Fields.Where(field => field.Id.StartsWith("visual:", StringComparison.Ordinal)), field => Assert.True(field.ReadOnly));
            Assert.Equal("name", Assert.Single(sheet.Fields.Where(field => !field.Id.StartsWith("visual:", StringComparison.Ordinal))).Id);
            var before = fixture.Snapshot;
            Assert.Equal(OperationStatus.Rejected, (await fixture.Session.Editing.ApplyAsync(new EditIntent.ApplyProperties(sheet.Edit!,
                new(ImmutableDictionary<string, PropertyValue>.Empty.Add("visual:width", PropertyValue.FromNumber(200)))),
                new EditGuard.Document(sheet.Guard))).Status);
            Assert.Same(before, fixture.Snapshot);
        }
        fixture.Session.Properties.Release(sheet.Edit!);
    }

    [Theory]
    [InlineData("BPMN.Task", "BPMN.UserTask")]
    [InlineData("BPMN.MessageCatchEvent", "BPMN.TimerCatchEvent")]
    [InlineData("BPMN.MessageThrowEvent", "BPMN.SignalThrowEvent")]
    [InlineData("BPMN.MessageBoundaryEvent", "BPMN.TimerBoundaryEvent")]
    [InlineData("BPMN.ExclusiveGateway", "BPMN.ParallelGateway")]
    public async Task PropertyTypeCommitRetainsIdentitiesGeometryFieldsAndExactHistory(string originalType, string targetType)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(CreatePropertiesUxSnapshot(originalType));
        var target = fixture.Target(PropertiesUxVisualId);
        var original = await fixture.InspectAsync(target);
        var before = fixture.Snapshot;
        var history = fixture.Session.CaptureState().History;
        var result = await fixture.Session.Editing.ApplyAsync(new EditIntent.ApplyProperties(original.Edit!,
            new(ImmutableDictionary<string, PropertyValue>.Empty, new(targetType))), new EditGuard.Document(original.Guard));
        fixture.Session.Properties.Release(original.Edit!);
        Assert.True(result.Commit.HasValue, string.Join(";", result.Diagnostics));
        await fixture.IdleAsync();
        var after = fixture.Snapshot;
        var refreshed = await fixture.InspectAsync(target);
        Assert.Equal(Assert.IsType<PropertyTarget.Native>(original.Target).Target,
            Assert.IsType<PropertyTarget.Native>(refreshed.Target).Target);
        Assert.Equal(ReadBounds(original), ReadBounds(refreshed));
        Assert.Equal(original.Guard.Revision.Increment(), refreshed.Guard.Revision);
        Assert.Equal(BpmnPluginRegistration.N100.PropertiesSchemas.Single(schema => schema.SemanticTypeId.Value == targetType)
            .Fields.Where(field => !BpmnSemanticTypes.IsEvent(new(targetType)) || field.FieldId.Value == "name").Select(field => field.FieldId.Value),
            refreshed.Fields.Where(field => !field.Id.StartsWith("visual:", StringComparison.Ordinal)).Select(field => field.Id));
        Assert.Equal(before.VisualModel.VisualStates.AsEnumerable(), after.VisualModel.VisualStates);
        var prior = before.SemanticModel.Elements.Single(e => e.Id == PropertiesUxElementId);
        var changed = after.SemanticModel.Elements.Single(e => e.Id == PropertiesUxElementId);
        Assert.Equal(new SemanticTypeId(targetType), changed.TypeId);
        Assert.Equal(prior.Properties, changed.Properties);
        Assert.Equal(prior.AttachedToElementId, changed.AttachedToElementId);
        Assert.Equal(before.SemanticModel.GetScope(prior.Id), after.SemanticModel.GetScope(changed.Id));
        Assert.Equal(history.EntryCount + 1, fixture.Session.CaptureState().History.EntryCount);
        fixture.Session.Properties.Release(refreshed.Edit!);
        await fixture.UndoAsync();
        Assert.Equal(prior, fixture.Snapshot.SemanticModel.Elements.Single(e => e.Id == prior.Id));
        await fixture.RedoAsync();
        Assert.Equal(changed, fixture.Snapshot.SemanticModel.Elements.Single(e => e.Id == changed.Id));
        A23PresentationEqual(after, fixture.Snapshot);
    }

    [Theory]
    [InlineData("incompatible")]
    [InlineData("unknown")]
    [InlineData("conflicting-data")]
    [InlineData("stale")]
    public async Task InvalidOrStalePropertyTypePatchIsAtomic(string scenario)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(CreatePropertiesUxSnapshot("BPMN.Task"));
        var sheet = await fixture.InspectAsync(fixture.Target(PropertiesUxVisualId));
        var type = scenario switch { "incompatible" => BpmnSemanticTypes.SubProcess, "unknown" => new("unknown:type"), _ => BpmnSemanticTypes.UserTask };
        var fields = ImmutableDictionary<string, PropertyValue>.Empty;
        if (scenario == "conflicting-data") fields = fields.Add("name", PropertyValue.FromText("Another edit"));
        if (scenario == "stale")
            Assert.True((await fixture.ExecuteAsync(new UpdateSemanticElementNameCommand(fixture.Guard.DocumentId,
                fixture.Guard.Revision, PropertiesUxElementId, BpmnSemanticProperties.Name, "External edit"))).Commit.HasValue);
        var before = fixture.Snapshot;
        var history = fixture.Session.CaptureState().History;
        var result = await fixture.Session.Editing.ApplyAsync(new EditIntent.ApplyProperties(sheet.Edit!, new(fields, type)), new EditGuard.Document(sheet.Guard));
        fixture.Session.Properties.Release(sheet.Edit!);
        Assert.Equal(scenario == "stale" ? OperationStatus.Stale : OperationStatus.Rejected, result.Status);
        Assert.Same(before, fixture.Snapshot);
        Assert.Equal(history, fixture.Session.CaptureState().History);
    }

    [Theory]
    [InlineData("BPMN.StartEvent")]
    [InlineData("BPMN.EndEvent")]
    [InlineData("BPMN.SubProcess")]
    public async Task StandalonePropertyTypesExposeNoAlternatives(string type)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(CreatePropertiesUxSnapshot(type));
        var sheet = await fixture.InspectAsync(fixture.Target(PropertiesUxVisualId));
        Assert.Empty(sheet.AllowedTypes);
        var before = fixture.Snapshot;
        var attempted = await fixture.Session.Editing.ApplyAsync(new EditIntent.ApplyProperties(sheet.Edit!,
            new(ImmutableDictionary<string, PropertyValue>.Empty, BpmnSemanticTypes.Task)), new EditGuard.Document(sheet.Guard));
        Assert.Equal(OperationStatus.Rejected, attempted.Status);
        Assert.Same(before, fixture.Snapshot);
        fixture.Session.Properties.Release(sheet.Edit!);
    }
}
