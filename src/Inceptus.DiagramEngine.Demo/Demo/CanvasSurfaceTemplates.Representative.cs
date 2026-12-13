using Inceptus.DiagramEngine.Bpmn.Semantics;
using Inceptus.DiagramEngine.Contracts.Creation;
using Inceptus.DiagramEngine.Contracts.Documents;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Metadata;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Semantics;
using Inceptus.DiagramEngine.Contracts.Visuals;

namespace Inceptus.DiagramEngine.Demo.Demo;

internal static partial class CanvasSurfaceTemplates
{
    // Representative editing workload: 60 tasks, 44 gateways, 129 flows and a nested process.
    // Templates supply authored positions only; the engine prepares and validates saved routing.
    private sealed class Representative : INativeDocumentTemplate
    {
        public DocumentTemplateDescriptor Descriptor { get; } = new("sample:representative", "Representative BPMN process");

        public DocumentTemplateResult Create(ActionArguments arguments, IDocumentCreationIdentityProvider identities)
        {
            if (!arguments.Fields.IsEmpty) return new DocumentTemplateResult.Rejected([]);
            var root = identities.CreateDocumentScopeId();
            var child = identities.CreateDocumentScopeId();
            var id = new DocumentId(root.Value);
            var elements = new List<SemanticElementSnapshot>();
            var flows = new List<SemanticRelationshipSnapshot>();
            var visuals = new List<VisualStateSnapshot>();
            var memberships = new List<SemanticElementScopeMembershipSnapshot>();
            var taskNumber = 0;
            var gatewayNumber = 0;
            SemanticElementId Node(DocumentScopeId scope, PointD center, SizeD size,
                Func<SemanticElementId, SemanticElementSnapshot> create)
            {
                var identity = identities.CreateIdentity();
                elements.Add(create(identity.SemanticElementId));
                visuals.Add(new(identity.VisualStateId, identity.SemanticElementId,
                    new(center.X - size.Width / 2, center.Y - size.Height / 2), size, VisualPlacementMode.Pinned));
                if (scope != root) memberships.Add(new(identity.SemanticElementId, scope));
                return identity.SemanticElementId;
            }
            SemanticElementId TaskNode(DocumentScopeId scope, PointD center, string activity)
            {
                var number = ++taskNumber;
                var type = number % 3 == 0 ? BpmnSemanticTypes.ServiceTask : number % 3 == 1 ? BpmnSemanticTypes.UserTask : BpmnSemanticTypes.ManualTask;
                return Node(scope, center, new(140, 80), key => BpmnSemanticFactory.CreateTask(key, type,
                    "TASK" + number, activity + " " + number, number));
            }
            SemanticElementId Gateway(DocumentScopeId scope, PointD center, bool parallel, string label)
            {
                var code = "GATE" + ++gatewayNumber;
                return Node(scope, center, new(50, 50), key => parallel
                    ? BpmnSemanticFactory.CreateParallelGateway(key, code, label)
                    : BpmnSemanticFactory.CreateExclusiveGateway(key, code, label));
            }
            void Flow(SemanticElementId from, SemanticElementId to, string? label = null)
            {
                var identity = identities.CreateIdentity();
                flows.Add(BpmnSemanticFactory.CreateSequenceFlow(identity.SemanticElementId, from, to, label));
                visuals.Add(new(identity.VisualStateId, identity.SemanticElementId, new(0, 0), new(0, 0), VisualPlacementMode.Automatic));
            }
            SemanticElementId Process(DocumentScopeId scope, int blocks, int additionalTasks)
            {
                var previous = Node(scope, new(80, 240), new(36, 36), key => BpmnSemanticFactory.CreateStartEvent(key, "Request received"));
                for (var block = 0; block < blocks; block++)
                {
                    var row = block / 5;
                    var forward = row % 2 == 0;
                    var column = forward ? block % 5 : 4 - block % 5;
                    var x = 250 + column * 720;
                    var y = 240 + row * 420;
                    PointD At(double offset, double dy = 0) => new(x + (forward ? offset : 640 - offset), y + dy);
                    var parallel = block % 2 == 1;
                    var split = Gateway(scope, At(0), parallel, parallel ? "Run checks" : "Review needed?");
                    var upper = TaskNode(scope, At(200, -110), parallel ? "Verify documents" : "Approve request");
                    var lower = TaskNode(scope, At(200, 110), parallel ? "Check eligibility" : "Review exception");
                    var join = Gateway(scope, At(440), parallel, parallel ? "Checks complete" : "Continue request");
                    Flow(previous, split);
                    Flow(split, upper, parallel ? null : "No"); Flow(split, lower, parallel ? null : "Yes");
                    Flow(upper, join); Flow(lower, join);
                    previous = join;
                    if (block < additionalTasks)
                    {
                        var next = TaskNode(scope, At(570), "Record outcome");
                        Flow(previous, next); previous = next;
                    }
                }
                return previous;
            }
            var rootLast = Process(root, 20, 14);
            var subprocess = Node(root, new(230, 1760), new(160, 90), key => BpmnSemanticFactory.CreateSubProcess(key, "FULFIL", "Confirm fulfilment"));
            Flow(rootLast, subprocess);
            var rootEnd = Node(root, new(470, 1760), new(36, 36), key => BpmnSemanticFactory.CreateEndEvent(key, "Request completed"));
            Flow(subprocess, rootEnd);
            var childLast = Process(child, 2, 2);
            var childEnd = Node(child, new(1770, 240), new(36, 36), key => BpmnSemanticFactory.CreateEndEvent(key, "Fulfilment confirmed"));
            Flow(childLast, childEnd);
            return new DocumentTemplateResult.Created(new(
                new SemanticModelSnapshot(id, DocumentRevision.Zero, elements, flows,
                    nestedScopes: [new(child, root, subprocess)], scopeMemberships: memberships),
                new VisualModelSnapshot(id, DocumentRevision.Zero, visuals),
                new DocumentMetadataSnapshot(id, DocumentRevision.Zero)));
        }
    }
}
