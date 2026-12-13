using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Canvas2D.EditingSession;
using Inceptus.DiagramEngine.Bpmn.Semantics;
using Inceptus.DiagramEngine.Bpmn;
using Inceptus.DiagramEngine.Contracts.Canvas2D;
using Inceptus.DiagramEngine.Contracts.Documents;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Inceptus.DiagramEngine.Contracts.Toolbox;
using Inceptus.DiagramEngine.Contracts.Properties;
using Inceptus.DiagramEngine.Contracts.Semantics;
using Inceptus.DiagramEngine.Runtime.Documents;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Inceptus.DiagramEngine.UnitTests.Canvas2D;

public sealed partial class PublicBpmnSessionRegressionTests
{
    [Theory]
    [InlineData("StartEvent")]
    [InlineData("EndEvent")]
    [InlineData("MessageCatchEvent")]
    [InlineData("TimerCatchEvent")]
    [InlineData("SignalCatchEvent")]
    [InlineData("MessageThrowEvent")]
    [InlineData("SignalThrowEvent")]
    [InlineData("MessageBoundaryEvent")]
    [InlineData("TimerBoundaryEvent")]
    [InlineData("SignalBoundaryEvent")]
    public async Task EventDataFieldsEveryToolboxEventIsCreatedUnnamedAndCanBeUndone(string type)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(EventDataSnapshot(type));
        var before = fixture.Snapshot;
        var catalog = new ToolboxCatalog(BpmnPluginRegistration.N91.ToolboxContributions);
        var item = Assert.Single(catalog.Items, item => item.ElementTypeId.Value == "BPMN." + type);
        var registration = Assert.Single(BpmnPluginRegistration.N91.ToolboxPlacementRegistrations,
            registration => registration.ToolboxItemId == item.ItemId);
        var target = new ToolboxPlacementTarget(new("p15:owner"), BpmnSemanticTypes.Task,
            new("p15:owner-visual"), new("event-creation:owner"), new RectD(350d, 100d, 150d, 100d));
        var point = new PointD(500d, 150d);
        var preview = registration.PreviewProvider!.Evaluate(new ToolboxPlacementPreviewRequest(
            item.ItemId, before, point, visibleTargets: [target]));
        Assert.True(preview.IsAllowed);
        Assert.Null(preview.Label);
        var identities = new Stage3PolicyIdentities();
        var request = new ToolboxPlacementRequest(item.ItemId, before, before.Revision, point,
            identities, visibleTargets: [target]);
        var candidate = registration.CandidateProvider?.ResolveCandidate(request);
        var result = registration.CommandFactory.CreatePlan(new ToolboxPlacementRequest(item.ItemId, before,
            before.Revision, point, identities, visibleTargets: [target], candidate: candidate));
        Assert.True(result.Succeeded);
        Assert.True((await fixture.ExecuteAsync(result.Plan!.Command)).Commit.HasValue);
        await fixture.IdleAsync();
        var created = Assert.Single(fixture.Snapshot.SemanticModel.Elements.Where(element =>
            !before.SemanticModel.Elements.Any(old => old.Id == element.Id)));
        Assert.Equal(item.ElementTypeId, created.TypeId);
        Assert.True(!created.Properties.TryGetValue(BpmnSemanticProperties.Name, out var name) ||
            string.IsNullOrEmpty(name.TextValue));
        Assert.Equal("Original name", EventName(fixture.Snapshot));
        var visual = Assert.Single(fixture.Snapshot.VisualModel.VisualStates, state => state.SemanticElementId == created.Id);
        Assert.DoesNotContain(fixture.State.CurrentScene!.Items, item =>
            item.Origin.VisualStateId == visual.Id && item.Geometry.Kind == Canvas2DSceneGeometryKind.Text);
        await fixture.SelectAsync(visual.Id);
        var createdSheet = await fixture.InspectAsync(fixture.Target(visual.Id));
        Assert.Equal(string.Empty, Assert.Single(createdSheet.Fields.Where(field => !field.Id.StartsWith("visual:", StringComparison.Ordinal))).Value!.TextValue);
        fixture.Session.Properties.Release(createdSheet.Edit!);
        await fixture.UndoAsync();
        await fixture.IdleAsync();
        Assert.DoesNotContain(fixture.Snapshot.SemanticModel.Elements, element => element.Id == created.Id);
        await fixture.RedoAsync();
        await fixture.IdleAsync();
        Assert.Contains(fixture.Snapshot.SemanticModel.Elements, element => element == created);
    }

    [Theory]
    [InlineData("MessageCatchEvent")]
    [InlineData("TimerCatchEvent")]
    [InlineData("SignalCatchEvent")]
    [InlineData("MessageThrowEvent")]
    [InlineData("SignalThrowEvent")]
    [InlineData("MessageBoundaryEvent")]
    [InlineData("TimerBoundaryEvent")]
    [InlineData("SignalBoundaryEvent")]
    public async Task EventDataFieldsNameEditingPreservesOtherDataAttachmentAndTypeSwitching(string type)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(EventDataSnapshot(type));
        var before = fixture.Snapshot;
        await fixture.SelectAsync(PropertiesUxVisualId);
        var properties = await fixture.InspectAsync(fixture.Target(PropertiesUxVisualId));
        Assert.NotEmpty(properties.AllowedTypes);
        Assert.All(properties.Fields.Where(field => field.Id.StartsWith("visual:", StringComparison.Ordinal)), field => Assert.True(field.ReadOnly));
        var name = Assert.Single(properties.Fields.Where(field => !field.Id.StartsWith("visual:", StringComparison.Ordinal)));
        Assert.Equal("name", name.Id);
        Assert.False(name.ReadOnly);
        Assert.Equal("Original name", name.Value!.TextValue);
        fixture.Session.Properties.Release(properties.Edit!);
        Assert.True((await fixture.SetPropertyAsync(fixture.Target(PropertiesUxVisualId), "name", PropertyValue.FromText("Renamed event"))).Commit.HasValue);
        await fixture.IdleAsync();
        Assert.Equal("Renamed event", EventName(fixture.Snapshot));
        Assert.Equal(1, fixture.State.HistoryStatus.EntryCount);
        Assert.Equal(before.VisualModel.VisualStates.AsEnumerable(), fixture.Snapshot.VisualModel.VisualStates);
        var oldElement = before.SemanticModel.Elements.Single(e => e.Id == PropertiesUxElementId);
        var renamed = fixture.Snapshot.SemanticModel.Elements.Single(e => e.Id == PropertiesUxElementId);
        Assert.Equal(oldElement.AttachedToElementId, renamed.AttachedToElementId);
        Assert.Equal(oldElement.TypeId, renamed.TypeId);
        Assert.Equal(oldElement.Properties.Where(p => p.Key != BpmnSemanticProperties.Name),
            renamed.Properties.Where(p => p.Key != BpmnSemanticProperties.Name));
        Assert.Contains(fixture.State.CurrentScene!.Items, item =>
            item.Origin.VisualStateId == PropertiesUxVisualId && item.Geometry.Kind == Canvas2DSceneGeometryKind.Text &&
            item.Geometry.Content == "Renamed event");
        await fixture.UndoAsync();
        await fixture.IdleAsync();
        Assert.Equal("Original name", EventName(fixture.Snapshot));
        await fixture.RedoAsync();
        await fixture.IdleAsync();
        Assert.Equal("Renamed event", EventName(fixture.Snapshot));
        var native = NativeDocumentSerializer.Export(fixture.Snapshot);
        var imported = NativeDocumentSerializer.Import(native.AsMemory());
        Assert.True(imported.Succeeded);
        Assert.Equal(native.ToArray(), NativeDocumentSerializer.Export(imported.Document!).ToArray());

        var cancelled = await fixture.InspectAsync(fixture.Target(PropertiesUxVisualId));
        fixture.Session.Properties.Release(cancelled.Edit!);
        Assert.Equal("Renamed event", EventName(fixture.Snapshot));
        Assert.Equal(1, fixture.Session.CaptureState().History.EntryCount);
        var switchSheet = await fixture.InspectAsync(fixture.Target(PropertiesUxVisualId));
        var targetType = switchSheet.AllowedTypes.First(candidate => candidate != renamed.TypeId);
        Assert.True((await fixture.Session.Editing.ApplyAsync(new EditIntent.ApplyProperties(switchSheet.Edit!,
            new(System.Collections.Immutable.ImmutableDictionary<string, PropertyValue>.Empty, targetType)),
            new EditGuard.Document(switchSheet.Guard))).Commit.HasValue);
        fixture.Session.Properties.Release(switchSheet.Edit!);
        await fixture.IdleAsync();
        var switched = fixture.Snapshot.SemanticModel.Elements.Single(e => e.Id == PropertiesUxElementId);
        Assert.Equal(targetType, switched.TypeId);
        Assert.Equal(renamed.Properties, switched.Properties);
        Assert.Equal(renamed.AttachedToElementId, switched.AttachedToElementId);
        var switchedProperties = await fixture.InspectAsync(fixture.Target(PropertiesUxVisualId));
        Assert.Single(switchedProperties.Fields.Where(field => !field.Id.StartsWith("visual:", StringComparison.Ordinal)));
        fixture.Session.Properties.Release(switchedProperties.Edit!);
    }

    [Theory]
    [InlineData("MessageCatchEvent")]
    [InlineData("TimerCatchEvent")]
    [InlineData("SignalCatchEvent")]
    [InlineData("MessageThrowEvent")]
    [InlineData("SignalThrowEvent")]
    [InlineData("MessageBoundaryEvent")]
    [InlineData("TimerBoundaryEvent")]
    [InlineData("SignalBoundaryEvent")]
    public async Task EventDataFieldsAllEventNamesCanBeCleared(string type)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(EventDataSnapshot(type));
        await fixture.SelectAsync(PropertiesUxVisualId);
        var before = fixture.Snapshot;
        var result = await fixture.SetPropertyAsync(fixture.Target(PropertiesUxVisualId), "name", PropertyValue.FromText("   "));
        Assert.True(result.Commit.HasValue);
        await fixture.IdleAsync();
        Assert.Equal(before.VisualModel.VisualStates.AsEnumerable(), fixture.Snapshot.VisualModel.VisualStates);
        Assert.Null(EventName(fixture.Snapshot));
        Assert.DoesNotContain(fixture.State.CurrentScene!.Items, item =>
            item.Origin.VisualStateId == PropertiesUxVisualId && item.Geometry.Kind == Canvas2DSceneGeometryKind.Text);
        await fixture.UndoAsync();
        await fixture.IdleAsync();
        Assert.Equal("Original name", EventName(fixture.Snapshot));
    }

    private static DocumentSnapshot EventDataSnapshot(string type)
    {
        var snapshot = CreatePropertiesUxSnapshot("BPMN." + type);
        var semantic = snapshot.SemanticModel;
        return new(new SemanticModelSnapshot(snapshot.DocumentId, snapshot.Revision,
            semantic.Elements.Select(e => e.Id == PropertiesUxElementId ? new SemanticElementSnapshot(e.Id, e.TypeId,
                e.Properties.Append(KeyValuePair.Create(BpmnSemanticProperties.TimerDefinition, PropertyValue.FromText("PT5S")))
                    .Append(KeyValuePair.Create(BpmnSemanticProperties.CancelActivity, PropertyValue.FromBoolean(false))),
                e.AttachedToElementId, e.ContainmentKind) : e), semantic.Relationships,
            semantic.NestedScopes, semantic.ScopeMemberships, semantic.ModelProfiles, semantic.ProfileAssignments),
            snapshot.VisualModel, snapshot.Metadata, snapshot.Publication);
    }
    private static string? EventName(DocumentSnapshot snapshot) => snapshot.SemanticModel.Elements
        .Single(e => e.Id == PropertiesUxElementId).Properties.TryGetValue(BpmnSemanticProperties.Name, out var name) ? name.TextValue : null;
}
