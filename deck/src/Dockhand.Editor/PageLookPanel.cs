using Avalonia;

namespace Dockhand.Editor;

/// <summary>A page's icon and color, in the flyout of its tab.</summary>
internal sealed class PageLookPanel : FormPanel
{
    public PageLookPanel(EditorSession session, string page) : base(session)
    {
        Width = 320;
        _panel.Margin = new Thickness(4);
        _building = true;
        _into = _panel;
        var look = session.Document.Profile.Pages.GetValueOrDefault(page);
        var fields = session.Catalog.PageFields;
        var editor = new SettingsEditor(fields, System.Text.Json.JsonSerializer.SerializeToElement(new { icon = look?.Icon, color = look?.Color }));
        foreach (var field in fields)
            _panel.Children.Add(FieldEditor(editor, field, _ => session.SetPageLook(page, editor.Get("icon")?.ToString(), editor.Get("color")?.ToString())));
        _building = false;
    }
}
