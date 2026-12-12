using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ICSharpCode.AvalonEdit.Document;

namespace DesktopStickyNotes;

internal sealed partial class NoteTools
{
    private readonly Border _sketchPreview = new() { Visibility = Visibility.Collapsed, MaxHeight = 90, Margin = new Thickness(10, 1, 10, 3), Cursor = Cursors.Pen };
    private StrokeCollection _ink = new();
    private Size? _draftSize;
    private static readonly Brush SketchPaper = Brushes.White;
    private const int SketchWidth = 640, SketchHeight = 360;

    private void RestoreSketchPreview()
    {
        _sketchPreview.MouseLeftButtonUp += (_, e) => { OpenTool("Draw"); e.Handled = true; };
        if (string.IsNullOrEmpty(_paper.SketchInk)) return;
        try { using var stream = new MemoryStream(Convert.FromBase64String(_paper.SketchInk)); SetInk(new StrokeCollection(stream)); }
        catch (Exception ex) { Status(ex.Message); }
    }

    private void SetInk(StrokeCollection strokes)
    {
        _ink = strokes;
        var surface = new Grid { Width = SketchWidth, Height = SketchHeight, Background = SketchPaper, ClipToBounds = true };
        surface.Children.Add(new InkPresenter { Strokes = strokes });
        _sketchPreview.Child = new Viewbox { Child = surface, Stretch = Stretch.Uniform };
        _sketchPreview.ToolTip = T("DrawTitle");
        _sketchPreview.Visibility = strokes.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        _draftSize = new Size(SketchWidth, SketchHeight);
    }

