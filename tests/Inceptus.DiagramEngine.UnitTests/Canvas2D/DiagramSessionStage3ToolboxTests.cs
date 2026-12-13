using System.Collections.Immutable;
using Inceptus.DiagramEngine.Bpmn.Profiles;
using Inceptus.DiagramEngine.Canvas2D.EditingSession;
using Inceptus.DiagramEngine.Contracts.EditorState;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Profiles;
using Inceptus.DiagramEngine.Contracts.Properties;

namespace Inceptus.DiagramEngine.UnitTests.Canvas2D;

public sealed partial class DiagramSessionTests
{
    [Fact]
    public async Task Stage3ToolboxUsesCanonicalToolStateAndCancelIsIdempotent()
    {
        await using var session = await Stage3Session();
        var before = session.Documents.Capture().Value.Value.Document;
        var state = session.CaptureState();
        var catalog = (await session.Toolbox.GetAsync(state.Guards.View.Value.Value)).Value.Value;
        Assert.Same(state, session.CaptureState());
        Assert.NotEmpty(catalog.Tools);
        Assert.All(catalog.Tools, t => Assert.NotNull(t.SymbolKey));
        var tool = catalog.Tools.Single(t => t.ToolId.Value == "bpmn:toolbox:task");
        var activated = await session.Toolbox.ActivateAsync(new(tool.ToolId, ActionArguments.Empty), catalog.Guard);
        Assert.Equal(OperationStatus.Succeeded, activated.Status);
        var owner = DiagramSessionFactory.Resolve(session);
        Assert.Equal(tool.ToolId.Value, owner.CaptureState().EditorState.ActiveToolId);
        Assert.Same(activated.Value.Value, session.CaptureState().Interaction.Value.Value);
        Assert.Equal(OperationStatus.Rejected, (await session.Toolbox.BeginExternalDropAsync(new(tool.ToolId, ActionArguments.Empty), catalog.Guard)).Status);
        Assert.Equal(OperationStatus.Succeeded, (await session.Editing.CancelAsync(activated.Value.Value)).Status);
        Assert.Null(owner.CaptureState().EditorState.ActiveToolId);
        Assert.Equal(OperationStatus.NoChange, (await session.Editing.CancelAsync(activated.Value.Value)).Status);
        Assert.Same(before, session.Documents.Capture().Value.Value.Document);
        Assert.Equal(0, session.CaptureState().History.EntryCount);
    }

    [Fact]
    public async Task Stage3PlacementExpiryClearsTheSingleToolOwnerAndReplacementRetiresToken()
    {
        await using var session = await Stage3Session();
        var owner = DiagramSessionFactory.Resolve(session);
        var clock = new Stage3Clock();
        owner.HostingTimeProvider = clock;
        var tool = new ToolRequest(new ToolboxItemId("bpmn:toolbox:task"), ActionArguments.Empty);
        var first = (await session.Toolbox.BeginExternalDropAsync(tool, session.CaptureState().Guards.View.Value.Value)).Value.Value;
        clock.Advance(TimeSpan.FromSeconds(60));
        var second = await session.Toolbox.BeginExternalDropAsync(tool, session.CaptureState().Guards.View.Value.Value);
        Assert.Equal(OperationStatus.Succeeded, second.Status);
        Assert.NotSame(first, second.Value.Value);
        Assert.Equal(OperationStatus.NoChange, (await session.Editing.CancelAsync(first)).Status);
        Assert.Same(second.Value.Value, session.CaptureState().Interaction.Value.Value);
        await Load(session);
        Assert.False(session.CaptureState().Interaction.Value.HasValue);
        Assert.Null(owner.CaptureState().EditorState.ActiveToolId);
        Assert.Equal(OperationStatus.NoChange, (await session.Editing.CancelAsync(second.Value.Value)).Status);
    }

