using Inceptus.DiagramEngine.Contracts.Hosting;
using System.Reflection;
using Inceptus.DiagramEngine.Bpmn;
using Inceptus.DiagramEngine.Organizational.Commands;
using Inceptus.DiagramEngine.Bpmn.Commands;
using Inceptus.DiagramEngine.Bpmn.Placement;
using Inceptus.DiagramEngine.Bpmn.Toolbox;
using Inceptus.DiagramEngine.Bpmn.Semantics;
using Inceptus.DiagramEngine.Canvas2D.EditingSession;
using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Contracts.Creation;
using Inceptus.DiagramEngine.Contracts.Diagnostics;
using Inceptus.DiagramEngine.Contracts.Documents;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Routing;
using Inceptus.DiagramEngine.Contracts.Visuals;
using Inceptus.DiagramEngine.Runtime.Commands;
using Inceptus.DiagramEngine.Runtime.Documents;
using Inceptus.DiagramEngine.Runtime.History;
using Microsoft.Extensions.DependencyInjection;

namespace Inceptus.DiagramEngine.UnitTests.Canvas2D;

public sealed partial class PublicBpmnSessionRegressionTests
{
    [Theory]
    [InlineData("routing")]
    [InlineData("throw")]
    [InlineData("invariant")]
    public async Task A24PreparationFailuresAreAtomic(string fault)
    {
        var composition = BpmnPlugin.CreateContributions(new());
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A24Snapshot());
        await fixture.SelectAsync(new VisualStateId("v-source"));
        var original = fixture.Snapshot;
        var configuration = composition;
        var command = await new BpmnSmartCreatePlanner(configuration.CommandHandlers, configuration.CommandValidators)
            .PlanAsync(original, new("v-source"), new("bpmn:toolbox:task"), new Stage3PolicyIdentities());
        var document = DocumentFactory.Create(original, configuration.AnchorPolicies).Document!;
        var before = document.CaptureSnapshot();
        var history = new HistoryManager(document);
        var processor = new CommandProcessor(configuration.CommandHandlers, configuration.CommandValidators, null,
            configuration.HistoryPolicies, configuration.AnchorPolicies, new A23FaultPreparer(fault));
        var result = await history.ExecuteAsync(processor, command);
        Assert.False(result.IsCommitted);
        Assert.Same(before, document.CaptureSnapshot());
        Assert.Equal(0, history.CaptureStatus().EntryCount);
        Assert.Equal(new VisualStateId("v-source"), Assert.Single(fixture.SelectionIds));
    }

    [Theory]
    [InlineData("creation")]
    [InlineData("membership")]
    [InlineData("flow")]
    [InlineData("visual")]
    [InlineData("anchor")]
    [InlineData("placement")]
    [InlineData("duplicate-identity")]
    [InlineData("cancelled")]
    public async Task A24PlanningFailureLeavesSourceAndAuthorityUnchanged(string fault)
    {
        var snapshot = fault == "membership" ? A22PoolSnapshot() : A24Snapshot();
        if (fault == "placement")
        {
            var blocker = new Inceptus.DiagramEngine.Contracts.Semantics.SemanticElementSnapshot(new("blocker"), BpmnSemanticTypes.Task,
                [new(BpmnSemanticProperties.Name, Inceptus.DiagramEngine.Contracts.Properties.PropertyValue.FromText("Blocker"))]);
            snapshot = new(new Inceptus.DiagramEngine.Contracts.Semantics.SemanticModelSnapshot(snapshot.DocumentId, snapshot.Revision, snapshot.SemanticModel.Elements.Append(blocker)),
                new VisualModelSnapshot(snapshot.DocumentId, snapshot.Revision, snapshot.VisualModel.VisualStates.Append(
                    new(new("v-blocker"), blocker.Id, new(320, 0), new(500, 10000), VisualPlacementMode.Pinned))), snapshot.Metadata);
        }
        var composition = BpmnPlugin.CreateContributions(new());
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(snapshot);
        var source = new VisualStateId(fault == "membership" ? "sales-task-visual" : "v-source");
        await fixture.SelectAsync(source);
        var before = fixture.Snapshot;
        var failedType = fault == "membership" ? AssignOrganizationalElementCommand.KnownTypeId :
            fault == "flow" ? CreateBpmnElementFlowCommand.KnownTypeId : CreateBpmnTaskCommand.KnownTypeId;
        var handlers = composition.CommandHandlers.Select(registration =>
            fault is "creation" or "membership" or "flow" && registration.TypeId == failedType
                ? new CommandHandlerRegistration(registration.TypeId, registration.EnvelopeValidator, new A24FailingHandler()) : registration);
        var planner = new BpmnSmartCreatePlanner(handlers, composition.CommandValidators);
        var identity = fault == "duplicate-identity" ? (IDocumentCreationIdentityProvider)new A24DuplicateIdentity() :
            fault is "visual" or "anchor" ? new A24InvalidPartIdentity(fault) : new Stage3PolicyIdentities();
        await Assert.ThrowsAnyAsync<Exception>(async () => await planner.PlanAsync(before, source, new("bpmn:toolbox:task"), identity,
            new CancellationToken(fault == "cancelled")));
        Assert.Same(before, fixture.Snapshot);
        Assert.Equal(0, fixture.Session.CaptureState().History.EntryCount);
        Assert.Equal(source, Assert.Single(fixture.SelectionIds));
    }

    [Fact]
    public async Task A24FocusedHistoryPreservesLaterUnrelatedPropertyAndRejectsStalePlan()
    {
        var composition = BpmnPlugin.CreateContributions(new());
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A24Snapshot());
        var before = fixture.Snapshot;
        var planner = new BpmnSmartCreatePlanner(composition.CommandHandlers, composition.CommandValidators);
        var command = await planner.PlanAsync(before, new("v-source"), new("bpmn:toolbox:task"), new Stage3PolicyIdentities());
        Assert.True((await fixture.ExecuteAsync(command)).Commit.HasValue);
        await fixture.IdleAsync();
        var after = fixture.Snapshot;
        var policy = BpmnPluginRegistration.N100.HistoryPolicies.Single(policy => policy.TypeId == command.TypeId).Policy;
        var history = policy.Prepare(command, before, after);
        Assert.True((await fixture.ExecuteAsync(new UpdateSemanticElementNameCommand(fixture.Guard.DocumentId, fixture.Guard.Revision,
            new("source"), BpmnSemanticProperties.Name, "Later unrelated name"))).Commit.HasValue);
        await fixture.IdleAsync();
        Assert.False((await fixture.ExecuteAsync(command)).Commit.HasValue);
        var undo = await fixture.ExecuteAsync(history.UndoFactory!.Create(fixture.Guard.DocumentId, fixture.Guard.Revision));
        Assert.True(undo.Commit.HasValue, string.Join("; ", undo.Diagnostics.Select(diagnostic => diagnostic.Code + ": " + diagnostic.Message)));
        await fixture.IdleAsync();
        Assert.Equal("Later unrelated name", fixture.Snapshot.SemanticModel.Elements.Single().Properties[BpmnSemanticProperties.Name].TextValue);
        Assert.True((await fixture.ExecuteAsync(history.RedoFactory!.Create(fixture.Guard.DocumentId, fixture.Guard.Revision))).Commit.HasValue);
        await fixture.IdleAsync();
        Assert.Equal("Later unrelated name", fixture.Snapshot.SemanticModel.Elements.Single(element => element.Id.Value == "source").Properties[BpmnSemanticProperties.Name].TextValue);
        Assert.Equal(after.VisualModel.VisualStates.AsEnumerable(), fixture.Snapshot.VisualModel.VisualStates);
        Assert.Equal(after.VisualModel.RoutingScopes!.Value.Single().Geometry.Nodes.AsEnumerable(),
            fixture.Snapshot.VisualModel.RoutingScopes!.Value.Single().Geometry.Nodes);
        Assert.Equal(after.VisualModel.EnumerateConnectorRoutingRecords(), fixture.Snapshot.VisualModel.EnumerateConnectorRoutingRecords());
    }

    [Theory]
    [InlineData("BPMN.TimerBoundaryEvent")]
    [InlineData("BPMN.MessageBoundaryEvent")]
    public async Task A24BoundarySourceRemainsAttached(string type)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(CreatePropertiesUxSnapshot(type));
        var before = fixture.Snapshot;
        var boundary = before.VisualModel.VisualStates.Single(visual => visual.BoundaryAttachment is not null);
        await fixture.SelectAsync(boundary.Id);
        var result = await fixture.InvokeAsync("bpmn:smart-next", selected: true, variant: "bpmn:toolbox:task");
        Assert.True(result.Commit.HasValue, string.Join(";", result.Diagnostics));
        var after = fixture.Snapshot;
        var current = after.VisualModel.VisualStates.Single(visual => visual.Id == boundary.Id);
        Assert.Equal(boundary.Position, current.Position);
        Assert.Equal(boundary.BoundaryAttachment, current.BoundaryAttachment);
    }

    [Fact]
    public async Task A24PropertiesAndDeleteUseExistingAuthorities()
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A24Snapshot());
        await fixture.SelectAsync(new VisualStateId("v-source"));
        var before = fixture.Snapshot;
        var properties = await fixture.InspectAsync(fixture.Target(new("v-source")));
        fixture.Session.Properties.Release(properties.Edit!);
        Assert.NotNull(properties);
        Assert.Same(before, fixture.Snapshot);
    }

    [Fact]
    public async Task A24DeleteRemovesIncidentFlowAndUndoRestoresIt()
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A24Snapshot());
        await fixture.SelectAsync(new VisualStateId("v-source"));
        Assert.True((await fixture.InvokeAsync("bpmn:smart-next", selected: true, variant: "bpmn:toolbox:task"))!.Commit.HasValue);
        var before = fixture.Snapshot;
        var result = await fixture.InvokeAsync("bpmn:delete", selected: true);
        Assert.True(result.Commit.HasValue, string.Join(";", result.Diagnostics));
        Assert.Single(fixture.Snapshot.SemanticModel.Elements);
        Assert.Empty(fixture.Snapshot.SemanticModel.Relationships);
        await fixture.UndoAsync();
        Assert.Equal(before.SemanticModel.Elements.AsEnumerable(), fixture.Snapshot.SemanticModel.Elements);
        Assert.Equal(before.SemanticModel.Relationships.AsEnumerable(), fixture.Snapshot.SemanticModel.Relationships);
    }

    private sealed class A24FailingHandler : ICommandHandler
    {
        public ValueTask<CommandHandlerResult> HandleAsync(ICommand command, DocumentSnapshot document, CancellationToken cancellationToken) =>
            ValueTask.FromResult(CommandHandlerResult.Failure([new Diagnostic("test:a24:failure", DiagnosticSeverity.Error, "Injected failure.")]));
    }
    private sealed class A24DuplicateIdentity : IDocumentCreationIdentityProvider
    {
        public DocumentCreationIdentity CreateIdentity() => new(new("source"), new("v-source"));
        public ConnectorAnchorId CreateConnectorAnchorId() => new("duplicate-anchor");
    }
    private sealed class A24InvalidPartIdentity(string fault) : IDocumentCreationIdentityProvider
    {
        private readonly Stage3PolicyIdentities _identities = new();
        public DocumentCreationIdentity CreateIdentity()
        {
            var identity = _identities.CreateIdentity();
            return fault == "visual" ? new(identity.SemanticElementId, new("v-source")) : identity;
        }
        public ConnectorAnchorId CreateConnectorAnchorId() => new("same-anchor-for-two-endpoints");
    }
}
