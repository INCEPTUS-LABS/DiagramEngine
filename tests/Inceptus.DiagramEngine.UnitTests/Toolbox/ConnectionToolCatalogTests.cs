using Inceptus.DiagramEngine.Bpmn;
using Inceptus.DiagramEngine.Contracts.ConnectionCreation;
using Inceptus.DiagramEngine.Contracts.EditorState;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Properties;
using Inceptus.DiagramEngine.Contracts.Toolbox;

namespace Inceptus.DiagramEngine.UnitTests.Toolbox;

public sealed class ConnectionToolCatalogTests
{
    [Fact]
    public void A22ConnectionSelectionUsesExistingTransientToolStateAndPreservesOtherEditorState()
    {
        var visual = new VisualStateId("a22:selected");
        var state = new EditorStateSnapshot(selection: [visual], toolState:
            [KeyValuePair.Create("other:tool", PropertyValue.FromText("retained"))]);
        var creationId = new AnchorConnectionCreationId("a22:message");
        var selected = ConnectionToolState.WithSelection(state, creationId);
        Assert.Equal(creationId, ConnectionToolState.GetSelection(selected));
        Assert.Equal(ConnectionToolState.ToolId, selected.ActiveToolId);
        Assert.Equal(visual, Assert.Single(selected.Selection));
        Assert.Equal(state.ToolState["other:tool"], selected.ToolState["other:tool"]);
        var cleared = ConnectionToolState.WithSelection(selected, null);
        Assert.Null(ConnectionToolState.GetSelection(cleared));
        Assert.Null(cleared.ActiveToolId);
        Assert.Equal(state.ToolState, cleared.ToolState);
        Assert.Equal(state.Selection.AsEnumerable(), cleared.Selection);
    }

    [Fact]
    public void A22ConnectionDefinitionsShareCatalogIdentityValidationWithoutBecomingPlacementItems()
    {
        var group = new ToolboxGroupDefinition(new("a22:flow"), "Flow", 0);
        var item = new ToolboxConnectionItemDefinition(new("a22:item"), new("a22:create"), group.GroupId,
            "Connection", 0, new("a22:line"));
        var element = new ToolboxItemDefinition(item.ItemId, new("a22:element"), group.GroupId,
            "Element", 0, new("a22:box"));
        Assert.Throws<ArgumentException>(() => new ToolboxCatalog([
            new ToolboxContribution([group], [element], [], [item])]));
        Assert.Throws<ArgumentException>(() => new ToolboxCatalog([
            new ToolboxContribution([], [], [], [item])]));
        var catalog = new ToolboxCatalog([new ToolboxContribution([group], [], [], [item])]);
        Assert.Empty(catalog.Items);
        Assert.False(catalog.TryGetItem(item.ItemId, out _));
        Assert.True(catalog.TryGetConnectionItem(item.ItemId, out var resolved));
        Assert.Same(item, resolved);
    }
}