    private UIElement DrawingPage(TextAnchor? anchor, string? imageId)
    {
        var original = imageId == null ? null : _app.ImageStore.GetBitmapSourceForClipboard(imageId);
        if (imageId != null && original == null) return Label(Strings.Get("ImageMissing"), 13);
        var ink = new InkCanvas { Strokes = imageId == null ? _ink : new StrokeCollection(), Background = original == null ? SketchPaper : new ImageBrush(original) { Stretch = Stretch.Fill }, ClipToBounds = true };
        AutomationProperties.SetName(ink, T("DrawTitle"));
        var dock = new DockPanel();
        var strip = new DockPanel { Margin = new Thickness(0, 5, 0, 0) };
        DockPanel.SetDock(strip, Dock.Bottom); dock.Children.Add(strip);
        var tools = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        var save = PrimaryButton(T("SaveDrawing"), Save);
        save.MinWidth = 62; save.Margin = new Thickness(4, 0, 0, 0);
        DockPanel.SetDock(save, Dock.Right); strip.Children.Add(save); strip.Children.Add(tools);
        var pens = new List<Button>();
        void Choose(Button button)
        {
            foreach (var pen in pens) pen.ClearValue(Control.BackgroundProperty);
            button.SetResourceReference(Control.BackgroundProperty, "HoverBrushKey");
        }
        foreach (var (name, color) in new[] { ("Ink", Color.FromRgb(48, 59, 55)), ("Green", Color.FromRgb(44, 115, 93)), ("Coral", Color.FromRgb(193, 92, 67)) })
        {
            var pen = ActionButton(T(name));
            pen.Content = new System.Windows.Shapes.Ellipse { Width = 13, Height = 13, Fill = new SolidColorBrush(color) };
            pen.Width = 29;
            void SetPen() { ink.EditingMode = InkCanvasEditingMode.Ink; ink.DefaultDrawingAttributes = new DrawingAttributes { Color = color, Width = 4, Height = 4, FitToCurve = true }; Choose(pen); }
            pen.Click += (_, _) => SetPen();
            pens.Add(pen); tools.Children.Add(pen);
            if (pens.Count == 1) SetPen();
        }
        var eraser = ActionButton(T("Eraser"));
        eraser.Click += (_, _) => { ink.EditingMode = InkCanvasEditingMode.EraseByStroke; Choose(eraser); };
        pens.Add(eraser); tools.Children.Add(eraser);
        var frame = new Border { BorderThickness = new Thickness(1), Background = SketchPaper, ClipToBounds = true };
        frame.SetResourceReference(Border.BorderBrushProperty, "TitleBarDividerBrushKey");
        var viewport = new Viewbox { Child = ink, Stretch = Stretch.Uniform };
        frame.Child = viewport;
        Size? editingSize = null;
        frame.SizeChanged += (_, e) =>
        {
            if (e.NewSize.Width < 4 || e.NewSize.Height < 4) return;
            var available = new Size(e.NewSize.Width - 2, e.NewSize.Height - 2);
            if (original == null && _ink.Count == 0) _draftSize = available;
            var size = original == null ? _draftSize ?? available : (editingSize ??= Fit(original.PixelWidth, original.PixelHeight, available));
            ink.Width = size.Width; ink.Height = size.Height;
        };
        dock.Children.Add(frame);
        return dock;

        static Size Fit(double width, double height, Size available)
        {
            var scale = Math.Min(available.Width / width, available.Height / height);
            return new Size(width * scale, height * scale);
        }

        void Save()
        {
            if (ink.ActualWidth <= 0 || ink.ActualHeight <= 0 || (original == null && ink.Strokes.Count == 0)) return;
            try
            {
                _edit();
                if (anchor != null && imageId != null && !_editor.TrySelectInlineImage(anchor, imageId))
                { Status(T("ImageChanged")); return; }
                var width = original?.PixelWidth ?? (int)Math.Ceiling(ink.ActualWidth * 2);
                var height = original?.PixelHeight ?? (int)Math.Ceiling(ink.ActualHeight * 2);
                var rect = new Rect(0, 0, ink.ActualWidth, ink.ActualHeight);
                var visual = new DrawingVisual();
                using (var dc = visual.RenderOpen())
                {
                    dc.PushTransform(new ScaleTransform(width / rect.Width, height / rect.Height));
                    if (original == null) dc.DrawRectangle(SketchPaper, null, rect); else dc.DrawImage(original, rect);
                    ink.Strokes.Draw(dc); dc.Pop();
                }
                var output = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
                output.Render(visual); output.Freeze();
                _editor.ImportAndInsertBitmap(output, repairMissingAlpha: false);
                if (imageId == null)
                {
                    _ink = new(); _draftSize = null; _paper.SketchInk = null;
                    _sketchPreview.Child = null; _sketchPreview.Visibility = Visibility.Collapsed; _refreshHint();
                }
                ClosePanel(); _window.Activate(); _editor.Focus(); _app.MarkDirty();
            }
            catch (Exception ex) { Status(ex.Message); }
        }
    }

    private static TextBox Input(string label)
    {
        var box = new TextBox { FontSize = 15, Padding = new Thickness(6, 5, 6, 5), VerticalContentAlignment = VerticalAlignment.Center, BorderThickness = new Thickness(0, 0, 0, 1), Background = Brushes.Transparent };
        box.SetResourceReference(Control.ForegroundProperty, "TextBrushKey");
        box.SetResourceReference(Control.BorderBrushProperty, "TitleBarDividerBrushKey");
        box.SetResourceReference(TextBox.CaretBrushProperty, "TextBrushKey");
        AutomationProperties.SetName(box, label);
        box.Loaded += (_, _) => box.Focus();
        return box;
    }

    private string _expression = "";
    private bool _calculatorRadians;

