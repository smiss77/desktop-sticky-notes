using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ICSharpCode.AvalonEdit.Document;

namespace DesktopStickyNotes;

internal sealed partial class NoteTools
{
    private Window? _sideWindow;
    private Image? _previewImage;
    internal bool IsMouseOverImagePreview => _previewImage?.Parent is Grid { IsMouseOver: true };

    private void ShowSidePage()
    {
        _window.LocationChanged += OnSidePlacementChanged;
        _window.SizeChanged += OnSidePlacementChanged;
        _window.StateChanged += OnSidePlacementChanged;
        PositionSidePage();
    }

    private void OnSidePlacementChanged(object? sender, EventArgs e) => PositionSidePage();

    private void PositionSidePage()
    {
        if (_activePage == null || !IsLoaded) return;
        if (_window.WindowState == WindowState.Minimized) { ClosePanel(); return; }
        var area = WindowWorkAreaHelper.WorkAreaFor(_window);
        Rect note = new(_window.Left, _window.Top, _window.ActualWidth, _window.ActualHeight);
        if (WindowNative.TryGetVisibleFrameScreenBounds(_window, out var visible)) note = visible;
        const double gap = 4;
        var right = area.Right - note.Right - gap;
        var left = note.Left - area.Left - gap;
        var width = Math.Clamp(note.Width, 280, 480);
        if (Math.Max(left, right) < 240)
        {
            // Maximized and snapped notes have room for two columns inside the existing frame.
            DetachSideWindow();
            ColumnDefinitions[1].Width = new GridLength(Math.Min(width, ActualWidth * 0.48));
            if (!Children.Contains(_panel))
            {
                SetColumn(_panel, 1); SetRowSpan(_panel, RowDefinitions.Count); Children.Add(_panel);
            }
            return;
        }

        Children.Remove(_panel);
        ColumnDefinitions[1].Width = new GridLength(0);
        var useRight = right >= width || (left < width && right >= left);
        width = Math.Min(width, useRight ? right : left);
        var side = _sideWindow ??= new Window
        {
            Owner = _window, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
            AllowsTransparency = true, Background = Brushes.Transparent, ShowInTaskbar = false, ShowActivated = false,
            WindowStartupLocation = WindowStartupLocation.Manual, Content = _panel,
            Title = T(_activePage.Key + "Title"), UseLayoutRounding = true, Resources = _window.Resources
        };
        side.Width = width;
        side.Height = Math.Min(area.Height, Math.Max(270, note.Height));
        side.Left = useRight ? note.Right + gap : note.Left - width - gap;
        side.Top = Math.Clamp(note.Top, area.Top, area.Bottom - side.Height);
        if (!side.IsVisible)
        {
            side.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; ClosePanel(); } };
            side.Closing += (_, _) =>
            {
                // Hand activation back before Windows chooses the next foreground window.
                if (side.IsActive && _app.IsRunning && _paper.IsVisible && !_paper.IsCollapsed &&
                    _window.IsVisible && _window.IsEnabled && _window.WindowState != WindowState.Minimized)
                    _window.Activate();
            };
            side.Closed += (_, _) => { if (ReferenceEquals(_sideWindow, side)) { _sideWindow = null; side.Content = null; ClosePanel(); } };
            side.Show();
        }
    }

    private void DetachSideWindow()
    {
        if (_sideWindow is not { } side) return;
        _sideWindow = null;
        side.Close();
        side.Content = null;
    }

    private void HideSidePage()
    {
        _window.LocationChanged -= OnSidePlacementChanged;
        _window.SizeChanged -= OnSidePlacementChanged;
        _window.StateChanged -= OnSidePlacementChanged;
        DetachSideWindow();
        Children.Remove(_panel);
        ColumnDefinitions[1].Width = new GridLength(0);
    }

    private Button PrimaryButton(string name, Action? action = null)
    {
        var button = ActionButton(name, action);
        button.FontWeight = FontWeights.SemiBold;
        button.MinHeight = 33;
        button.Margin = new Thickness(0, 5, 0, 0);
        button.SetResourceReference(Control.BackgroundProperty, "CheckBoxActiveBrushKey");
        button.SetResourceReference(Control.ForegroundProperty, "PaperBrushKey");
        return button;
    }

    internal void PreviewImage(int offset, string id)
    {
        CloseImagePreview();
        if (!_app.ImageStore.TryGetAsset(id, out var asset) || asset.NoteId != _paper.Id) return;
        var bitmap = _app.ImageStore.GetBitmapSourceForClipboard(id);
        if (bitmap == null) { Status(Strings.Get("ImageMissing")); return; }
        var anchor = _editor.Document.CreateAnchor(offset);
        anchor.MovementType = AnchorMovementType.AfterInsertion;
        var image = new Image
        {
            Source = bitmap, Stretch = Stretch.Uniform, Margin = new Thickness(6),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            RenderTransformOrigin = new Point(0.5, 0.5), ContextMenu = _editor.CreateImageContextMenu(id, anchor, true)
        };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        var view = new Grid { Focusable = true, ClipToBounds = true, Cursor = Cursors.Hand };
        view.SetResourceReference(BackgroundProperty, "PaperBrushKey");
        view.Children.Add(image);
        var close = ActionButton(T("ClosePreview"), () => CloseImagePreview());
        close.Content = "×"; close.FontSize = 19; close.Width = close.Height = 30;
        close.Margin = new Thickness(5); close.VerticalAlignment = VerticalAlignment.Top; close.HorizontalAlignment = HorizontalAlignment.Right;
        close.SetResourceReference(Control.BackgroundProperty, "PaperBrushKey");
        view.Children.Add(close);
        AttachPreviewGestures(view, image, id);
        SetRowSpan(view, RowDefinitions.Count); SetZIndex(view, 5); Children.Add(view); _previewImage = image;
        view.Focus();
    }

    private void AttachPreviewGestures(Grid view, Image image, string id)
    {
        var transform = new MatrixTransform();
        image.RenderTransform = transform;
        Point last = default;

        static double LimitPan(double offset, double viewport, double scaledImage)
        {
            // Leave a strip of the image in reach even when it is smaller than the viewport.
            var overlap = Math.Min(24, Math.Min(viewport, scaledImage));
            var limit = (viewport + scaledImage) / 2 - overlap;
            return Math.Clamp(offset, -limit, limit);
        }

        void Apply(Matrix matrix)
        {
            matrix.OffsetX = LimitPan(matrix.OffsetX, view.ActualWidth, image.ActualWidth * matrix.M11);
            matrix.OffsetY = LimitPan(matrix.OffsetY, view.ActualHeight, image.ActualHeight * matrix.M22);
            transform.Matrix = matrix;
        }

        view.SizeChanged += (_, _) => Apply(transform.Matrix);
        view.MouseWheel += (_, e) =>
        {
            var matrix = transform.Matrix;
            var zoom = Math.Clamp(matrix.M11 * Math.Pow(1.2, e.Delta / 120.0), 0.25, 8.0);
            var factor = zoom / matrix.M11;
            var point = e.GetPosition(view);
            matrix.ScaleAt(factor, factor, point.X - view.ActualWidth / 2, point.Y - view.ActualHeight / 2);
            Apply(matrix);
            e.Handled = true;
        };
        view.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            if (e.ClickCount == 2) { OpenImage(id); return; }
            last = e.GetPosition(view);
            if (view.CaptureMouse()) view.Cursor = Cursors.SizeAll;
        };
        view.MouseMove += (_, e) =>
        {
            if (!view.IsMouseCaptured) return;
            if (e.LeftButton != MouseButtonState.Pressed) { view.ReleaseMouseCapture(); return; }
            var point = e.GetPosition(view);
            var matrix = transform.Matrix;
            matrix.Translate(point.X - last.X, point.Y - last.Y);
            Apply(matrix);
            last = point;
            e.Handled = true;
        };
        view.MouseLeftButtonUp += (_, e) =>
        {
            if (!view.IsMouseCaptured) return;
            view.ReleaseMouseCapture();
            e.Handled = true;
        };
        view.LostMouseCapture += (_, _) => view.Cursor = Cursors.Hand;
    }

    internal bool CloseImagePreview()
    {
        if (_previewImage == null) return false;
        var view = (Grid)_previewImage.Parent;
        if (view.IsMouseCaptured) view.ReleaseMouseCapture();
        _previewImage.Source = null;
        Children.Remove(view);
        _previewImage = null;
        return true;
    }

    internal void OpenImage(string id)
    {
        try
        {
            var path = _app.ImageStore.PathForOpening(_paper.Id, id);
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
            CloseImagePreview();
        }
        catch (Exception ex) { CloseImagePreview(); Status(ex.Message); }
    }
}
