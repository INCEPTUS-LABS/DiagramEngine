using System.Reflection;
using Inceptus.DiagramEngine.Canvas2D.EditingSession;
using Inceptus.DiagramEngine.Contracts.Hosting;

namespace Inceptus.DiagramEngine.UnitTests.Canvas2D;

public sealed partial class DiagramSessionStage4Tests
{
    private readonly Xunit.Abstractions.ITestOutputHelper _output;
    public DiagramSessionStage4Tests(Xunit.Abstractions.ITestOutputHelper output) => _output = output;

    [Fact]
    public async Task Stage4RepresentativeConnectedFixtureRetainsBothScopesAndNativeRoutingAcrossReplacementAndRemount()
    {
        var contributions = Inceptus.DiagramEngine.Demo.Demo.CanvasSurfaceTemplates.Contributions();
        await using var session = (await new DiagramSessionFactory().CreateAsync(new(NativeAccessMode.Editable, contributions, new()))).Value.Value;
        var owner = DiagramSessionFactory.Resolve(session);
        var surface = new Surface();
        await owner.AttachHostingSurfaceAsync(surface);
        var created = await session.Documents.CreateAsync(new("sample:representative", ActionArguments.Empty, new()),
            new DocumentInstallationExpectation.Empty(session.CaptureState().Guards.Session.Value.Value));
        Assert.True(created.Status == OperationStatus.Succeeded, string.Join("; ", created.Diagnostics.Select(d => d.Code + ": " + d.Message)));
        await Idle(session);
        var native = session.Documents.Capture().Value.Value.Document;
        var model = native.SemanticModel;
        Assert.Equal(109, model.Elements.Length);
        Assert.Equal(60, model.Elements.Count(e => Inceptus.DiagramEngine.Bpmn.Semantics.BpmnTaskSemanticTypes.IsTask(e.TypeId)));
        Assert.Equal(22, model.Elements.Count(e => e.TypeId == Inceptus.DiagramEngine.Bpmn.Semantics.BpmnSemanticTypes.ExclusiveGateway));
        Assert.Equal(22, model.Elements.Count(e => e.TypeId == Inceptus.DiagramEngine.Bpmn.Semantics.BpmnSemanticTypes.ParallelGateway));
        Assert.Equal(129, model.Relationships.Length);
        var child = Assert.Single(model.NestedScopes);
        Assert.Equal(12, model.Elements.Count(e => model.GetScope(e.Id).Id == child.Id));
        Assert.All(model.Relationships, flow => Assert.Equal(model.GetScope(flow.SourceId), model.GetScope(flow.TargetId)));
        Assert.Equal(22, model.Relationships.Count(flow => flow.Properties.ContainsKey(Inceptus.DiagramEngine.Bpmn.Semantics.BpmnSemanticProperties.Name)));
        Assert.Equal(2, native.VisualModel.RoutingScopes!.Value.Length);
        var routes = native.VisualModel.EnumerateConnectorRoutingRecords().ToArray();
        Assert.Equal(129, routes.Length);
        Assert.All(routes, route => Assert.True(route.Path.Length >= 2));
        Assert.Empty(session.CaptureState().RuntimeDiagnostics);
        Assert.Empty(session.CaptureState().SurfaceDiagnostics);
        var prepared = (await new Inceptus.DiagramEngine.Runtime.Documents.NativeDocumentService(contributions.AnchorPolicies)
            .PrepareAsync(native, new())).Value.Value;
        var timer = System.Diagnostics.Stopwatch.StartNew();
        Assert.NotNull(Inceptus.DiagramEngine.Runtime.Documents.DocumentReconstructor.Reconstruct(native, contributions.AnchorPolicies).Document);
        _output.WriteLine($"Managed representative reconstruction: {timer.Elapsed.TotalMilliseconds:F3} ms");
        var routing = (ConnectorRoutingStatePreparer)typeof(EditingSession).GetField("_elementConnectionRoutingPreparer", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(owner)!;
        timer.Restart();
        Assert.True((await routing.PrepareAsync(new(native, native, [], [], null, false,
            Inceptus.DiagramEngine.Contracts.Routing.ConnectorRoutingPreparationPurpose.ValidateSavedState), default)).Succeeded);
        _output.WriteLine($"Managed representative strict saved geometry: {timer.Elapsed.TotalMilliseconds:F3} ms");
        for (var iteration = 0; iteration < 3; iteration++)
        {
            var guard = session.CaptureState().Guards.Document.Value.Value;
            var measurements = surface.Execution.Calls.Count(c => c == "measure");
            timer.Restart();
            Assert.Equal(OperationStatus.Succeeded, (await session.Documents.ReplaceAsync(prepared,
                new(new DocumentInstallationExpectation.Active(guard), new()))).Status);
            await Idle(session);
            _output.WriteLine($"Managed representative replacement {iteration}: {timer.Elapsed.TotalMilliseconds:F3} ms; additional browser measurement calls={surface.Execution.Calls.Count(c => c == "measure") - measurements}");
            Assert.Equal(native, session.Documents.Capture().Value.Value.Document);
            Assert.NotEqual(guard.AttachmentId, session.CaptureState().Guards.Document.Value.Value.AttachmentId);
            Assert.Equal(0, session.CaptureState().History.EntryCount);
        }
        await owner.DetachHostingSurfaceAsync(surface);
        var remounted = new Surface();
        timer.Restart();
        await owner.AttachHostingSurfaceAsync(remounted); await Idle(session);
        _output.WriteLine($"Managed representative attachment: {timer.Elapsed.TotalMilliseconds:F3} ms; browser measurement calls={remounted.Execution.Calls.Count(c => c == "measure")}");
        Assert.Equal(native, session.Documents.Capture().Value.Value.Document);
        await session.DisposeAsync();
        Assert.True(surface.Disposed); Assert.True(surface.Renderer.IsDisposed);
        Assert.True(remounted.Disposed); Assert.True(remounted.Renderer.IsDisposed);
        Assert.Null(typeof(EditingSession).GetField("_hostingSurface", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(owner));
    }

    [Fact]
    public async Task Stage4LargePreparedReplacementRetainsNativeStateAcrossAttachments()
    {
        var contributions = Inceptus.DiagramEngine.Demo.Demo.CanvasSurfaceTemplates.Contributions();
        await using var session = (await new DiagramSessionFactory().CreateAsync(new(NativeAccessMode.Editable, contributions, new()))).Value.Value;
        var owner = DiagramSessionFactory.Resolve(session);
        var port = new Surface(); await owner.AttachHostingSurfaceAsync(port);
        var timer = System.Diagnostics.Stopwatch.StartNew();
        var created = await session.Documents.CreateAsync(new("sample:1000", ActionArguments.Empty, new()),
            new DocumentInstallationExpectation.Empty(session.CaptureState().Guards.Session.Value.Value));
        Assert.Equal(OperationStatus.Succeeded, created.Status); await Idle(session);
        _output.WriteLine($"Managed 1000-task create/frame: {timer.Elapsed.TotalMilliseconds:F3} ms; browser measurement calls={port.Execution.Calls.Count(c => c == "measure")}");
        var snapshot = session.Documents.Capture().Value.Value.Document;
        timer.Restart();
        var prepared = (await new Inceptus.DiagramEngine.Runtime.Documents.NativeDocumentService(contributions.AnchorPolicies).PrepareAsync(snapshot, new())).Value.Value;
        _output.WriteLine($"Managed strict native preparation: {timer.Elapsed.TotalMilliseconds:F3} ms");
        timer.Restart();
        Assert.NotNull(Inceptus.DiagramEngine.Runtime.Documents.DocumentReconstructor.Reconstruct(snapshot, contributions.AnchorPolicies).Document);
        _output.WriteLine($"Managed reconstruction: {timer.Elapsed.TotalMilliseconds:F3} ms");
        var routing = (ConnectorRoutingStatePreparer)typeof(EditingSession).GetField("_elementConnectionRoutingPreparer", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(owner)!;
        var configuration = (EditingSessionConfiguration)typeof(ConnectorRoutingStatePreparer).GetField("_configuration", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(routing)!;
        timer.Restart();
        var projected = configuration.ProjectionEngine.Project(snapshot).Graph!;
        _output.WriteLine($"Managed projection: {timer.Elapsed.TotalMilliseconds:F3} ms");
        Assert.Equal(snapshot.SemanticModel.Elements.Select(element => element.Id).OrderBy(id => id.Value, StringComparer.Ordinal),
            projected.Nodes.Select(node => node.Source.SemanticElementId).OrderBy(id => id!.Value, StringComparer.Ordinal));
        Assert.Equal(1000, projected.Labels.Length);
        var savedScope = snapshot.VisualModel.RoutingScopes!.Value.Single();
        var request = new Inceptus.DiagramEngine.Contracts.Routing.ConnectorRoutingStatePreparationRequest(snapshot, snapshot, [], [], null, false,
            Inceptus.DiagramEngine.Contracts.Routing.ConnectorRoutingPreparationPurpose.ValidateSavedState);
        timer.Restart();
        var layout = (Inceptus.DiagramEngine.Contracts.Layout.LayoutResult)typeof(ConnectorRoutingStatePreparer)
            .GetMethod("PrepareLocalLayout", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(routing,
                [projected, snapshot, savedScope.Geometry, request, true, CancellationToken.None])!;
        _output.WriteLine($"Managed saved local layout: {timer.Elapsed.TotalMilliseconds:F3} ms");
        var inputs = (Inceptus.DiagramEngine.Contracts.Routing.ScopeGeometryInputs)typeof(ConnectorRoutingStatePreparer)
            .GetMethod("CreateInputs", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, [snapshot, savedScope.ScopeId])!;
        timer.Restart();
        var geometry = await configuration.SceneBuilder.PrepareScopeGeometryAsync(inputs, projected, layout, snapshot.VisualModel,
            savedScope.Geometry, new Dictionary<Inceptus.DiagramEngine.Contracts.Canvas2D.Canvas2DSpatialRegionId, double>(),
            new Dictionary<Inceptus.DiagramEngine.Contracts.Primitives.ModelProfileId, double>(), port.Renderer, port.Renderer.CreateTextMeasurementRequest, default, inputs);
        _output.WriteLine($"Managed scope geometry: {timer.Elapsed.TotalMilliseconds:F3} ms");
        Assert.Equal(savedScope.Geometry, geometry);
        timer.Restart();
        Assert.True((await routing.PrepareAsync(new(snapshot, snapshot, [], [], null, false,
            Inceptus.DiagramEngine.Contracts.Routing.ConnectorRoutingPreparationPurpose.ValidateSavedState), default)).Succeeded);
        _output.WriteLine($"Managed strict saved geometry: {timer.Elapsed.TotalMilliseconds:F3} ms");
        for (var i = 0; i < 3; i++)
        {
            var before = session.CaptureState();
            var measurements = port.Execution.Calls.Count(c => c == "measure");
            timer.Restart();
            Assert.Equal(OperationStatus.Succeeded, (await session.Documents.ReplaceAsync(prepared,
                new(new DocumentInstallationExpectation.Active(before.Guards.Document.Value.Value), new()))).Status);
            await Idle(session);
            _output.WriteLine($"Managed replacement {i}: {timer.Elapsed.TotalMilliseconds:F3} ms; additional browser measurement calls={port.Execution.Calls.Count(c => c == "measure") - measurements}");
            Assert.Equal(snapshot, session.Documents.Capture().Value.Value.Document);
            Assert.NotEqual(before.Guards.Document.Value.Value.AttachmentId, session.CaptureState().Guards.Document.Value.Value.AttachmentId);
            Assert.Equal(0, session.CaptureState().History.EntryCount);
            Assert.Equal(1000, snapshot.SemanticModel.Elements.Length);
        }
        await owner.DetachHostingSurfaceAsync(port);
        var remounted = new Surface(); timer.Restart(); await owner.AttachHostingSurfaceAsync(remounted); await Idle(session);
        _output.WriteLine($"Managed attachment: {timer.Elapsed.TotalMilliseconds:F3} ms; browser measurement calls={remounted.Execution.Calls.Count(c => c == "measure")}");
        Assert.Equal(snapshot, session.Documents.Capture().Value.Value.Document);
    }

    [Fact]
    public async Task Stage4CompletedPipelineAwaitYieldsUntilTrackingRetires()
    {
        await using var session = await Create(); var owner = DiagramSessionFactory.Resolve(session);
        var type = typeof(EditingSession);
        var sync = type.GetField("_sync", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(owner)!;
        var runs = (Dictionary<long, Task<EditingSessionOperationResult>>)type.GetField("_activeRuns", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(owner)!;
        const long generation = 123;
        lock (sync) runs.Add(generation, Task.FromResult<EditingSessionOperationResult>(null!));
        var returned = new TaskCompletionSource<Task>(TaskCreationOptions.RunContinuationsAsynchronously);
        var invocation = Task.Run(() => returned.SetResult((Task)type.GetMethod("AwaitHostingRuntimeQuiescenceAsync", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(owner, [CancellationToken.None])!));
        Task? wait = null;
        try
        {
            wait = await returned.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(wait.IsCompleted);
        }
        finally
        {
            lock (sync)
            {
                runs.Remove(generation);
                type.GetMethod("PulseStateUnderLock", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(owner, null);
            }
            await invocation.WaitAsync(TimeSpan.FromSeconds(5));
        }
        await wait!.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Stage4GeometryContextSurvivesPresentationOnlyRenderInFlight()
    {
        await using var session = await Create(); var port = new Surface(); var owner = DiagramSessionFactory.Resolve(session);
        await owner.AttachHostingSurfaceAsync(port); await InstallEmpty(session);
        var target = await AddTask(session, new(300, 350));
        var guards = session.CaptureState().Guards;
        var context = (await session.Contexts.ResolveAsync(new ContextRequest.Exact([target], guards.Document.Value.Value,
            Geometry: guards.Geometry.Value.Value, Use: ContextUse.GeometryAction))).Value.Value;
        port.Execution.RenderEnteredSignal = new(TaskCreationOptions.RunContinuationsAsynchronously);
        port.Execution.RenderReleaseSignal = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = session.Presentation.SetPreferencesAsync(new(new() { ShowGrid = false }), guards.View.Value.Value).AsTask();
        await port.Execution.RenderEnteredSignal.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try { typeof(EditingSession).GetMethod("OnHostingExpiry", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(owner, null); }
        finally { port.Execution.RenderReleaseSignal.TrySetResult(); }
        await pending; await Idle(session);
        Assert.Equal(OperationStatus.Succeeded, (await session.Contexts.ValidateAsync(context.Token, ContextUse.GeometryAction)).Status);
    }

    [Fact]
    public async Task Stage4DisposalDrainsPendingRenderAndRetiresTheLeaseBeforeAwaiting()
    {
        var session = await Create(); var port = new Surface(); var owner = DiagramSessionFactory.Resolve(session);
        await owner.AttachHostingSurfaceAsync(port); await InstallEmpty(session);
        port.Execution.RenderEnteredSignal = new(TaskCreationOptions.RunContinuationsAsynchronously);
        port.Execution.RenderReleaseSignal = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = session.Presentation.SetPreferencesAsync(new(new() { ShowGrid = false }), session.CaptureState().Guards.View.Value.Value).AsTask();
        await port.Execution.RenderEnteredSignal.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var dispose = session.DisposeAsync().AsTask();
        Assert.Equal(DiagramLifecycle.Closing, session.CaptureState().Lifecycle);
        Assert.False(session.CaptureState().Guards.Geometry.IsAvailable);
        port.Execution.RenderReleaseSignal.TrySetResult();
        await Task.WhenAll(pending, dispose).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(port.Disposed); Assert.True(port.Renderer.IsDisposed);
        Assert.Equal(DiagramLifecycle.Disposed, session.CaptureState().Lifecycle);
    }

    [Fact]
    public async Task Stage4RepeatedMountReplaceCloseAndDisposeRetainsNoOwnedResources()
    {
        for (var cycle = 0; cycle < 35; cycle++)
        {
            var session = await Create(); var owner = DiagramSessionFactory.Resolve(session);
            var port = new Surface(); await owner.AttachHostingSurfaceAsync(port); await InstallEmpty(session);
            await AddTask(session, new(250, 350));
            await session.Toolbox.ActivateAsync(new(new("bpmn:toolbox:task"), ActionArguments.Empty), session.CaptureState().Guards.View.Value.Value);
            await owner.DetachHostingSurfaceAsync(port);
            Assert.True(port.Disposed); Assert.Equal(1, port.Execution.DisposeCount);
            var remounted = new Surface(); await owner.AttachHostingSurfaceAsync(remounted); await Idle(session);
            await session.CloseDocumentAsync(session.CaptureState().Guards.Document.Value.Value);
            await InstallEmpty(session); await session.DisposeAsync();
            Assert.True(remounted.Disposed); Assert.Equal(1, remounted.Execution.DisposeCount);
            foreach (var name in new[] { "_hostingSurface", "_hostingLease", "_hostingController", "_renderer", "_pipeline", "_hostingContentGeometry", "_hostingTokenTimer", "_hostingInteraction", "_decorationBaseScene", "_decorationComposition", "_decorationPresentation" })
                Assert.Null(typeof(EditingSession).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(owner));
            foreach (var name in new[] { "_hostingContexts", "_hostingActions", "_hostingProperties", "_hostingObservers", "_saveCheckpoints", "_activeRuns" })
            {
                var collection = typeof(EditingSession).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(owner)!;
                Assert.Equal(0, collection.GetType().GetProperty("Count")!.GetValue(collection));
            }
        }
    }
}
