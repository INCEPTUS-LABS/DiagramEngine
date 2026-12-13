using System.Diagnostics;
using System.Reflection;
using Inceptus.DiagramEngine.Bpmn.Arrangement;
using Inceptus.DiagramEngine.Bpmn.Commands;
using Inceptus.DiagramEngine.Canvas2D.EditingSession;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Primitives;

namespace Inceptus.DiagramEngine.UnitTests.Canvas2D;

public sealed partial class DiagramSessionTests
{
    [Fact]
    public async Task Stage3RepresentativeInteractionMeasurementsAndBoundedLifetime()
    {
        // Actual evidence for the owner-approved machine budgets, using the existing
        // canonical suite. No new runner or portable timing assertion is introduced.
        var warm = new List<double>();
        await using (var small = await Stage3Session())
        {
            await Stage3LoadNodes(small);
            for (var i = 0; i < 110; i++)
            {
                TargetRef target = new TargetRef.Visual(new VisualStateId("visual:" + i % 3), new SemanticElementId("node:" + i % 3), SemanticOwnerKind.Element);
                var start = Stopwatch.GetTimestamp();
                Assert.Equal(OperationStatus.Succeeded, (await small.Selection.SetAsync(new(SelectionMode.Replace, [target]), small.CaptureState().Guards.View.Value.Value)).Status);
                var context = (await small.Contexts.ResolveAsync(new ContextRequest.Exact([target], Guard(small)))).Value.Value;
                var sheet = (await small.Properties.InspectAsync(new PropertyTarget.Native(target), Guard(small))).Value.Value;
                Assert.NotNull(sheet.Edit);
                Assert.Equal(OperationStatus.Succeeded, small.Properties.Release(sheet.Edit!).Status);
                await small.Contexts.ReleaseAsync(context.Token);
                if (i >= 10) warm.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            }
        }
        var discovery = new List<double>();
        var planning = new List<double>();
        await using (var large = await Stage3Session())
        {
            await Stage3LoadNodes(large, 1000);
            var document = large.Documents.Capture().Value.Value.Document;
            Assert.Equal(1000, document.SemanticModel.Elements.Length);
            var context = (await large.Contexts.ResolveAsync(new ContextRequest.Exact([], Guard(large), View: large.CaptureState().Guards.View.Value.Value))).Value.Value;
            for (var i = 0; i < 35; i++)
            {
                var start = Stopwatch.GetTimestamp();
                var actions = await large.Actions.GetAsync(context.Token, new());
                Assert.Equal(OperationStatus.Succeeded, actions.Status);
                Assert.NotEmpty(actions.Value.Value.Actions);
                if (i >= 5) discovery.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                start = Stopwatch.GetTimestamp();
                var command = new BpmnAutoArrangeCommand(BpmnAutoArrangePlanner.Plan(document, [document.SemanticModel.RootScopeId], new()));
                Assert.Equal(document.Revision, command.ExpectedRevision);
                if (i >= 5) planning.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            }
            Assert.Same(document, large.Documents.Capture().Value.Value.Document);
            Assert.Equal(0, large.CaptureState().History.EntryCount);
        }
        for (var cycle = 0; cycle < 35; cycle++)
        {
            var session = await Stage3Session();
            await Stage3Context(session);
            var context = (await session.Contexts.ResolveAsync(new ContextRequest.Exact([], Guard(session), View: session.CaptureState().Guards.View.Value.Value))).Value.Value;
            await session.Actions.GetAsync(context.Token, new());
            await session.Properties.InspectAsync(new PropertyTarget.Document(), Guard(session));
            await session.Toolbox.BeginExternalDropAsync(new(new ToolboxItemId("bpmn:toolbox:task"), ActionArguments.Empty), session.CaptureState().Guards.View.Value.Value);
            await session.DisposeAsync();
            var owner = DiagramSessionFactory.Resolve(session);
            foreach (var name in new[] { "_hostingContexts", "_hostingActions", "_hostingProperties" })
            {
                var collection = typeof(EditingSession).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(owner)!;
                Assert.Equal(0, collection.GetType().GetProperty("Count")!.GetValue(collection));
            }
            Assert.Null(typeof(EditingSession).GetField("_hostingInteraction", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(owner));
            Assert.Null(typeof(EditingSession).GetField("_hostingTokenTimer", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(owner));
        }
        static double P95(List<double> values) => values.Order().ElementAt((int)Math.Ceiling(values.Count * .95) - 1);
        _output.WriteLine($"Stage3: warm selection/context/property bundle p95={P95(warm):F3}ms (100 samples, 10 warmup); 1000-node action discovery p95={P95(discovery):F3}ms; managed Auto Arrange planning p95={P95(planning):F3}ms (30 samples, 5 warmup); disposal retained context/action/property/interaction/timer=0 in 35 cycles.");
    }
}
