using System.Collections.Immutable;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Canvas2D.EditingSession;
using Inceptus.Bpmn.Integration;
using Inceptus.DiagramEngine.Demo.Publishing;
using Inceptus.DiagramEngine.Contracts.Publishing;
using System.Text;
using System.Text.Json;
using Inceptus.DiagramEngine.Bpmn.Appearance;
using Inceptus.DiagramEngine.Bpmn.Commands;
using Inceptus.DiagramEngine.Bpmn.Publishing;
using Inceptus.DiagramEngine.Bpmn.Semantics;
using Inceptus.DiagramEngine.Canvas2D.Export;
using Inceptus.DiagramEngine.Canvas2D.Publishing;
using Inceptus.DiagramEngine.Canvas2D.Scene;
using Inceptus.DiagramEngine.Contracts.Canvas2D;
using Inceptus.DiagramEngine.Contracts.Documents;
using Inceptus.DiagramEngine.Contracts.EditorState;
using Inceptus.DiagramEngine.Contracts.Metadata;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Profiles;
using Inceptus.DiagramEngine.Contracts.Properties;
using Inceptus.DiagramEngine.Contracts.Semantics;
using Inceptus.DiagramEngine.Contracts.Visuals;
using Inceptus.DiagramEngine.Organizational.Profiles;
using Inceptus.DiagramEngine.Organizational.Semantics;
using Inceptus.DiagramEngine.Runtime.Documents;

namespace Inceptus.DiagramEngine.UnitTests.Canvas2D;