    internal static (int Columns, string[] Keys) CalculatorLayout(bool scientific = false) => scientific
        ? (6, [
            "sin",  "cos", "tan",  "sin⁻¹", "cos⁻¹", "tan⁻¹",
            "sinh", "cosh", "tanh", "ln",    "log",   "|x|",
            "x²",   "xʸ",  "(",    ")",     "%",     "mod",
            "√",    "∛",   "7",    "8",     "9",     "÷",
            "π",    "e",   "4",    "5",     "6",     "×",
            "10ˣ",  "eˣ",  "1",    "2",     "3",     "−",
            "x!",   "1/x", "0",    ".",     "00",    "+"
        ])
        : (4, [
            "7", "8", "9", "÷",
            "4", "5", "6", "×",
            "1", "2", "3", "−",
            "0", ".", "%", "+"
        ]);

    private UIElement CalculatorPage(DockPanel heading)
    {
        var dock = new DockPanel();
        var page = Scroll(dock);
        var scientificMode = false;
        var display = new StackPanel();
        DockPanel.SetDock(display, Dock.Top);
        dock.Children.Add(display);
        var modes = new UniformGrid { Columns = 2, MinWidth = 108, Margin = new Thickness(3, 0, 4, 0) };
        var standard = ActionButton(T("CalcStandard"));
        var scientific = ActionButton(T("CalcScientific"));
        modes.Children.Add(standard);
        modes.Children.Add(scientific);
        DockPanel.SetDock(modes, Dock.Right);
        heading.Children.Add(modes);
        var input = Input(T("Formula"));
        input.MaxLength = NoteCalculator.MaxLength;
        input.Text = _expression;
        input.CaretIndex = input.Text.Length;
        display.Children.Add(WithHint(input, T("Formula")));

        var resultRow = new DockPanel { Margin = new Thickness(2, 2, 2, 4) };
        var unit = ActionButton("");
        DockPanel.SetDock(unit, Dock.Left);
        resultRow.Children.Add(unit);
        var answer = Label("0", 23);
        answer.TextAlignment = TextAlignment.Right;
        resultRow.Children.Add(answer);
        display.Children.Add(resultRow);

        var insert = PrimaryButton(T("InsertAnswer"), () =>
        {
            if (!NoteCalculator.TryCalculate(input.Text, out var result, _calculatorRadians)) return;
            _edit();
            _window.Activate();
            _editor.InsertToolText($"{input.Text} = {result}");
            _editor.Focus();
        });
        DockPanel.SetDock(insert, Dock.Bottom);
        dock.Children.Add(insert);

        void Update(bool showError = false)
        {
            _expression = input.Text;
            unit.Visibility = scientificMode || NoteCalculator.UsesAngleUnit(_expression) ? Visibility.Visible : Visibility.Collapsed;
            insert.IsEnabled = NoteCalculator.TryCalculate(_expression, out var result, _calculatorRadians);
            insert.Opacity = insert.IsEnabled ? 1 : 0.55;
            if (string.IsNullOrWhiteSpace(_expression)) result = "0";
            else if (!insert.IsEnabled && showError) result = T("InvalidFormula");
            answer.Text = result;
            answer.ToolTip = result;
            AutomationProperties.SetName(answer, result);
        }
        void UpdateUnit()
        {
            unit.Content = T(_calculatorRadians ? "Radians" : "Degrees");
            var hint = T(_calculatorRadians ? "RadiansHint" : "DegreesHint");
            unit.ToolTip = hint;
            AutomationProperties.SetName(unit, hint);
            Update();
        }
        unit.Click += (_, _) => { _calculatorRadians = !_calculatorRadians; UpdateUnit(); input.Focus(); };
        input.TextChanged += (_, _) => Update();
        void Evaluate() { Update(showError: true); input.Focus(); input.CaretIndex = input.Text.Length; }
        input.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Evaluate(); } };

        var actions = new UniformGrid { Columns = 3, MinHeight = 29 };
        DockPanel.SetDock(actions, Dock.Bottom);
        dock.Children.Add(actions);
        void AddKey(Panel group, string face, Action action, bool large = false)
        {
            var button = ActionButton(face, action);
            button.FontSize = large ? 18 : face.Length > 2 ? 12 : 15;
            button.MinHeight = large ? 36 : 22;
            button.Padding = new Thickness(1);
            button.Margin = new Thickness(1);
            button.SetResourceReference(Control.BackgroundProperty, "HoverBrushKey");
            button.SetResourceReference(Control.ForegroundProperty, "TextBrushKey");
            group.Children.Add(button);
        }
        void ReplaceSelection(string value, int caretOffset)
        {
            if (input.Text.Length - input.SelectionLength + value.Length > input.MaxLength) return;
            var start = input.SelectionStart;
            input.SelectedText = value;
            input.Focus();
            input.Select(start + caretOffset, 0);
        }
        void PressKey(string key)
        {
            if (key == ")" && input.SelectionLength == 0 && input.CaretIndex < input.Text.Length && input.Text[input.CaretIndex] == ')')
            {
                input.Focus();
                input.CaretIndex++;
                return;
            }
            var (prefix, suffix) = key switch
            {
                "sin" or "cos" or "tan" or "sinh" or "cosh" or "tanh" or "ln" or "log" => (key + "(", ")"),
                "sin⁻¹" => ("asin(", ")"), "cos⁻¹" => ("acos(", ")"), "tan⁻¹" => ("atan(", ")"),
                "√" => ("sqrt(", ")"), "∛" => ("cbrt(", ")"), "|x|" => ("abs(", ")"),
                "eˣ" => ("exp(", ")"), "10ˣ" => ("10^(", ")"), "1/x" => ("1/(", ")"),
                "x²" => ("(", ")^2"), "x!" => ("(", ")!"),
                "xʸ" when input.SelectionLength > 0 => ("(", ")^"),
                "xʸ" => ("^", ""), "mod" => (" mod ", ""),
                _ => (key, "")
            };
            if (suffix.Length == 0) { ReplaceSelection(prefix, prefix.Length); return; }
            // Wrap the selected text or the completed expression. For a new function, type inside its parentheses.
            if (input.SelectionLength == 0 && input.CaretIndex == input.Text.Length && insert.IsEnabled) input.SelectAll();
            var selected = input.SelectedText;
            var value = prefix + selected + suffix;
            ReplaceSelection(value, selected.Length == 0 ? prefix.Length : value.Length);
        }
        static void SelectMode(Button button, bool selected)
        {
            button.IsEnabled = !selected;
            button.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
            button.SetResourceReference(Control.BackgroundProperty, selected ? "CheckBoxActiveBrushKey" : "HoverBrushKey");
            button.SetResourceReference(Control.ForegroundProperty, selected ? "PaperBrushKey" : "TextBrushKey");
        }
        var keys = new UniformGrid();
        void ShowKeyboard(bool useScientific = false)
        {
            scientificMode = useScientific;
            SelectMode(standard, !useScientific);
            SelectMode(scientific, useScientific);
            var layout = CalculatorLayout(useScientific);
            keys.Children.Clear();
            keys.Columns = layout.Columns;
            foreach (var key in layout.Keys) AddKey(keys, key, () => PressKey(key), large: !useScientific);
            UpdateUnit();
            page.ScrollToTop();
            input.Focus();
        }
        standard.Click += (_, _) => ShowKeyboard();
        scientific.Click += (_, _) => ShowKeyboard(useScientific: true);
        AddKey(actions, T("ClearFormula"), () => { input.Clear(); input.Focus(); });
        AddKey(actions, "⌫", () =>
        {
            if (input.SelectionLength == 0 && input.CaretIndex > 0) input.Select(input.CaretIndex - 1, 1);
            ReplaceSelection("", 0);
        });
        AddKey(actions, "=", Evaluate);
        dock.Children.Add(keys);
        ShowKeyboard();
        return page;
    }

    private static Grid WithHint(TextBox box, string hint)
    {
        var grid = new Grid(); grid.Children.Add(box);
        var label = Label(hint, 13, weak: true); label.Margin = new Thickness(7, 0, 7, 0); label.IsHitTestVisible = false;
        void Update() => label.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        box.TextChanged += (_, _) => Update(); Update(); grid.Children.Add(label); return grid;
    }

    private UIElement SearchPage(ToolPage tool)
    {
        CancellationTokenSource? search = null;
        CancellationTokenSource? connection = null;
        tool.OnClose = () => { search?.Cancel(); connection?.Cancel(); };
        var dock = new DockPanel();
        var top = new DockPanel();
        var box = Input(T("Query")); box.MaxLength = 240;
        var results = new StackPanel();
        var info = Label("", 11, weak: true); info.Margin = new Thickness(3, 5, 0, 5); info.TextWrapping = TextWrapping.Wrap;
        var setup = new StackPanel { Margin = new Thickness(0, 3, 0, 4) };
        var dependency = Label(T("EverythingHint"), 12, weak: true); dependency.TextWrapping = TextWrapping.Wrap;
        var install = PrimaryButton(T("InstallEverything"));
        install.Click += (_, _) => Connect(download: true);
        setup.Children.Add(dependency); setup.Children.Add(install);
        void State()
        {
            var ready = NoteFileSearch.ActiveInstance() != null;
            setup.Visibility = ready ? Visibility.Collapsed : Visibility.Visible;
            info.Text = ready ? "Everything" : T("SearchHint");
        }
        async void Connect(bool download)
        {
            if (connection != null) return;
            using var request = new CancellationTokenSource(); connection = request;
            install.IsEnabled = false; dependency.Text = T(download ? "Downloading" : "Connecting");
            try
            {
                await NoteFileSearch.EnsureEverythingAsync(download, request.Token);
                if (request.IsCancellationRequested) return;
                State(); if (box.Text.Trim().Length != 0) Find();
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested) { }
            catch (Exception ex) { if (!request.IsCancellationRequested) dependency.Text = T("SetupFailed") + " " + ex.Message; }
            finally { connection = null; install.IsEnabled = true; }
        }
        async void Find()
        {
            search?.Cancel();
            results.Children.Clear();
            var query = box.Text.Trim();
            if (query.Length == 0) { State(); return; }
            using var request = new CancellationTokenSource();
            search = request;
            info.Text = NoteFileSearch.ActiveInstance() != null ? T("SearchingIndex") : T("Searching");
            try
            {
                var (engine, paths) = await NoteFileSearch.FindAsync(query, request.Token);
                if (request.IsCancellationRequested) return;
                info.Text = $"{engine} · " + (paths.Length == 0 ? T("NoHits") : T("SelectFile"));
                foreach (var path in paths) results.Children.Add(ResultButton(Path.GetFileName(path), path, () => { _ = AddFilesAsync([path]); }));
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (!request.IsCancellationRequested) info.Text = ex is IOException ? ex.Message : T("SearchUnavailable"); }
            finally { if (ReferenceEquals(search, request)) search = null; }
        }
        var go = ActionButton(T("Search"), Find); DockPanel.SetDock(go, Dock.Right); top.Children.Add(go); top.Children.Add(WithHint(box, T("Query")));
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Find(); } };
        box.TextChanged += (_, _) => { search?.Cancel(); results.Children.Clear(); State(); };
        DockPanel.SetDock(top, Dock.Top); dock.Children.Add(top);
        DockPanel.SetDock(setup, Dock.Top); dock.Children.Add(setup);
        DockPanel.SetDock(info, Dock.Top); dock.Children.Add(info);
        var browse = ActionButton(T("PickFiles"), PickFiles); DockPanel.SetDock(browse, Dock.Bottom); dock.Children.Add(browse);
        dock.Children.Add(Scroll(results)); State();
        if (NoteFileSearch.ActiveInstance() == null && NoteFileSearch.CanStart) Connect(download: false);
        return dock;
    }

    private static ScrollViewer Scroll(UIElement child) => new() { Content = child, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };

    private static StackPanel ResultLabels(string title, string detail)
    {
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(Label(title, 12));
        text.Children.Add(Label(detail, 10, weak: true));
        return text;
    }

    private Button ResultButton(string title, string detail, Action action)
    {
        var button = ActionButton(title, action);
        var text = ResultLabels(title, detail);
        // The host icon template centers its presenter. Bind its content width so long paths trim inside the note.
        button.SizeChanged += (_, e) => text.Width = Math.Max(0, e.NewSize.Width - 14);
        button.Content = text; button.ToolTip = title + "\n" + detail;
        return button;
    }

    private bool _historyOldestFirst;
    private string _historyQuery = "";
    private UIElement HistoryPage(ToolPage tool)
    {
        CancellationTokenSource? currentRead = null;
        var pageLimit = ClipboardJournal.PageSize;
        var dock = new DockPanel();
        var search = Input(T("HistoryQuery")); search.MaxLength = 240; search.Text = _historyQuery;
        var filter = WithHint(search, T("HistoryQuery")); filter.Margin = new Thickness(0, 0, 0, 5);
        DockPanel.SetDock(filter, Dock.Top); dock.Children.Add(filter);

        var historyList = new StackPanel();
        var scroll = Scroll(historyList);
        var more = ActionButton(T("LoadMoreHistory"));
        more.Click += (_, _) => { pageLimit += ClipboardJournal.PageSize; OnHistoryChanged(); };
        var strip = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 0, 0, 3) };
        var sort = ActionButton(T("SortHistory"));
        void UpdateSortLabel()
        {
            var label = T(_historyOldestFirst ? "OldestFirst" : "NewestFirst");
            sort.Content = (_historyOldestFirst ? "↑ " : "↓ ") + label;
            AutomationProperties.SetName(sort, $"{sort.ToolTip}, {label}");
        }
        void Restart(bool debounce)
        {
            pageLimit = ClipboardJournal.PageSize;
            scroll.ScrollToTop();
            historyList.Children.Clear();
            more.Visibility = Visibility.Collapsed;
            RefreshHistory(debounce);
        }
        search.TextChanged += (_, _) => { _historyQuery = search.Text.Trim(); Restart(debounce: true); };
        sort.Click += (_, _) => { _historyOldestFirst = !_historyOldestFirst; UpdateSortLabel(); Restart(debounce: false); };
        UpdateSortLabel();
        strip.Children.Add(sort);
        var clear = ActionButton(T("Clear"));
        DockPanel.SetDock(clear, Dock.Right); strip.Children.Add(clear);
        DockPanel.SetDock(strip, Dock.Top); dock.Children.Add(strip);
        var confirmation = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(3, 2, 0, 5) };
        var question = Label(T("ClearQuestion"), 12);
        question.TextWrapping = TextWrapping.Wrap;
        confirmation.Children.Add(question);
        var choices = new UniformGrid { Columns = 2 };
        var cancel = ActionButton(Strings.Get("CommonCancel"));
        var confirm = ActionButton(T("Clear"));
        choices.Children.Add(cancel); choices.Children.Add(confirm);
        confirmation.Children.Add(choices);
        DockPanel.SetDock(confirmation, Dock.Top); dock.Children.Add(confirmation);
        void ShowConfirmation(bool show)
        {
            confirmation.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            clear.IsEnabled = !show;
            (show ? cancel : clear).Focus();
        }
        clear.Click += (_, _) => ShowConfirmation(true);
        cancel.Click += (_, _) => ShowConfirmation(false);
        confirm.Click += (_, _) =>
        {
            ShowConfirmation(false);
            pageLimit = ClipboardJournal.PageSize;
            _ = _app.Journal.ClearAsync();
        };
        DockPanel.SetDock(more, Dock.Bottom); dock.Children.Add(more);
        dock.Children.Add(scroll);
        _app.Journal.Changed += OnHistoryChanged;
        tool.OnClose = () => { _app.Journal.Changed -= OnHistoryChanged; currentRead?.Cancel(); };
        Restart(debounce: false);
        return dock;

        void OnHistoryChanged() => RefreshHistory(debounce: false);

        async void RefreshHistory(bool debounce)
        {
            currentRead?.Cancel();
            using var request = new CancellationTokenSource(); currentRead = request;
            var limit = pageLimit;
            var oldestFirst = _historyOldestFirst;
            var query = _historyQuery;
            more.IsEnabled = false;
            try
            {
                if (debounce) await Task.Delay(180, request.Token);
                var list = await Task.Run(() => _app.Journal.ReadPage(0, query, request.Token, oldestFirst, limit), request.Token);
                if (request.IsCancellationRequested) return;
                var rows = historyList.Children.OfType<DockPanel>().ToDictionary(row => (Guid)row.Tag);
                historyList.Children.Clear();
                more.Visibility = list.Length > limit ? Visibility.Visible : Visibility.Collapsed;
                if (_app.Journal.Error != null) Status(_app.Journal.Error);
                if (list.Length == 0) historyList.Children.Add(Label(T(query.Length == 0 ? "EmptyHistory" : "NoHistoryHits"), 12, weak: true));
                foreach (var entry in list.Take(limit))
                {
                    historyList.Children.Add(rows.TryGetValue(entry.Id, out var existing) ? existing : HistoryRow(entry));
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (!request.IsCancellationRequested) Status(ex.Message); }
            finally
            {
                if (ReferenceEquals(currentRead, request)) { currentRead = null; more.IsEnabled = true; }
            }
        }
    }

    private DockPanel HistoryRow(ClipRecord entry)
    {
        var detail = $"{entry.Time.ToLocalTime():yyyy-MM-dd HH:mm:ss}  ·  {T(entry.Kind.ToString())}";
        var row = new DockPanel { Tag = entry.Id, Margin = new Thickness(3, 3, 2, 3) };
        var copyTitle = Strings.Get("MenuCopy");
        var copy = ActionButton(copyTitle);
        var face = ToolFace("\uE8C8", copyTitle);
        copy.Content = face;
        copy.Margin = new Thickness(6, 0, 0, 0);
        copy.VerticalAlignment = VerticalAlignment.Center;
        copy.SetResourceReference(Control.BackgroundProperty, "HoverBrushKey");
        AutomationProperties.SetName(copy, $"{copyTitle} · {entry.Preview}");
        copy.Click += async (_, _) =>
        {
            try
            {
                if (!await _app.Journal.CopyToClipboardAsync(entry)) return;
                var done = ToolFace("\uE73E", copyTitle);
                copy.Content = done;
                await Task.Delay(900);
                if (ReferenceEquals(copy.Content, done)) copy.Content = face;
            }
            catch (Exception ex) { Status(ex.Message); }
        };
        DockPanel.SetDock(copy, Dock.Right);
        row.Children.Add(copy);

        if (entry.Kind == ClipKind.Image)
        {
            try
            {
                var preview = new BitmapImage();
                preview.BeginInit();
                preview.DecodePixelWidth = 60;
                preview.CacheOption = BitmapCacheOption.OnLoad;
                preview.UriSource = new Uri(_app.Journal.Payload(entry));
                preview.EndInit();
                preview.Freeze();
                row.Children.Add(new Image { Source = preview, Width = 34, Height = 30, Stretch = Stretch.Uniform, Margin = new Thickness(0, 0, 6, 0) });
            }
            catch (Exception) { /* Keep the record visible when its thumbnail cannot be loaded. */ }
        }
        var text = ResultLabels(entry.Preview, detail);
        text.ToolTip = entry.Preview + "\n" + detail;
        row.Children.Add(text);
        return row;
    }
}
