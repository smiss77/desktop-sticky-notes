using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace DesktopStickyNotes;

internal static class NoteToolCatalog
{
    internal const int PinLimit = 4;
    internal static ObservableCollection<string> DefaultPins() => ["Calc", "Draw", "Search", "History"];
    internal static readonly IReadOnlyDictionary<string, string> Glyphs = new Dictionary<string, string>
    {
        ["Calc"] = "\uE8EF", ["Draw"] = "\uE70F", ["Search"] = "\uE721", ["History"] = "\uE81C",
        ["Attach"] = "\uE723", ["Apps"] = "\uECAA"
    };
}

internal sealed partial class NoteTools
{
    private Action? _refreshPinEditor;

    private void OnToolPinsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        RefreshToolBar();
        _refreshPinEditor?.Invoke();
    }

    private void RefreshToolBar()
    {
        _toolBar.Children.Clear();
        foreach (var key in _app.State.PinnedNoteTools) _toolBar.Children.Add(_tabs[key]);
        _toolBar.Children.Add(_tabs["More"]);
        HighlightOpenTool();
    }

    private void HighlightOpenTool()
    {
        string? active = _open;
        if (active != null && !_app.State.PinnedNoteTools.Contains(active)) active = "More";
        foreach (var (key, button) in _tabs)
        {
            if (key == active)
            {
                button.SetResourceReference(Control.ForegroundProperty, "CheckBoxActiveBrushKey");
                button.SetResourceReference(Control.BackgroundProperty, "HoverBrushKey");
            }
            else
            {
                button.ClearValue(Control.ForegroundProperty);
                button.ClearValue(Control.BackgroundProperty);
            }
        }
    }

    private static StackPanel ToolFace(string glyph, string title)
    {
        var face = new StackPanel { Orientation = Orientation.Horizontal };
        var icon = Label(glyph, 16); icon.FontFamily = Symbols; icon.Margin = new Thickness(0, 0, 6, 0);
        face.Children.Add(icon); face.Children.Add(Label(title, 12));
        return face;
    }

    private UIElement MorePage()
    {
        var sheet = new StackPanel();
        var add = PrimaryButton(T("AddAttachment"), () => PickFiles(FileImport.Attachments));
        add.Margin = new Thickness(2, 0, 2, 6); sheet.Children.Add(add);
        var tools = new UniformGrid { Columns = 2 };
        foreach (var (key, glyph) in NoteToolCatalog.Glyphs)
        {
            var button = ActionButton(T(key), () => SelectTool(key, fromMore: true));
            button.Content = ToolFace(glyph, T(key));
            button.Height = 36; button.Margin = new Thickness(2);
            button.SetResourceReference(Control.BackgroundProperty, "HoverBrushKey");
            tools.Children.Add(button);
        }
        sheet.Children.Add(tools);
        sheet.Children.Add(PinEditor());

        var planned = Label(T("Planned"), 12, weak: true);
        planned.Margin = new Thickness(4, 12, 0, 4); sheet.Children.Add(planned);
        var previews = new UniformGrid { Columns = 2, IsHitTestVisible = false };
        foreach (var (key, glyph) in new[] { ("ImageToText", "\uE91B"), ("ParsePdf", "\uEA90") })
        {
            var tile = new Border { Child = ToolFace(glyph, T(key)), Padding = new Thickness(6), Margin = new Thickness(2),
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Opacity = 0.7 };
            tile.SetResourceReference(Border.BorderBrushProperty, "TitleBarDividerBrushKey");
            previews.Children.Add(tile);
        }
        sheet.Children.Add(previews);
        return Scroll(sheet);
    }

    private Expander PinEditor()
    {
        var pins = _app.State.PinnedNoteTools;
        var list = new StackPanel();
        var editor = new Expander { Content = list, Margin = new Thickness(2, 8, 2, 0) };
        editor.SetResourceReference(Control.ForegroundProperty, "TextBrushKey");

        void Refresh()
        {
            editor.Header = $"{T("EditToolbar")}   {pins.Count}/{NoteToolCatalog.PinLimit}";
            list.Children.Clear();
            if (!editor.IsExpanded) return;
            foreach (var key in pins.Concat(NoteToolCatalog.Glyphs.Keys.Except(pins)))
            {
                var row = new DockPanel { Margin = new Thickness(3, 1, 0, 1) };
                var controls = new StackPanel { Orientation = Orientation.Horizontal };
                DockPanel.SetDock(controls, Dock.Right); row.Children.Add(controls);
                var index = pins.IndexOf(key);
                if (index >= 0)
                {
                    AddControl("↑", "MoveUp", () => { pins.Move(index, index - 1); _app.MarkDirty(); }, index > 0);
                    AddControl("↓", "MoveDown", () => { pins.Move(index, index + 1); _app.MarkDirty(); }, index < pins.Count - 1);
                    AddControl("−", "UnpinTool", () => { pins.Remove(key); _app.MarkDirty(); });
                }
                else if (pins.Count < NoteToolCatalog.PinLimit)
                {
                    AddControl("+", "PinTool", () => { pins.Add(key); _app.MarkDirty(); });
                }
                else
                {
                    var replace = ActionButton(T("ReplaceTool"));
                    replace.Click += (_, _) =>
                    {
                        var menu = new ContextMenu { PlacementTarget = replace, Placement = PlacementMode.Bottom };
                        foreach (var current in pins)
                        {
                            var item = new MenuItem { Header = T(current) };
                            item.Click += (_, _) =>
                            {
                                var slot = pins.IndexOf(current);
                                if (slot < 0 || pins.Contains(key)) return;
                                pins[slot] = key; _app.MarkDirty();
                            };
                            menu.Items.Add(item);
                        }
                        menu.IsOpen = true;
                    };
                    controls.Children.Add(replace);
                }
                row.Children.Add(ToolFace(NoteToolCatalog.Glyphs[key], T(key)));
                list.Children.Add(row);

                void AddControl(string glyph, string title, Action action, bool enabled = true)
                {
                    var button = ActionButton($"{T(title)} · {T(key)}", action);
                    button.Content = glyph; button.MinWidth = 27; button.IsEnabled = enabled;
                    button.Opacity = enabled ? 1 : 0.3;
                    controls.Children.Add(button);
                }
            }
        }
        editor.Expanded += (_, _) => Refresh();
        editor.Collapsed += (_, _) => Refresh();
        _refreshPinEditor = Refresh; Refresh();
        return editor;
    }
}