public sealed partial class PublicBpmnSessionRegressionTests
{
    [Theory]
    [InlineData(false, "white", false)]
    [InlineData(true, "white", false)]
    [InlineData(false, "mixed", false)]
    [InlineData(true, "mixed", false)]
    [InlineData(false, "mixed", true)]
    [InlineData(true, "mixed", true)]
    public async Task HeaderAppearanceOnlyChangesPaintAcrossExpandedAndCompactViews(bool compact, string scheme, bool nested)
    {
        var seed = A22PoolSnapshot();
        var scope = new DocumentScopeId("headers:child");
        if (nested)
        {
            var owner = BpmnSemanticFactory.CreateSubProcess(new("headers:owner"), "SUB", "Nested headers");
            seed = new(new SemanticModelSnapshot(seed.DocumentId, seed.Revision, seed.SemanticModel.Elements.Append(owner),
                nestedScopes: [new(scope, seed.SemanticModel.RootScopeId, owner.Id)],
                scopeMemberships: seed.SemanticModel.Elements.Where(element => element.ContainmentKind != SemanticElementContainmentKind.Document)
                    .Select(element => new SemanticElementScopeMembershipSnapshot(element.Id, scope)),
                modelProfiles: seed.SemanticModel.ModelProfiles, profileAssignments: seed.SemanticModel.ProfileAssignments),
                new VisualModelSnapshot(seed.DocumentId, seed.Revision, seed.VisualModel.VisualStates.Append(
                    new VisualStateSnapshot(new("headers:owner:visual"), owner.Id, new(0, 0), new(140, 90), VisualPlacementMode.Pinned)),
                    seed.VisualModel.ProfileElementPresentations), seed.Metadata);
        }
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(seed);
        if (nested)
        {
            Assert.True((await fixture.Session.Navigation.NavigateAsync(new NavigationIntent.OpenScope(scope), fixture.View)).Value.HasValue);
            await fixture.IdleAsync();
        }
        if (compact)
        {
            var choices = fixture.Session.CaptureState().ProfileView.Value.Value.Choices;
            foreach (var id in new[] { "sales", "warehouse", "supplier" })
                choices = choices with { Expanded = choices.Expanded.SetItem(new(OrganizationalModelProfile.Id, new(id)), false) };
            Assert.True((await fixture.Session.Presentation.SetProfileVisibilityAsync(choices, fixture.View)).Value.HasValue);
            await fixture.IdleAsync();
        }
        var before = fixture.Snapshot;
        var oldItems = fixture.Scene.Items;
        var colours = new[] { ("pool-header", "#112233", "#223344", "#334455"), ("lane-header", "#445566", "#556677", "#667788"),
            ("participant-header", "#778899", "#8899AA", "#99AABB") };
        var changes = colours.SelectMany(value => new[] {
            new KeyValuePair<string, PropertyValue?>(BpmnAppearanceSettings.Key(scheme, value.Item1, "background"), PropertyValue.FromText(value.Item2)),
            new KeyValuePair<string, PropertyValue?>(BpmnAppearanceSettings.Key(scheme, value.Item1, "border"), PropertyValue.FromText(value.Item3)),
            new KeyValuePair<string, PropertyValue?>(BpmnAppearanceSettings.Key(scheme, value.Item1, "text"), PropertyValue.FromText(value.Item4)) })
            .Append(new(BpmnAppearanceSettings.SchemeKey, PropertyValue.FromText(scheme)));
        Assert.True((await fixture.ExecuteAsync(new SetBpmnDocumentAppearanceCommand(before.DocumentId, before.Revision, changes))).Commit.HasValue);
        await fixture.IdleAsync();
        var scene = fixture.Scene;
        Assert.Equal("#112233", HeaderItem(scene, "supplier", "pool-header").Style.Fill);
        Assert.Equal("#223344", HeaderItem(scene, "supplier", "pool-header").Style.Stroke);
        Assert.Equal("#334455", HeaderItem(scene, "supplier", "pool-name").Style.Fill);
        Assert.Equal("#445566", HeaderItem(scene, "sales", "pool-header").Style.Fill);
        Assert.Equal("#556677", HeaderItem(scene, "sales", "pool-header").Style.Stroke);
        Assert.Equal("#667788", HeaderItem(scene, "sales", "pool-name").Style.Fill);
        Assert.Contains(scene.Items, item => item.Origin.SemanticElementId?.Value == "company" && item.Style.Fill == "#778899" && item.Style.Stroke == "#8899AA");
        Assert.Contains(scene.Items, item => item.Geometry.Content == "Company A" && item.Style.Fill == "#99AABB");
        foreach (var item in oldItems)
        {
            var current = Assert.Single(scene.Items, value => value.Id == item.Id);
            Assert.Equal(item.Geometry, current.Geometry);
            Assert.Equal(item.Bounds, current.Bounds);
            Assert.Equal(item.Transform, current.Transform);
            Assert.Equal(item.Clip, current.Clip);
            Assert.Equal(item.HitTestPolicy, current.HitTestPolicy);
            if (item.Origin.StableSourceKey?.EndsWith(":pool-background", StringComparison.Ordinal) == true)
                Assert.Equal(item.Style, current.Style);
        }
        A23PresentationEqual(before, fixture.Snapshot);
        await SelectHeaderAsync(fixture, "sales");
        await fixture.PointerAsync(DiagramPointerKind.Move, Center(HeaderItem(scene, "sales", "pool-header").Bounds), buttons: 0);
        await fixture.IdleAsync();
        var selected = fixture.Scene;
        Assert.Equal("#445566", HeaderItem(selected, "sales", "pool-header").Style.Fill);
        Assert.Equal("#2563eb", HeaderItem(selected, "sales", "pool-header").Style.Stroke);
        Assert.Equal("#667788", HeaderItem(selected, "sales", "pool-name").Style.Fill);
        Assert.Contains(selected.Items, item => item.Style.Stroke == "#f59e0b"); // Existing semantic-header hover path is retained.
        await fixture.Session.Selection.SetAsync(new(SelectionMode.Replace, []), fixture.View);
        await fixture.PointerAsync(DiagramPointerKind.Leave, new(-100, -100), buttons: 0);
        await fixture.UndoAsync();
        Assert.Equal(before.Metadata.ExtensionProperties, fixture.Snapshot.Metadata.ExtensionProperties);
        Assert.Equal("#eef2f7", HeaderItem(fixture.Scene, "sales", "pool-header").Style.Fill);
        await fixture.RedoAsync();
        var saved = fixture.Snapshot;
        var imported = NativeDocumentSerializer.Import(NativeDocumentSerializer.Export(saved).AsMemory());
        Assert.True(imported.Succeeded);
        await using var reopened = await PublicBpmnSessionFixture.CreateAsync(imported.Document!.CaptureSnapshot());
        if (nested)
        {
            Assert.True((await reopened.Session.Navigation.NavigateAsync(new NavigationIntent.OpenScope(scope), reopened.View)).Value.HasValue);
            await reopened.IdleAsync();
        }
        Assert.Equal("#112233", HeaderItem(reopened.Scene, "supplier", "pool-header").Style.Fill);
    }

