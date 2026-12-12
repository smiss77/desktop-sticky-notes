using System.Diagnostics;
using System.Collections.Specialized;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace DesktopStickyNotes;

internal sealed partial class NoteTools : Grid
{
    private readonly PaperWindow _window;
    private readonly AppController _app;
    private readonly PaperData _paper;
    private readonly MarkdownTextBox _editor;
    private readonly Action _edit;
    private readonly StackPanel _attachments = new();
    private readonly Border _panel = new() { Padding = new Thickness(12, 8, 12, 10), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(7) };
    private readonly TextBlock _status = Label("", 11);
    private readonly Dictionary<string, Button> _tabs = new();
    private readonly Border _footer;
    private readonly UniformGrid _toolBar = new() { Rows = 1 };
    private readonly Style _buttonStyle = PaperWindow.BuildIconButtonStyle();
    private readonly Button _zoomOut, _zoomReset, _zoomIn;
    private readonly WrapPanel _formatBar = new() { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(5, 2, 7, 2) };
    internal bool FormatMenuOpen { get; private set; }
    internal bool IsFormatControl(DependencyObject element) => element is Visual && _formatBar.IsAncestorOf(element);
    private ToolPage? _activePage;
    private int _imports;
    private static string T(string key) => Strings.Get("Sticky" + key);
    private static readonly FontFamily Symbols = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    internal NoteTools(PaperWindow owner, AppController app, PaperData paper, MarkdownTextBox editor, Grid content, Action edit)
    {
        _window = owner; _app = app; _paper = paper; _editor = editor; _edit = edit;
        ColumnDefinitions.Add(new());
        ColumnDefinitions.Add(new() { Width = new GridLength(0) });
        RowDefinitions.Add(new() { Height = GridLength.Auto });
        RowDefinitions.Add(new());
        RowDefinitions.Add(new() { Height = GridLength.Auto });
        RowDefinitions.Add(new() { Height = GridLength.Auto });

        WrapPanel ToolGroup()
        {
            var group = new WrapPanel();
            var frame = new Border { Child = group, CornerRadius = new CornerRadius(5), Padding = new Thickness(2, 1, 2, 1), Margin = new Thickness(2, 1, 0, 1), BorderThickness = new Thickness(1) };
            frame.SetResourceReference(Border.BorderBrushProperty, "TitleBarDividerBrushKey");
            _formatBar.Children.Add(frame);
            return group;
        }
        Button ToolButton(Panel group, string text, string title, Action? action = null)
        {
            var button = ActionButton(title, action);
            button.Content = text;
            button.MinHeight = 23;
            button.MinWidth = 24;
            button.Padding = new Thickness(3, 0, 3, 0);
            group.Children.Add(button);
            return button;
        }
        var zoom = ToolGroup();
        _zoomOut = ToolButton(zoom, "−", T("ZoomOut"), () => app.SetPaperTextZoom(paper, paper.TextZoom - PaperLayoutDefaults.NoteTextZoomStep));
        _zoomReset = ToolButton(zoom, "", Strings.Get("ToolTipResetTextZoom"), () => app.SetPaperTextZoom(paper, PaperLayoutDefaults.DefaultNoteTextZoom));
        _zoomReset.MinWidth = 42;
        _zoomIn = ToolButton(zoom, "+", T("ZoomIn"), () => app.SetPaperTextZoom(paper, paper.TextZoom + PaperLayoutDefaults.NoteTextZoomStep));
        var format = ToolGroup();
        void Apply(Action change) { _edit(); editor.Focus(); change(); }
        var bold = ToolButton(format, "B", Strings.Get("MenuBold"), () => Apply(editor.ToggleBold));
        bold.FontWeight = FontWeights.Bold;
        var italic = ToolButton(format, "I", Strings.Get("MenuItalic"), () => Apply(editor.ToggleItalic));
        italic.FontStyle = FontStyles.Italic;
        var underline = ToolButton(format, "U", Strings.Get("MenuUnderline"), () => Apply(editor.ToggleUnderline));
        underline.Content = new TextBlock { Text = "U", TextDecorations = TextDecorations.Underline };
        var size = ToolButton(format, "", T("FontSize"));
        size.MinWidth = 43;
        size.Click += (_, _) =>
        {
            var menu = new ContextMenu { PlacementTarget = size, Placement = PlacementMode.Bottom };
            foreach (var value in new[] { 0, 10, 12, 14, 16, 18, 20, 24, 32, 48, 64, 96 })
            {
                var item = new MenuItem { Header = value == 0 ? T("DefaultFontSize") : value.ToString(), IsCheckable = true, IsChecked = value == editor.CurrentFormat.Size };
                item.Click += (_, _) => Apply(() => editor.ChangeFormat(s => s with { Size = value }));
                menu.Items.Add(item);
            }
            FormatMenuOpen = true;
            menu.Closed += (_, _) => FormatMenuOpen = false;
            menu.IsOpen = true;
        };
        void Indicate(Button button, bool selected)
        {
            if (selected) button.SetResourceReference(Control.BackgroundProperty, "HoverBrushKey");
            else button.ClearValue(Control.BackgroundProperty);
        }
        void RefreshFormat()
        {
            var style = editor.CurrentFormat;
            Indicate(bold, style.Bold); Indicate(italic, style.Italic); Indicate(underline, style.Underline);
            size.Content = $"{(style.Size > 0 ? style.Size : Math.Round(NoteTypography.FontSize / AppTypography.ScaleFactor))} ▾";
        }
        editor.TextArea.SelectionChanged += (_, _) => RefreshFormat();
        editor.TextArea.Caret.PositionChanged += (_, _) => RefreshFormat();
        editor.FormatChanged += RefreshFormat;
        RefreshFormat();
        Children.Add(_formatBar);
        UpdateTextZoom(paper.TextZoom);

        SetRow(content, 1);
        Children.Add(content);
        content.RowDefinitions.Add(new());
        content.RowDefinitions.Add(new() { Height = GridLength.Auto });
        content.RowDefinitions.Add(new() { Height = GridLength.Auto });
        var hint = Label(T("Blank") + Environment.NewLine + T("DropHint"), editor.FontSize, weak: true);
        hint.SetBinding(TextBlock.FontSizeProperty, new System.Windows.Data.Binding(nameof(editor.FontSize)) { Source = editor });
        hint.TextWrapping = TextWrapping.Wrap;
        hint.TextTrimming = TextTrimming.None;
        hint.IsHitTestVisible = false;
        hint.VerticalAlignment = VerticalAlignment.Top;
        hint.Margin = editor.Margin;
        content.Children.Add(hint);
        void RefreshHint() => hint.Visibility = editor.Document.TextLength == 0 && paper.Attachments.Count == 0 && string.IsNullOrEmpty(paper.SketchInk) ? Visibility.Visible : Visibility.Collapsed;
        editor.TextChanged += (_, _) => RefreshHint();
        _refreshHint = RefreshHint;
        RefreshHint();
        SetRow(_sketchPreview, 1);
        content.Children.Add(_sketchPreview);
        var shelf = new ScrollViewer { Content = _attachments, MaxHeight = 86, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        SetRow(shelf, 2);
        content.Children.Add(shelf);
        RefreshShelf();
        RestoreSketchPreview();

        _panel.SetResourceReference(Border.BackgroundProperty, "PaperBrushKey");
        _panel.SetResourceReference(Border.BorderBrushProperty, "TitleBarDividerBrushKey");
        _status.Margin = new Thickness(12, 0, 12, 3);
        _status.TextWrapping = TextWrapping.Wrap;
        _status.Visibility = Visibility.Collapsed;
        SetRow(_status, 2);
        Children.Add(_status);

        foreach (var (key, glyph) in NoteToolCatalog.Glyphs.Append(KeyValuePair.Create("More", "\uE712")))
        {
            var label = new StackPanel { Orientation = Orientation.Vertical, HorizontalAlignment = HorizontalAlignment.Center };
            label.Children.Add(new TextBlock { Text = glyph, FontFamily = Symbols, FontSize = 15, HorizontalAlignment = HorizontalAlignment.Center });
            label.Children.Add(new TextBlock { Text = T(key), FontFamily = AppTypography.UiFontFamily, FontSize = 10, Margin = new Thickness(0, 2, 0, 0), HorizontalAlignment = HorizontalAlignment.Center });
            var button = ActionButton(T(key), () => OpenTool(key, toggle: true));
            button.Content = label;
            button.Height = 39;
            button.Margin = new Thickness(1, 0, 1, 0);
            _tabs[key] = button;
        }
        RefreshToolBar();
        CollectionChangedEventManager.AddHandler(app.State.PinnedNoteTools, OnToolPinsChanged);
        var commands = new Grid();
        commands.Children.Add(_toolBar);
        var compact = ActionButton(T("MoreTitle"), () => OpenTool("More", toggle: true));
        compact.Visibility = Visibility.Collapsed;
        commands.Children.Add(compact);
        commands.SizeChanged += (_, e) =>
        {
            var narrow = e.NewSize.Width < 206;
            _toolBar.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
            compact.Visibility = narrow ? Visibility.Visible : Visibility.Collapsed;
        };
        _footer = new Border { Child = commands, Padding = new Thickness(4, 3, 8, 2), BorderThickness = new Thickness(0, 1, 0, 0) };
        _footer.SetResourceReference(Border.BorderBrushProperty, "TitleBarDividerBrushKey");
        SetRow(_footer, 3);
        Children.Add(_footer);
        UpdateToolbarVisibility();
        AllowDrop = _panel.AllowDrop = true;
        PreviewDragOver += DragOverFiles;
        _panel.PreviewDragOver += DragOverFiles;
        PreviewDrop += DropFiles;
        _panel.PreviewDrop += DropFiles;
        void DragOverFiles(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            e.Effects = e.AllowedEffects & DragDropEffects.Copy;
            e.Handled = true;
        }
        void DropFiles(object sender, DragEventArgs e)
        {
            if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;
            e.Handled = true;
            e.Effects = DragDropEffects.Copy;
            if (sender == _panel || e.OriginalSource is Visual source && _panel.IsAncestorOf(source))
            {
                if (_activePage?.ReceiveFiles is { } receive) { receive(paths); return; }
                _ = AddFilesAsync(paths, FileImport.Attachments);
                return;
            }
            var point = e.GetPosition(editor);
            if (point.X >= 0 && point.Y >= 0 && point.X <= editor.ActualWidth && point.Y <= editor.ActualHeight &&
                editor.TryGetCharacterIndexFromPoint(point, out var offset))
            {
                _edit(); editor.CaretIndex = offset; editor.Select(offset, 0);
            }
            _ = AddFilesAsync(paths, FileImport.DropOnNote);
        }
        editor.PasteFileList = data =>
        {
            try
            {
                data ??= Clipboard.GetDataObject();
                if (data?.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } paths) return false;
                _ = AddFilesAsync(paths);
                return true;
            }
            catch (ExternalException) { return false; }
        };
        editor.OpenImageRequested = OpenImage;
        editor.RecognizeImageRequested = (anchor, id) =>
        {
            if (editor.TrySelectInlineImage(anchor, id)) editor.Select(editor.SelectionStart + editor.SelectionLength, 0);
            OpenTool("ImageToText", anchor, id);
        };
        editor.EditImageRequested = (anchor, id) => OpenTool("Draw", anchor, id);
        editor.ImageRemoved = () => CloseImagePreview();
        IsVisibleChanged += (_, _) => { if (!IsVisible) { CloseImagePreview(); ClosePanel(); } };
        Unloaded += (_, _) => { CloseImagePreview(); ClosePanel(); };
    }

