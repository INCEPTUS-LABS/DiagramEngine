namespace Inceptus.DiagramEngine.Blazor;

/// <summary>Optional, fixed SVG artwork for application-owned controls. Keys are ordinal and case-sensitive.</summary>
public static class DiagramEditorIcons
{
    /// <summary>Returns decorative, currentColor artwork. Unknown keys return false and empty output.</summary>
    public static bool TryGetSvg(string key, out string svg)
    {
        var path = key switch
        {
            "diagram:smart-edit" => """<path fill="currentColor" stroke="none" d="M9 3 11.5 9.5 18 12 11.5 14.5 9 21 6.5 14.5 0 12 6.5 9.5ZM19 0 20.4 3.6 24 5 20.4 6.4 19 10 17.6 6.4 14 5 17.6 3.6ZM20 15 21.1 17.9 24 19 21.1 20.1 20 23 18.9 20.1 16 19 18.9 17.9Z"/>""",
            "diagram:align-horizontal" => """<path d="M2 12h20"/><rect x="5" y="3" width="4" height="18" rx="1"/><rect x="14" y="8" width="5" height="8" rx="1"/>""",
            "diagram:align-vertical" => """<path d="M12 2v20"/><rect x="3" y="5" width="18" height="4" rx="1"/><rect x="8" y="14" width="8" height="5" rx="1"/>""",
            "diagram:auto-arrange" => """<path d="M8 12h4V5h4m-4 7v7h4"/><rect x="2" y="9" width="6" height="6" rx="1"/><rect x="16" y="2" width="6" height="6" rx="1"/><rect x="16" y="16" width="6" height="6" rx="1"/>""",
            "diagram:new" => """<path d="M4 3h16v18H4zM5 5l13 14M5 11l8 9M9 4l10 11M15 4l4 5"/>""",
            "diagram:maximize" => """<path d="M3 9V3h6M3 3l7 7m11 5v6h-6m6 0-7-7"/>""",
            "diagram:restore" => """<path d="M3 9h6V3m0 6L2 2m19 13h-6v6m0-6 7 7"/>""",
            "diagram:undo" => """<path d="M3 6v6h6M4 11a8 8 0 1 1 1 7"/>""",
            "diagram:redo" => """<path d="M21 6v6h-6m5-1a8 8 0 1 0-1 7"/>""",
            "diagram:moon" => """<path d="M20 14A8 8 0 0 1 10 4a8.6 8.6 0 1 0 10 10Z"/>""",
            "diagram:sun" => """<circle cx="12" cy="12" r="4"/><path d="M12 1v3m0 16v3M1 12h3m16 0h3M4 4l2 2m12 12 2 2M4 20l2-2M18 6l2-2"/>""",
            "diagram:zoom-in" => """<path d="M6 12h12m-6-6v12"/>""",
            "diagram:zoom-out" => """<path d="M6 12h12"/>""",
            "diagram:collapse" => """<path d="m13 7-5 5 5 5m5-10-5 5 5 5"/>""",
            "diagram:expand" => """<path d="m6 7 5 5-5 5m5-10 5 5-5 5"/>""",
            "diagram:properties" => """<path d="M4 6h16M4 12h16M4 18h16"/><circle cx="9" cy="6" r="2"/><circle cx="16" cy="12" r="2"/><circle cx="8" cy="18" r="2"/>""",
            "diagram:delete" => """<path d="M4 6h16M9 6V3h6v3m-9 0 1 15h10l1-15M10 10v7m4-7v7"/>""",
            "diagram:edit-label" => """<path d="m4 16 12-12 4 4L8 20l-5 1Z"/>""",
            "diagram:auto-points" => """<path d="m6 6 12 12M6 18 18 6"/><circle cx="5" cy="5" r="3"/><circle cx="19" cy="5" r="3"/><circle cx="5" cy="19" r="3"/><circle cx="19" cy="19" r="3"/>""",
            "diagram:open-scope" => """<path d="M13 4h7v16h-7M3 12h12m-5-5 5 5-5 5"/>""",
            "diagram:move-up" => """<path d="M12 20V4m-7 7 7-7 7 7"/>""",
            "diagram:move-down" => """<path d="M12 4v16m-7-7 7 7 7-7"/>""",
            "diagram:add" => """<path d="M3 12h18M12 3v18"/>""",
            "diagram:flow" => """<path d="M2 12h19m-6-5 6 5-6 5"/>""",
            _ => null
        };
        svg = path is null ? string.Empty : "<svg viewBox=\"0 0 24 24\" width=\"24\" height=\"24\" aria-hidden=\"true\" focusable=\"false\" fill=\"none\" stroke=\"currentColor\" stroke-width=\"1.7\" stroke-linecap=\"round\" stroke-linejoin=\"round\">" + path + "</svg>";
        return path is not null;
    }
}