    [Theory]
    [InlineData("white", false, "#dbeafe")]
    [InlineData("white", true, "#123456")]
    [InlineData("mixed", false, "#E7F0EF")]
    [InlineData("mixed", true, "#123456")]
    public async Task HeaderAppearanceSelectionPreservesLegacyWhiteOrConfiguredBackground(string scheme, bool custom, string expected)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A22PoolSnapshot());
        var changes = new List<KeyValuePair<string, PropertyValue?>> { new(BpmnAppearanceSettings.SchemeKey, PropertyValue.FromText(scheme)) };
        if (custom) changes.Add(new(BpmnAppearanceSettings.Key(scheme, "lane-header", "background"), PropertyValue.FromText("#123456")));
        Assert.True((await fixture.ExecuteAsync(new SetBpmnDocumentAppearanceCommand(fixture.Guard.DocumentId, fixture.Guard.Revision, changes))).Value.HasValue);
        await fixture.IdleAsync();
        await SelectHeaderAsync(fixture, "sales");
        await fixture.IdleAsync();
        Assert.Equal(expected, HeaderItem(fixture.Scene, "sales", "pool-header").Style.Fill);
        var key = BpmnAppearanceSettings.Key(scheme, "lane-header", "background");
        Assert.Contains((await fixture.ExecuteAsync(new SetBpmnDocumentAppearanceCommand(fixture.Guard.DocumentId, fixture.Guard.Revision, [new(key, null)]))).Status,
            new[] { OperationStatus.Succeeded, OperationStatus.NoChange });
        await fixture.IdleAsync();
        Assert.Equal(scheme == "white" ? "#dbeafe" : "#E7F0EF", HeaderItem(fixture.Scene, "sales", "pool-header").Style.Fill);
    }

    [Fact]
    public async Task HeaderAppearanceAtomicPropertyPatchRejectsStaleToken()
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A22PoolSnapshot());
        var before = fixture.Snapshot;
        var sheet = (await fixture.Session.Properties.InspectAsync(new PropertyTarget.Document(), fixture.Guard)).Value.Value;
        var patch = new PropertyPatch(ImmutableDictionary<string, PropertyValue>.Empty
            .Add(BpmnAppearanceSettings.SchemeKey, PropertyValue.FromText("mixed"))
            .Add(BpmnAppearanceSettings.Key("mixed", "participant-header", "border"), PropertyValue.FromText("#AABBCC")));
        Assert.Same(before, fixture.Snapshot);
        Assert.True((await fixture.Session.Properties.ApplyAsync(sheet.Edit!, patch)).Commit.HasValue);
        fixture.Session.Properties.Release(sheet.Edit!);
        await fixture.IdleAsync();
        var after = fixture.Snapshot;
        Assert.Equal(1, fixture.Session.CaptureState().History.EntryCount);
        await fixture.UndoAsync(); Assert.Equal(before.Metadata.ExtensionProperties, fixture.Snapshot.Metadata.ExtensionProperties);
        await fixture.RedoAsync(); Assert.Equal(after.Metadata.ExtensionProperties, fixture.Snapshot.Metadata.ExtensionProperties);
        sheet = (await fixture.Session.Properties.InspectAsync(new PropertyTarget.Document(), fixture.Guard)).Value.Value;
        Assert.True((await fixture.ExecuteAsync(new SetBpmnDocumentAppearanceCommand(fixture.Guard.DocumentId, fixture.Guard.Revision,
            [new(BpmnAppearanceSettings.Key("mixed", "task", "text"), PropertyValue.FromText("#778899"))]))).Commit.HasValue);
        var current = fixture.Snapshot;
        Assert.Equal(OperationStatus.Stale, (await fixture.Session.Properties.ApplyAsync(sheet.Edit!, patch)).Status);
        fixture.Session.Properties.Release(sheet.Edit!);
        Assert.Same(current, fixture.Snapshot);
    }

    private static Canvas2DSceneItem HeaderItem(Canvas2DScene scene, string semantic, string key) =>
        Assert.Single(scene.Items, item => item.Origin.StableSourceKey == semantic + ":" + key);

    private static async Task SelectHeaderAsync(PublicBpmnSessionFixture fixture, string id)
    {
        var result = await fixture.Session.Selection.SetAsync(new(SelectionMode.Replace, [new TargetRef.SemanticElement(new(id))]), fixture.View);
        Assert.True(result.Status == OperationStatus.Succeeded, AppearanceDiagnostics(result.Diagnostics) + "; " + string.Join(";", fixture.Scene.Items
            .Where(item => item.Origin.SemanticElementId?.Value == id).Select(item => item.Id + ":" + item.IsVisible + ":" + item.HitTestPolicy.Mode + ":" + Canvas2DSemanticSceneInteractionMetadata.IsInteractionCapable(item))));
    }

    [Fact]
    public async Task HeaderAppearanceFollowsOwnershipAndProfileVisibilityWithoutIndividualOverrides()
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A22PoolSnapshot());
        Assert.True((await fixture.ExecuteAsync(new SetBpmnDocumentAppearanceCommand(fixture.Guard.DocumentId, fixture.Guard.Revision,
            [new(BpmnAppearanceSettings.SchemeKey, PropertyValue.FromText("mixed"))]))).Commit.HasValue);
        await fixture.IdleAsync();
        var metadata = fixture.Snapshot.Metadata.ExtensionProperties;
        Assert.Equal("#E9EEF5", HeaderItem(fixture.Scene, "supplier", "pool-header").Style.Fill);
        Assert.True((await fixture.ExecuteAsync(new SetBpmnPoolParticipantCommand(fixture.Guard.DocumentId, fixture.Guard.Revision,
            new("supplier"), new("company")))).Commit.HasValue);
        await fixture.IdleAsync();
        Assert.Equal("#E7F0EF", HeaderItem(fixture.Scene, "supplier", "pool-header").Style.Fill);
        Assert.Equal(metadata, fixture.Snapshot.Metadata.ExtensionProperties);
        var beforeHide = fixture.Snapshot;
        var view = fixture.Session.CaptureState().ProfileView.Value.Value.Choices;
        Assert.True((await fixture.Session.Presentation.SetProfileVisibilityAsync(view with { Visibility = view.Visibility.SetItem(OrganizationalModelProfile.Id, false) }, fixture.View)).Value.HasValue);
        await fixture.IdleAsync();
        Assert.DoesNotContain(fixture.Scene.Items, item => item.Origin.StableSourceKey == "supplier:pool-header" && item.IsVisible);
        Assert.True((await fixture.Session.Presentation.SetProfileVisibilityAsync(view, fixture.View)).Value.HasValue);
        await fixture.IdleAsync();
        Assert.Equal("#E7F0EF", HeaderItem(fixture.Scene, "supplier", "pool-header").Style.Fill);
        Assert.Equal(beforeHide, fixture.Snapshot);
        await fixture.UndoAsync();
        Assert.Equal("#E9EEF5", HeaderItem(fixture.Scene, "supplier", "pool-header").Style.Fill);
    }

    [Fact]
    public async Task HeaderAppearanceExportsResolvedPaintWithoutChangingPublishedExecution()
    {
        var pools = A22PoolSnapshot();
        var flow = A23Snapshot([("start1", "a"), ("a", "end1"), ("start2", "b"), ("b", "end2")]);
        var id = pools.DocumentId;
        var seed = new DocumentSnapshot(new SemanticModelSnapshot(id, pools.Revision,
            pools.SemanticModel.Elements.Where(element => element.TypeId == OrganizationalSemanticTypes.Pool || element.TypeId == BpmnSemanticTypes.Participant)
                .Concat(flow.SemanticModel.Elements), flow.SemanticModel.Relationships,
            modelProfiles: pools.SemanticModel.ModelProfiles,
            profileAssignments: flow.SemanticModel.Elements.Select(element => new ModelProfileElementAssignmentSnapshot(
                OrganizationalModelProfile.Id, element.Id, new(element.Id.Value is "start1" or "a" or "end1" ? "sales" : "supplier")))),
            new VisualModelSnapshot(id, pools.Revision, flow.VisualModel.VisualStates, pools.VisualModel.ProfileElementPresentations),
            new DocumentMetadataSnapshot(id, pools.Revision));
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(seed);
        Assert.True((await fixture.ExecuteAsync(new UpdateDocumentPublicationCommand(fixture.Guard.DocumentId, fixture.Guard.Revision, "appearance", "Appearance", null))).Commit.HasValue);
        var before = (await fixture.Session.Presentation.CaptureAsync(fixture.View)).Value.Value;
        var generator = new BpmnPublishingService();
        var options = new BpmnPublicationOptions { IncludePools = true };
        var oldPackage = await generator.GenerateAsync(before, options, DemoPublishedShell.Create());
        Assert.True(oldPackage.Value.HasValue, AppearanceDiagnostics(oldPackage.Diagnostics));
        Assert.Contains(before.Data.Items, item => item.Origin.SemanticElementId?.Value == "company" &&
            item.Geometry.Kind == Canvas2DSceneGeometryKind.Rectangle && item.Style.Fill is null);
        var changes = new List<KeyValuePair<string, PropertyValue?>> { new(BpmnAppearanceSettings.SchemeKey, PropertyValue.FromText("mixed")) };
        foreach (var family in new[] { "pool-header", "lane-header", "participant-header" })
            changes.Add(new(BpmnAppearanceSettings.Key("mixed", family, "text"), PropertyValue.FromText("#123456")));
        Assert.True((await fixture.ExecuteAsync(new SetBpmnDocumentAppearanceCommand(id, fixture.Guard.Revision, changes))).Commit.HasValue);
        await fixture.IdleAsync();
        var capture = (await fixture.Session.Presentation.CaptureAsync(fixture.View)).Value.Value;
        var svg = await new DiagramGraphicalExporter().ExportAsync(capture, new(GraphicalFormat.Svg));
        Assert.Equal(OperationStatus.Succeeded, svg.Status);
        var svgText = Encoding.UTF8.GetString(svg.Value.Value.Bytes.AsSpan());
        var runtime = new AppearanceExportRuntime();
        Assert.True((await new DiagramGraphicalExporter(runtime).ExportAsync(capture, new Inceptus.DiagramEngine.Contracts.Hosting.GraphicalExportOptions(GraphicalFormat.Png))).Value.HasValue);
        var published = await generator.GenerateAsync(capture, options, DemoPublishedShell.Create());
        Assert.True(published.Value.HasValue, AppearanceDiagnostics(published.Diagnostics));
        var jsonText = Encoding.UTF8.GetString(published.Value.Value.ProcessJson.AsSpan());
        foreach (var colour in new[] { "#E9EEF5", "#E7F0EF", "#ECE9F4", "#123456" })
        {
            Assert.Contains(colour, svgText, StringComparison.Ordinal);
            Assert.Contains(runtime.Frame!.Items, item => item.Fill == colour);
            Assert.Contains(colour, jsonText, StringComparison.Ordinal);
        }
        using var oldJson = JsonDocument.Parse(oldPackage.Value.Value.ProcessJson.AsMemory());
        using var json = JsonDocument.Parse(published.Value.Value.ProcessJson.AsMemory());
        Assert.Equal(1, json.RootElement.GetProperty("formatVersion").GetInt32());
        foreach (var field in new[] { "tokenGraph", "runtime" })
            Assert.Equal(oldJson.RootElement.GetProperty(field).GetRawText(), json.RootElement.GetProperty(field).GetRawText());
        Assert.Equal(JsonSerializer.Serialize(oldPackage.Value.Value.Snapshot.Execution), JsonSerializer.Serialize(published.Value.Value.Snapshot.Execution));
        Assert.DoesNotContain("bpmn:appearance", jsonText, StringComparison.Ordinal);
        A23PresentationEqual(before.Document, capture.Document);
    }
}