    [Fact]
    public async Task Stage3ReadOnlyToolboxRejectsNativeActivationButPreferencesRemainTransient()
    {
        await using var session = await Stage3Session(NativeAccessMode.ReadOnly);
        var guard = session.CaptureState().Guards.View.Value.Value;
        var document = session.Documents.Capture().Value.Value.Document;
        var catalog = (await session.Toolbox.GetAsync(guard)).Value.Value;
        Assert.All(catalog.Tools, t => { Assert.False(t.Available); Assert.Equal("DIAGRAM_ACCESS_DENIED", t.Reason); });
        Assert.Equal(OperationStatus.Rejected, (await session.Toolbox.ActivateAsync(new(catalog.Tools[0].ToolId, ActionArguments.Empty), guard)).Status);
        var preferences = new PresentationPreferences(new GridSettings { ShowGrid = false, SnapToGrid = false, PointDistance = 35 });
        Assert.Equal(OperationStatus.Succeeded, (await session.Presentation.SetPreferencesAsync(preferences, guard)).Status);
        Assert.Equal(preferences.Grid, DiagramSessionFactory.Resolve(session).GridSettings);
        Assert.Equal(OperationStatus.NoChange, (await session.Presentation.SetPreferencesAsync(preferences, guard)).Status);
        Assert.Same(document, session.Documents.Capture().Value.Value.Document);
        Assert.Equal(0, session.CaptureState().History.EntryCount);
        await Load(session);
        Assert.Equal(preferences, session.CaptureState().Preferences);
    }

    [Fact]
    public async Task Stage3ProfileVisibilityUsesQualifiedKeysAndRejectsAtomicInvalidRequest()
    {
        await using var session = await Stage3Session(NativeAccessMode.ReadOnly);
        var before = session.Documents.Capture().Value.Value.Document;
        var view = session.CaptureState().Guards.View.Value.Value;
        var visibility = ImmutableDictionary<ModelProfileId, bool>.Empty.Add(BpmnModelProfiles.OrganizationalId, false);
        var invalid = new ProfileViewRequest(visibility, ImmutableDictionary<ModelProfileElementViewStateKey, bool>.Empty.Add(new(BpmnModelProfiles.StageId, new SemanticElementId("missing")), false));
        Assert.Equal(OperationStatus.Rejected, (await session.Presentation.SetProfileVisibilityAsync(invalid, view)).Status);
        Assert.True(session.CaptureState().ProfileView.Value.Value.Choices.Visibility[BpmnModelProfiles.OrganizationalId]);
        var changed = await session.Presentation.SetProfileVisibilityAsync(new(visibility, ImmutableDictionary<ModelProfileElementViewStateKey, bool>.Empty), view);
        Assert.Equal(OperationStatus.Succeeded, changed.Status);
        Assert.False(changed.Value.Value.Choices.Visibility[BpmnModelProfiles.OrganizationalId]);
        Assert.Equal(OperationStatus.Stale, (await session.Presentation.SetProfileVisibilityAsync(invalid, view)).Status);
        Assert.Same(before, session.Documents.Capture().Value.Value.Document);
        Assert.Equal(0, session.CaptureState().History.EntryCount);
    }

    [Fact]
    public async Task Stage3ModelAndMixedPropertyInspectionKeepNativeAndViewStateDistinct()
    {
        await using var session = await Stage3Session();
        await Stage3LoadNodes(session);
        var inspected = await session.Properties.InspectAsync(new PropertyTarget.Model(BpmnModelProfiles.OrganizationalId), Guard(session));
        Assert.Equal(OperationStatus.Succeeded, inspected.Status);
        Assert.NotNull(inspected.Value.Value.Edit);
        var patch = new PropertyPatch(ImmutableDictionary<string, PropertyValue>.Empty.Add("model:available", PropertyValue.FromBoolean(true)));
        Assert.True((await session.Properties.ValidateDraftAsync(inspected.Value.Value.Edit!, patch)).Value.Value.IsValid);
        var many = await session.Properties.InspectAsync(new PropertyTarget.Many([new TargetRef.SemanticElement(new("node:0")), new TargetRef.SemanticElement(new("node:1"))]), Guard(session));
        Assert.Equal(OperationStatus.Succeeded, many.Status);
        Assert.Contains(many.Value.Value.Fields, f => f.IsMixed && f.Value is null);
        Assert.All(many.Value.Value.Fields, f => Assert.True(f.ReadOnly));
        Assert.Null(many.Value.Value.Edit);
        Assert.Equal(0, session.CaptureState().History.EntryCount);
    }
}
