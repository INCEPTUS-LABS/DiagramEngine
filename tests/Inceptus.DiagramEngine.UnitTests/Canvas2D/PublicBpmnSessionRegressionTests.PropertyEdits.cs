using System.Collections.Immutable;
using Inceptus.DiagramEngine.Bpmn.Semantics;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Properties;

namespace Inceptus.DiagramEngine.UnitTests.Canvas2D;

public sealed partial class PublicBpmnSessionRegressionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PropertyBoundsUseOneNativeMoveOrResizeAndExactHistory(bool resize)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(CreatePropertiesUxSnapshot("BPMN.Task"));
        await fixture.SelectAsync(PropertiesUxVisualId);
        var target = fixture.Target(PropertiesUxVisualId);
        var sheet = await fixture.InspectAsync(target);
        var original = fixture.Snapshot.VisualModel.VisualStates.Single(v => v.Id == PropertiesUxVisualId);
        var before = fixture.Snapshot;
        var bounds = new RectD(original.Position.X + 25, original.Position.Y + 15,
            original.Size.Width + (resize ? 40 : 0), original.Size.Height + (resize ? 20 : 0));
        var fields = ImmutableDictionary<string, PropertyValue>.Empty
            .Add("visual:x", PropertyValue.FromNumber(bounds.X)).Add("visual:y", PropertyValue.FromNumber(bounds.Y));
        if (resize) fields = fields.Add("visual:width", PropertyValue.FromNumber(bounds.Width))
            .Add("visual:height", PropertyValue.FromNumber(bounds.Height));
        var result = await fixture.Session.Properties.ApplyAsync(sheet.Edit!, new(fields));
        fixture.Session.Properties.Release(sheet.Edit!);
        Assert.True(result.Commit.HasValue, string.Join(";", result.Diagnostics));
        await fixture.IdleAsync();
        var after = fixture.Snapshot;
        var visual = after.VisualModel.VisualStates.Single(v => v.Id == PropertiesUxVisualId);
        Assert.Equal(bounds.TopLeft, visual.Position);
        Assert.Equal(bounds.Size, visual.Size);
        Assert.Equal(before.Revision.Increment(), after.Revision);
        Assert.Equal(1, fixture.Session.CaptureState().History.EntryCount);
        Assert.Equal(before.SemanticModel.Elements.AsEnumerable(), after.SemanticModel.Elements);
        Assert.Equal(PropertiesUxVisualId, Assert.Single(fixture.SelectionIds));
        var unchanged = await fixture.InspectAsync(target);
        var scene = fixture.Scene;
        var calls = fixture.Surface.Execution.Calls.Count;
        Assert.Equal(OperationStatus.NoChange, (await fixture.Session.Properties.ApplyAsync(unchanged.Edit!, new(ImmutableDictionary<string, PropertyValue>.Empty))).Status);
        fixture.Session.Properties.Release(unchanged.Edit!);
        Assert.Same(after, fixture.Snapshot);
        Assert.Same(scene, fixture.Scene);
        Assert.Equal(calls, fixture.Surface.Execution.Calls.Count);
        await fixture.UndoAsync();
        Assert.Equal(before.VisualModel.VisualStates.AsEnumerable(), fixture.Snapshot.VisualModel.VisualStates);
        await fixture.RedoAsync();
        Assert.Equal(after.VisualModel.VisualStates.AsEnumerable(), fixture.Snapshot.VisualModel.VisualStates);
    }

    [Theory]
    [InlineData("name", "Renamed task")]
    [InlineData("description", "First line\nSecond line\nThird line")]
    public async Task PropertyTextCommitsPreserveGeometryAndRefreshAuthoritativeValues(string field, string text)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(CreatePropertiesUxSnapshot("BPMN.Task"));
        await fixture.SelectAsync(PropertiesUxVisualId);
        var before = fixture.Snapshot;
        var target = fixture.Target(PropertiesUxVisualId);
        Assert.True((await fixture.SetPropertyAsync(target, field, PropertyValue.FromText(text))).Commit.HasValue);
        var after = fixture.Snapshot;
        Assert.Equal(before.Revision.Increment(), after.Revision);
        Assert.Equal(1, fixture.Session.CaptureState().History.EntryCount);
        Assert.Equal(before.VisualModel.VisualStates.AsEnumerable(), after.VisualModel.VisualStates);
        Assert.Equal(PropertiesUxVisualId, Assert.Single(fixture.SelectionIds));
        await CheckAsync(text);
        await fixture.UndoAsync();
        var original = before.SemanticModel.Elements.Single(e => e.Id == target.OwnerId)
            .Properties[field == "name" ? BpmnSemanticProperties.Name : BpmnSemanticProperties.Description].TextValue;
        await CheckAsync(original);
        await fixture.RedoAsync();
        await CheckAsync(text);

        async Task CheckAsync(string expected)
        {
            var sheet = await fixture.InspectAsync(target);
            Assert.Equal(expected, Assert.Single(sheet.Fields, f => f.Id == field).Value!.TextValue);
            fixture.Session.Properties.Release(sheet.Edit!);
            if (field == "name") Assert.Contains(fixture.Scene.Items, item => item.Origin.VisualStateId == PropertiesUxVisualId && item.Geometry.Content == expected);
        }
    }

    [Theory]
    [InlineData("combined")]
    [InlineData("wrong-kind")]
    [InlineData("fractional-element-number")]
    [InlineData("text-element-number")]
    [InlineData("negative-size")]
    [InlineData("unknown-field")]
    public async Task InvalidPropertyPatchesKeepDocumentHistoryAndPipelineUnchanged(string input)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(CreatePropertiesUxSnapshot("BPMN.Task"));
        var sheet = await fixture.InspectAsync(fixture.Target(PropertiesUxVisualId));
        var fields = input switch
        {
            "combined" => ImmutableDictionary<string, PropertyValue>.Empty.Add("name", PropertyValue.FromText("Renamed")).Add("visual:x", PropertyValue.FromNumber(10)),
            "wrong-kind" => ImmutableDictionary<string, PropertyValue>.Empty.Add("visual:x", PropertyValue.FromText("10")),
            "fractional-element-number" => ImmutableDictionary<string, PropertyValue>.Empty.Add("element-number", PropertyValue.FromNumber(20.5)),
            "text-element-number" => ImmutableDictionary<string, PropertyValue>.Empty.Add("element-number", PropertyValue.FromText("20.5")),
            "negative-size" => ImmutableDictionary<string, PropertyValue>.Empty.Add("visual:width", PropertyValue.FromNumber(-10)),
            _ => ImmutableDictionary<string, PropertyValue>.Empty.Add("unrecognized", PropertyValue.FromText("value"))
        };
        var before = fixture.Snapshot;
        var history = fixture.Session.CaptureState().History;
        var scene = fixture.Scene;
        var calls = fixture.Surface.Execution.Calls.Count;
        var patch = new PropertyPatch(fields);
        var validation = await fixture.Session.Properties.ValidateDraftAsync(sheet.Edit!, patch);
        Assert.False(validation.Value.Value.IsValid);
        Assert.Equal(OperationStatus.Rejected, (await fixture.Session.Properties.ApplyAsync(sheet.Edit!, patch)).Status);
        fixture.Session.Properties.Release(sheet.Edit!);
        Assert.Same(before, fixture.Snapshot);
        Assert.Equal(history, fixture.Session.CaptureState().History);
        Assert.Same(scene, fixture.Scene);
        Assert.Equal(calls, fixture.Surface.Execution.Calls.Count);
    }
}
