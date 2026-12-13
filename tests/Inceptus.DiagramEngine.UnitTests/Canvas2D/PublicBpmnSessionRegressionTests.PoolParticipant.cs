using Inceptus.DiagramEngine.Bpmn.Semantics;
using Inceptus.DiagramEngine.Bpmn.Commands;
using Inceptus.DiagramEngine.Contracts.EditorState;
using Inceptus.DiagramEngine.Contracts.Canvas2D;
using Inceptus.DiagramEngine.Contracts.ConnectionCreation;
using Inceptus.DiagramEngine.Contracts.Documents;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Inceptus.DiagramEngine.Contracts.Routing;
using Inceptus.DiagramEngine.Contracts.Metadata;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Profiles;
using Inceptus.DiagramEngine.Contracts.Properties;
using Inceptus.DiagramEngine.Contracts.Semantics;
using Inceptus.DiagramEngine.Contracts.Visuals;
using Inceptus.DiagramEngine.Organizational.Profiles;
using Inceptus.DiagramEngine.Organizational.Semantics;
using Inceptus.DiagramEngine.Runtime.Documents;
using Inceptus.DiagramEngine.Bpmn;
using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Inceptus.DiagramEngine.UnitTests.Canvas2D;

public sealed partial class PublicBpmnSessionRegressionTests
{
    [Theory]
    [InlineData("company-b")]
    [InlineData(null)]
    public async Task A22LaneReassignmentAppendsAtDestinationOrUnassignmentSeparatesPoolAndHistory(string? target)
    {
        var initial = A22PoolSnapshot();
        var semantic = initial.SemanticModel;
        var participantB = new SemanticElementSnapshot(new("company-b"), BpmnSemanticTypes.Participant,
            [new(BpmnSemanticProperties.Name, PropertyValue.FromText("Company B"))], containmentKind: SemanticElementContainmentKind.Document);
        var snapshot = new DocumentSnapshot(new SemanticModelSnapshot(initial.DocumentId, initial.Revision,
            semantic.Elements.Append(participantB), semantic.Relationships, semantic.NestedScopes, semantic.ScopeMemberships,
            semantic.ModelProfiles, semantic.ProfileAssignments), initial.VisualModel, initial.Metadata);
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(snapshot);
        Assert.True((await fixture.ExecuteAsync(new SetBpmnPoolParticipantCommand(fixture.Guard.DocumentId, fixture.Guard.Revision,
            new("supplier"), new("company-b")))).Commit.HasValue);
        await fixture.IdleAsync();
        var before = fixture.Snapshot;
        var regions = before.VisualModel.RoutingScopes!.Value.Single().Geometry.Regions;
        Assert.True((await fixture.ExecuteAsync(new SetBpmnPoolParticipantCommand(fixture.Guard.DocumentId, fixture.Guard.Revision,
            new("warehouse"), target is null ? null : new(target)))).Commit.HasValue);
        await fixture.IdleAsync();
        var changed = fixture.Snapshot;
        var changedRegions = changed.VisualModel.RoutingScopes!.Value.Single().Geometry.Regions;
        Assert.Equal(before.Revision.Increment(), changed.Revision);
        Assert.True(BpmnEffectiveParticipant.TryResolve(changed, new("warehouse-task"), out var owner, out _));
        Assert.Equal(target is null ? new EffectiveParticipantKey(EffectiveParticipantKind.StandalonePool, new("warehouse"))
            : new EffectiveParticipantKey(EffectiveParticipantKind.Participant, new(target)), owner);
        var oldFollowing = regions.Single(region => region.ContainerSemanticElementId?.Value == "supplier2");
        var following = changedRegions.Single(region => region.ContainerSemanticElementId?.Value == "supplier2");
        Assert.Equal(oldFollowing.ExpandedHeight, following.ExpandedHeight);
        Assert.Equal(oldFollowing.ContentBounds!.Value.Width, following.ContentBounds!.Value.Width);
        Assert.Equal(before.VisualModel.VisualStates.AsEnumerable(), changed.VisualModel.VisualStates);
        if (target is not null)
        {
            var lanes = changedRegions.Where(region => region.ContainerSemanticElementId?.Value is "warehouse" or "supplier")
                .OrderBy(region => region.ContentBounds!.Value.Top).ToArray();
            Assert.Equal("supplier", lanes[0].ContainerSemanticElementId!.Value);
            Assert.Equal(regions.Single(region => region.ContainerSemanticElementId?.Value == "sales").ContentBounds!.Value.Bottom + 40d,
                lanes[0].ContentBounds!.Value.Top);
            Assert.Equal(lanes[0].ContentBounds!.Value.Bottom, lanes[1].ContentBounds!.Value.Top);
            Assert.Equal(lanes[1].ContentBounds!.Value.Bottom + 40d, following.ContentBounds.Value.Top);
        }
        else
        {
            Assert.Equal(oldFollowing.ContentBounds.Value.Top + 40d, following.ContentBounds.Value.Top);
            Assert.Equal(regions.Single(region => region.ContainerSemanticElementId?.Value == "sales").ContentBounds!.Value.Bottom + 40d,
                changedRegions.Single(region => region.ContainerSemanticElementId?.Value == "warehouse").ContentBounds!.Value.Top);
        }
        Assert.Single(fixture.Scene.Items, item => item.Geometry.Content == "Company A");
        Assert.Single(fixture.Scene.Items, item => item.Geometry.Content == "Company B");
        var bytes = NativeDocumentSerializer.Export(changed);
        var opened = NativeDocumentSerializer.Import(bytes.AsMemory());
        Assert.True(opened.Succeeded);
        Assert.Equal(bytes.ToArray(), NativeDocumentSerializer.Export(opened.Document!).ToArray());
        await fixture.UndoAsync();
        Assert.Equal(regions.AsEnumerable(), fixture.Snapshot.VisualModel.RoutingScopes!.Value.Single().Geometry.Regions);
        Assert.Equal(before.SemanticModel.Elements.AsEnumerable(), fixture.Snapshot.SemanticModel.Elements);
        await fixture.RedoAsync();
        Assert.Equal(changedRegions.AsEnumerable(), fixture.Snapshot.VisualModel.RoutingScopes!.Value.Single().Geometry.Regions);
        Assert.Equal(changed.SemanticModel.Elements.AsEnumerable(), fixture.Snapshot.SemanticModel.Elements);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A22AssignmentHistoryPreservesLaterRegionHeightsAndUnrelatedGeometry(bool newPool)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A22PoolSnapshot());
        if (newPool)
        {
            Assert.True((await fixture.ExecuteAsync(new Inceptus.DiagramEngine.Organizational.Commands.CreateOrganizationalPoolCommand(
                fixture.Guard.DocumentId, fixture.Guard.Revision, new("added"), fixture.Snapshot.SemanticModel.RootScopeId,
                Inceptus.DiagramEngine.Organizational.Commands.OrganizationalPoolCreationMode.Empty))).Commit.HasValue);
            await fixture.IdleAsync();
        }
        var before = fixture.Snapshot;
        var command = new SetBpmnPoolParticipantCommand(before.DocumentId, before.Revision, new(newPool ? "added" : "supplier"), new("company"));
        Assert.True((await fixture.ExecuteAsync(command)).Commit.HasValue);
        await fixture.IdleAsync();
        var committed = fixture.Snapshot;
        var history = BpmnPluginRegistration.N100.HistoryPolicies.Single(registration => registration.TypeId == command.TypeId)
            .Policy.Prepare(command, before, committed);
        var scope = committed.VisualModel.RoutingScopes!.Value.Single();
        var geometry = scope.Geometry;
        var laterRegions = geometry.Regions.Select(region => region.ContainerSemanticElementId?.Value is "supplier" or "supplier2"
            ? new SpatialRegionGeometrySnapshot(region.Id, region.ProfileId, region.ContainerSemanticElementId,
                region.ExpandedHeight + 40d, region.LocalToScopeTransform,
                new RectD(region.ContentBounds!.Value.X, region.ContentBounds.Value.Y, region.ContentBounds.Value.Width, region.ExpandedHeight + 40d))
            : region).ToArray();
        var later = new DocumentSnapshot(committed.SemanticModel, new VisualModelSnapshot(committed.DocumentId, committed.Revision,
            committed.VisualModel.VisualStates, committed.VisualModel.ProfileElementPresentations,
            [new ScopeRoutingSnapshot(scope.ScopeId, new ScopeGeometrySnapshot(geometry.PolicyId, geometry.PolicyVersion,
                geometry.LayoutAlgorithmId, geometry.Configuration, geometry.TextConfiguration, geometry.Contributors,
                geometry.Nodes, laterRegions, geometry.Captions, geometry.TextMeasurements, geometry.SpatialWidths), scope.Connectors)]), committed.Metadata);
        var handler = BpmnPluginRegistration.N100.CommandHandlers.Single(registration => registration.TypeId == command.TypeId).Handler;
        var undone = await handler.HandleAsync(history.UndoFactory!.Create(later.DocumentId, later.Revision), later, default);
        Assert.True(undone.Succeeded);
        var restored = undone.ProposedDocument!;
        var restoredRegions = restored.VisualModel.RoutingScopes!.Value.Single().Geometry.Regions;
        var oldSupplier = before.VisualModel.RoutingScopes!.Value.Single().Geometry.Regions.Single(region => region.ContainerSemanticElementId?.Value == "supplier");
        var supplier = restoredRegions.Single(region => region.ContainerSemanticElementId?.Value == "supplier");
        Assert.Equal(oldSupplier.ContentBounds!.Value.Top, supplier.ContentBounds!.Value.Top);
        Assert.Equal(laterRegions.Single(region => region.ContainerSemanticElementId?.Value == "supplier").ExpandedHeight, supplier.ExpandedHeight);
        var restoredFollowing = restoredRegions.Single(region => region.ContainerSemanticElementId?.Value == "supplier2");
        var laterFollowing = laterRegions.Single(region => region.ContainerSemanticElementId?.Value == "supplier2");
        if (newPool)
        {
            Assert.Equal(before.VisualModel.RoutingScopes.Value.Single().Geometry.Regions.Single(region =>
                region.ContainerSemanticElementId?.Value == "supplier2").ContentBounds!.Value.Top, restoredFollowing.ContentBounds!.Value.Top);
            Assert.Equal(laterFollowing.ExpandedHeight, restoredFollowing.ExpandedHeight);
        }
        else Assert.Equal(laterFollowing, restoredFollowing);
        Assert.Equal(later.VisualModel.VisualStates.AsEnumerable(), restored.VisualModel.VisualStates);
        Assert.Equal(scope.Connectors.AsEnumerable(), restored.VisualModel.RoutingScopes.Value.Single().Connectors);
        var redone = await handler.HandleAsync(history.RedoFactory!.Create(restored.DocumentId, restored.Revision), restored, default);
        Assert.True(redone.Succeeded);
        Assert.Equal(laterRegions.AsEnumerable(), redone.ProposedDocument!.VisualModel.RoutingScopes!.Value.Single().Geometry.Regions);
    }

}