    private readonly Action _refreshHint;

    internal void UpdateToolbarVisibility()
    {
        var hidden = _paper.HideNoteToolbars;
        _formatBar.Visibility = _footer.Visibility = hidden ? Visibility.Collapsed : Visibility.Visible;
        if (hidden)
        {
            Status(null);
            CloseImagePreview();
        }
        if (_activePage == null) return;
        if (hidden) HideSidePage();
        else if (!_panel.IsVisible) ShowSidePage();
    }

    internal void UpdateTextZoom(double zoom)
    {
        _zoomReset.Content = $"{(int)Math.Round(zoom * 100)}%";
        AutomationProperties.SetName(_zoomReset, $"{_zoomReset.Content}, {_zoomReset.ToolTip}");
        _zoomOut.IsEnabled = zoom > PaperLayoutDefaults.MinNoteTextZoom;
        _zoomIn.IsEnabled = zoom < PaperLayoutDefaults.MaxNoteTextZoom;
        _zoomOut.Opacity = _zoomOut.IsEnabled ? 1 : 0.4;
        _zoomIn.Opacity = _zoomIn.IsEnabled ? 1 : 0.4;
    }

    private static TextBlock Label(string text, double size, bool weak = false)
    {
        var label = new TextBlock { Text = text, FontSize = size, FontFamily = AppTypography.UiFontFamily, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        label.SetResourceReference(TextBlock.ForegroundProperty, weak ? "WeakTextBrushKey" : "TextBrushKey");
        return label;
    }

    private Button ActionButton(string title, Action? action = null)
    {
        var button = new Button { Content = title, ToolTip = title, Style = _buttonStyle, FontFamily = AppTypography.UiFontFamily, FontSize = 12, MinHeight = 25, Padding = new Thickness(6, 2, 6, 2), Focusable = true };
        AutomationProperties.SetName(button, title);
        if (action != null) button.Click += (_, _) => action();
        return button;
    }

    private void Status(string? message)
    {
        _status.Text = message ?? "";
        _status.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
    }

    private sealed class ToolPage(string key)
    {
        internal string Key { get; } = key;
        internal Action? OnClose { get; set; }
        internal Action<string[]>? ReceiveFiles { get; set; }
    }

    internal enum ToolChange { Open, Restore, Keep, Close }

    internal static ToolChange PlanToolChange(string? current, string key, bool visible, bool toggle, bool hasTarget)
    {
        if (current != key || hasTarget) return ToolChange.Open;
        if (!visible) return ToolChange.Restore;
        return toggle ? ToolChange.Close : ToolChange.Keep;
    }

    private void OpenTool(string key, ICSharpCode.AvalonEdit.Document.TextAnchor? imageAnchor = null, string? imageId = null, bool fromMore = false, bool toggle = false)
    {
        var change = PlanToolChange(_activePage?.Key, key, _panel.IsVisible, toggle, imageAnchor != null || imageId != null);
        if (change == ToolChange.Keep) return;
        if (change == ToolChange.Restore)
        {
            ShowSidePage();
            return;
        }
        CloseImagePreview();
        ClosePanel();
        Status(null);
        if (change == ToolChange.Close) return;
        var tool = _activePage = new ToolPage(key);
        HighlightOpenTool();
        var page = new DockPanel();
        var heading = new DockPanel { Margin = new Thickness(0, 2, 0, 6) };
        var close = ActionButton(T("ClosePage"), () => ClosePanel());
        close.Content = "×"; close.FontSize = 17; close.Width = 28;
        DockPanel.SetDock(close, Dock.Right); heading.Children.Add(close);
        if (fromMore)
        {
            var back = ActionButton(T("BackToMore"), () => OpenTool("More"));
            back.Content = "‹"; back.FontSize = 19; back.Width = 27;
            DockPanel.SetDock(back, Dock.Left); heading.Children.Add(back);
        }
        var name = Label(T(key + "Title"), 16);
        name.FontWeight = FontWeights.SemiBold;
        DockPanel.SetDock(heading, Dock.Top); page.Children.Add(heading);
        _panel.Child = page;
        page.Children.Add(key switch
        {
            "Draw" => DrawingPage(imageAnchor, imageId), "Attach" => AttachmentPage(tool), "Calc" => CalculatorPage(heading),
            "Search" => SearchPage(tool), "History" => HistoryPage(tool), "Apps" => FavoriteAppsPage(tool), "More" => MorePage(tool),
            "ImageToText" => ImageToTextPage(tool, imageId),
            "ParsePdf" => PdfPage(tool),
            _ => throw new ArgumentOutOfRangeException(nameof(key))
        });
        heading.Children.Add(name);
        ShowSidePage();
    }

    internal bool ClosePanel()
    {
        if (_activePage is not { } page) return false;
        _activePage = null;
        page.OnClose?.Invoke();
        HighlightOpenTool();
        HideSidePage();
        _panel.Child = null;
        return true;
    }

    private void PickFiles() => PickFiles(FileImport.Insert);

    private void PickFiles(FileImport mode)
    {
        var picker = new OpenFileDialog { Multiselect = true, CheckFileExists = true, DereferenceLinks = false, Title = T(mode == FileImport.Attachments ? "AddAttachment" : "PickFiles"), Filter = T("AllFiles") + "|*.*" };
        if (picker.ShowDialog(_sideWindow ?? (Window)_window) == true) _ = AddFilesAsync(picker.FileNames, mode);
    }

    internal bool PasteInPreview()
    {
        if (_panel.IsKeyboardFocusWithin || _previewImage != null || !_editor.IsPreviewMode || !IsVisible) return false;
        _edit();
        _editor.Paste();
        _editor.Focus();
        return true;
    }

    private enum FileImport { Insert, Attachments, DropOnNote }

    private Task AddFilesAsync(IEnumerable<string> paths, FileImport mode = FileImport.Insert) => _app.TrackImport(ImportFilesAsync(paths, mode));

    private async Task ImportFilesAsync(IEnumerable<string> paths, FileImport mode)
    {
        _imports++;
        Status(T("Saving"));
        var errors = new List<string>();
        try
        {
            foreach (var path in paths)
            {
                if (!_app.IsRunning || !_app.State.Papers.Contains(_paper)) break;
                try
                {
                    var inlineImage = mode != FileImport.Attachments && NoteImageStore.IsSupportedImageFile(path);
                    var imagePath = path;
                    if (!inlineImage || mode != FileImport.Insert)
                    {
                        var file = await Task.Run(() => NoteAttachment.ImportAsync(AppContext.BaseDirectory, path, CancellationToken.None));
                        if (!_app.IsRunning || !_app.State.Papers.Contains(_paper)) { file.Discard(AppContext.BaseDirectory); break; }
                        _paper.Attachments.Add(file);
                        _window.RefreshAttachmentShelf();
                        _app.MarkDirty();
                        imagePath = file.StoredPath(AppContext.BaseDirectory);
                    }
                    if (inlineImage)
                    {
                        _edit();
                        _editor.InsertImagesFromFiles([imagePath]);
                    }
                }
                catch (Exception ex) { errors.Add($"{Path.GetFileName(path)} · {ex.Message}"); }
            }
        }
        finally { _imports--; }
        Status(errors.Count > 0 ? string.Join("\n", errors) : _imports == 0 ? null : T("Saving"));
    }

    private StackPanel? _attachmentPageList;

    private UIElement AttachmentPage(ToolPage tool)
    {
        var page = new DockPanel();
        var add = PrimaryButton(T("AddAttachment"), () => PickFiles(FileImport.Attachments));
        DockPanel.SetDock(add, Dock.Bottom); page.Children.Add(add);
        _attachmentPageList = new StackPanel();
        tool.OnClose = () => _attachmentPageList = null;
        page.Children.Add(Scroll(_attachmentPageList));
        RefreshShelf();
        return page;
    }

    internal void RefreshShelf()
    {
        FillShelf(_attachments);
        if (_attachmentPageList != null)
        {
            FillShelf(_attachmentPageList);
            if (_paper.Attachments.Count == 0) _attachmentPageList.Children.Add(Label(T("EmptyFiles"), 12, weak: true));
        }
        _refreshHint();
    }

    private void FillShelf(StackPanel list)
    {
        list.Children.Clear();
        foreach (var file in _paper.Attachments)
        {
            var line = new DockPanel { Margin = new Thickness(8, 0, 8, 1) };
            var more = ActionButton(T("FileActions"));
            more.Content = "⋯";
            var menu = new ContextMenu();
            void AddMenu(string key, Action action)
            {
                var item = new MenuItem { Header = T(key) };
                item.Click += (_, _) => { try { action(); } catch (Exception ex) { Status(ex.Message); } };
                menu.Items.Add(item);
            }
            if (IsPdfFile(file.Name)) AddMenu("ParsePdf", () =>
            {
                var path = file.StoredPath(AppContext.BaseDirectory);
                OpenTool("ParsePdf");
                _activePage?.ReceiveFiles?.Invoke([path]);
            });
            AddMenu("SaveAs", () =>
            {
                var picker = new SaveFileDialog { FileName = file.Name, OverwritePrompt = true };
                if (picker.ShowDialog(_window) == true) File.Copy(file.StoredPath(AppContext.BaseDirectory), picker.FileName, true);
            });
            AddMenu("Remove", () => { _paper.Attachments.Remove(file); RefreshShelf(); _app.MarkDirty(); });
            more.Click += (_, _) => { menu.PlacementTarget = more; menu.IsOpen = true; };
            DockPanel.SetDock(more, Dock.Right); line.Children.Add(more);
            var kb = file.Bytes / 1024d;
            var size = Label(kb >= 1024 ? $"{kb / 1024:0.#} MB" : $"{Math.Max(1, kb):0} KB", 10, weak: true);
            DockPanel.SetDock(size, Dock.Right); line.Children.Add(size);
            var link = ActionButton(file.Name, () =>
            {
                try { Process.Start(new ProcessStartInfo(file.StoredPath(AppContext.BaseDirectory)) { UseShellExecute = true })?.Dispose(); }
                catch (Exception ex) { Status(ex.Message); }
            });
            var face = new DockPanel();
            var icon = Label("\uE7C3", 14, weak: true); icon.FontFamily = Symbols; icon.Margin = new Thickness(0, 0, 6, 0);
            DockPanel.SetDock(icon, Dock.Left); face.Children.Add(icon); face.Children.Add(Label(file.Name, 12));
            link.Content = face;
            link.HorizontalAlignment = HorizontalAlignment.Left;
            link.ContextMenu = menu;
            line.Children.Add(link);
            list.Children.Add(line);
        }
    }
}
