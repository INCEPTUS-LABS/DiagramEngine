using System.Collections.Immutable;
using Inceptus.DiagramEngine.Canvas2D.EditingSession;
using Inceptus.DiagramEngine.Canvas2D.Interaction;
using Inceptus.DiagramEngine.Canvas2D.Rendering;
using Inceptus.DiagramEngine.Canvas2D.Scene;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Properties;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Inceptus.DiagramEngine.Contracts.Toolbox;
using Inceptus.DiagramEngine.Runtime.Commands;

namespace Inceptus.DiagramEngine.IntegrationTests;

// Canonical native pipeline fixture. No component, form, callback registry or
// parallel session state is involved; every mutation uses EditingSession.
internal sealed class NativeSessionFixture(NativePipelineFixture composition,
    EditingSession session, Canvas2DRenderer renderer, NativeRecordingRenderExecution execution) : IAsyncDisposable
{
    internal NativePipelineFixture Composition => composition;
    internal EditingSession Session => session;
    internal EditingSessionState State => session.CaptureState();
    internal Canvas2DScene Scene => Assert.IsType<Canvas2DScene>(State.CurrentScene);
    internal NativeRecordingRenderExecution Execution => execution;

    internal static async Task<NativeSessionFixture> CreateAsync(NativePipelineFixture? composition = null)
    {
        composition ??= await NativeBpmnTestPipeline.CreateDemoAsync();
        var execution = new NativeRecordingRenderExecution();
        var renderer = new Canvas2DRenderer(execution, new Canvas2DRendererConfiguration(
            fontResources: [new("org.dejavu.DejaVuSans", "2.37", "DejaVu Sans", "fonts/DejaVuSans-2.37.ttf")],
            defaultFontFamily: "DejaVu Sans"));
        Assert.True((await renderer.InitializeAsync("native-integration", new(900, 600, 1.25))).Succeeded);
        composition = composition with
        {
            Document = await NativeBpmnTestPipeline.PrepareFreshDocumentAsync(composition.Document, composition.Configuration, renderer),
        };
        var attached = await EditingSession.AttachAsync(composition.Document, renderer, composition.Configuration);
        Assert.Equal(EditingSessionAttachStatus.Ready, attached.Status);
        var session = Assert.IsType<EditingSession>(attached.Session);
        Assert.True((await session.ResizeAsync(new(900, 600, 1.25))).Succeeded);
        await session.WaitForIdleAsync();
        return new(composition, session, renderer, execution);
    }

    internal NativePropertyDefinition Inspect(VisualStateId visualId)
    {
        var (context, target, policy) = PropertyInput(visualId);
        return Assert.IsType<NativePropertyDefinition>(policy.Inspect(context, new PropertyTarget.Native(target)));
    }

    internal NativeActionPlanResult Plan(VisualStateId visualId, PropertyPatch patch)
    {
        var (context, target, policy) = PropertyInput(visualId);
        return policy.Plan(context, new PropertyTarget.Native(target), patch);
    }

    internal Contracts.Validation.ValidationSnapshot Validate() =>
        new Inceptus.DiagramEngine.Runtime.Validation.ModelValidationEngine(composition.Contributions.ModelValidation)
            .Validate(new Contracts.Validation.ModelValidationContext(composition.Document.CaptureSnapshot(), State.ActiveScopeId));

    internal Task ApplyAsync(VisualStateId visualId, string field, PropertyValue value) =>
        ApplyAsync(visualId, new PropertyPatch(ImmutableDictionary<string, PropertyValue>.Empty.Add(field, value)));

    internal static async Task<ToolboxPlacementPlanResult> PlanAndExecutePlacementAsync(
        EditingSession session, NativePipelineFixture composition, ToolboxItemId item, PointD cssPoint)
    {
        Assert.True(composition.ToolboxPlacementCatalog.TryGetRegistration(item, out var registration));
        Assert.True(session.TryCaptureDocumentSnapshot(out var document));
        if (!new Canvas2DPlacementEvaluator().TryEvaluate(session.CaptureState(), document!, null,
            composition.DocumentCreationIdentityProvider, item, registration!, cssPoint,
            out var evaluation, out var diagnostics)) return ToolboxPlacementPlanResult.Failure(diagnostics);
        var plan = Canvas2DPlacementPlanner.Plan(evaluation!, registration!, composition.SpatialEditPlanners);
        if (plan.Succeeded)
        {
            var committed = await session.ExecuteAsync(plan.Plan!.Command);
            Assert.True(committed.IsCommitted, string.Join("; ", committed.Diagnostics));
            await session.WaitForIdleAsync();
        }
        return plan;
    }

    internal async Task ApplyAsync(VisualStateId visualId, PropertyPatch patch)
    {
        var (context, target, policy) = PropertyInput(visualId);
        var ready = Assert.IsType<NativeActionPlanResult.Ready>(policy.Plan(context, new PropertyTarget.Native(target), patch));
        var command = Assert.IsType<NativeActionPlan.Command>(ready.Plan).Value;
        Assert.True((await session.ExecuteAsync(command)).IsCommitted);
        await IdleAsync();
    }

    private (NativeActionContext Context, TargetRef.Visual Target, INativePropertyPolicy Policy) PropertyInput(VisualStateId visualId)
    {
        var document = composition.Document.CaptureSnapshot();
        var visual = document.VisualModel.VisualStates.Single(v => v.Id == visualId);
        var target = new TargetRef.Visual(visual.Id, visual.SemanticElementId,
            document.SemanticModel.TryGetElement(visual.SemanticElementId, out _) ? SemanticOwnerKind.Element : SemanticOwnerKind.Relationship);
        var context = new NativeActionContext(document, [target], null, State.PresentationContext, [target], NativeAccessMode.Editable, null, null);
        return (context, target, Assert.Single(composition.Contributions.NativeProperties).Policy);
    }

    internal async Task IdleAsync()
    {
        await CommandProcessor.WaitForEventDispatchIdleAsync(composition.Document).WaitAsync(TimeSpan.FromSeconds(10));
        await session.WaitForIdleAsync();
    }

    internal async Task UndoAsync() { Assert.True((await session.UndoAsync()).Succeeded); await IdleAsync(); }
    internal async Task RedoAsync() { Assert.True((await session.RedoAsync()).Succeeded); await IdleAsync(); }
    public async ValueTask DisposeAsync() { await session.DisposeAsync(); await renderer.DisposeAsync(); }
}
