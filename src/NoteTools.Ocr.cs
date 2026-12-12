using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace DesktopStickyNotes;

internal sealed partial class NoteTools
{
    private TextBox AddTextResult(DockPanel page, TextBlock info, string title, string? notice = null, bool insertSelection = false)
    {
        var bottom = new StackPanel();
        if (notice != null)
        {
            var hint = Label(notice, 11, weak: true);
            hint.TextWrapping = TextWrapping.Wrap; hint.Margin = new Thickness(3, 5, 3, 3);
            bottom.Children.Add(hint);
        }
        var actions = new UniformGrid { Columns = 2 };
        var copy = ActionButton(Strings.Get("MenuCopy"));
        var insert = PrimaryButton(T("OcrImport")); insert.Margin = new Thickness(3, 0, 0, 0);
        copy.IsEnabled = insert.IsEnabled = false;
        actions.Children.Add(copy); actions.Children.Add(insert); bottom.Children.Add(actions);
        DockPanel.SetDock(bottom, Dock.Bottom); page.Children.Add(bottom);
        var result = new TextBox { IsReadOnly = true, FontFamily = AppTypography.UiFontFamily, FontSize = 14, Padding = new Thickness(5),
            Margin = new Thickness(0, 4, 0, 0), AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Background = Brushes.Transparent };
        result.SetResourceReference(Control.ForegroundProperty, "TextBrushKey");
        result.SetResourceReference(TextBox.CaretBrushProperty, "TextBrushKey");
        result.SetResourceReference(Control.BorderBrushProperty, "TitleBarDividerBrushKey");
        AutomationProperties.SetName(result, title);
        page.Children.Add(result);
        result.TextChanged += (_, _) => copy.IsEnabled = insert.IsEnabled = !string.IsNullOrWhiteSpace(result.Text);
        string SelectedOrAll() => result.SelectionLength > 0 ? result.SelectedText : result.Text;
        copy.Click += (_, _) =>
        {
            try { Clipboard.SetText(SelectedOrAll()); info.Text = T("OcrCopied"); }
            catch (Exception ex) { info.Text = ex.Message; }
        };
        insert.Click += (_, _) =>
        {
            var text = insertSelection ? SelectedOrAll() : result.Text;
            _window.Activate(); _edit();
            if (_editor.InsertToolText(text, atCaret: true)) info.Text = T("OcrImported");
            _editor.Focus();
        };
        return result;
    }

    private UIElement ImageToTextPage(ToolPage tool, string? imageId)
    {
        var lifetime = new CancellationTokenSource();
        var token = lifetime.Token;
        tool.OnClose = () => { lifetime.Cancel(); lifetime.Dispose(); };
        Func<byte[]>? pendingLoad = null;
        string? imageName = null;
        byte[]? image = null;
        var busy = false;
        var service = false;
        var ready = false;
        var page = new DockPanel();
        var top = new StackPanel();
        DockPanel.SetDock(top, Dock.Top); page.Children.Add(top);
        var sources = new UniformGrid { Columns = 2 };
        var pick = ActionButton(T("OcrPick"));
        var paste = ActionButton(T("OcrPaste"));
        sources.Children.Add(pick); sources.Children.Add(paste); top.Children.Add(sources);
        var source = Label("", 12);
        source.Margin = new Thickness(3, 4, 3, 0);
        source.Visibility = Visibility.Collapsed;
        top.Children.Add(source);
        var info = Label("", 12, weak: true);
        info.TextWrapping = TextWrapping.Wrap; info.Margin = new Thickness(3, 5, 3, 2);
        AutomationProperties.SetLiveSetting(info, AutomationLiveSetting.Polite);
        top.Children.Add(info);
        var install = PrimaryButton(T("OcrInstall"));
        var retry = ActionButton(T("OcrRetry"));
        install.Visibility = retry.Visibility = Visibility.Collapsed;
        top.Children.Add(install); top.Children.Add(retry);
        var result = AddTextResult(page, info, T("OcrResult"), T("OcrNotice"));

        void ShowSource()
        {
            source.Text = imageName; source.ToolTip = imageName; source.Visibility = Visibility.Visible;
        }

        void SelectImage(Func<byte[]> load, string name)
        {
            if (busy || token.IsCancellationRequested) return;
            pendingLoad = load; imageName = name; image = null;
            _ = RunAsync();
        }

        async Task RunAsync(bool download = false)
        {
            if (busy || token.IsCancellationRequested) return;
            busy = true;
            sources.IsEnabled = install.IsEnabled = result.IsEnabled = false;
            retry.Visibility = Visibility.Collapsed;
            try
            {
                if (pendingLoad != null)
                {
                    image = await Task.Run(pendingLoad, token);
                    token.ThrowIfCancellationRequested();
                    pendingLoad = null;
                    if (result.Text.Length == 0) ShowSource();
                }
                if (!NoteOcr.Installed && !service)
                {
                    info.Text = T("OcrChecking");
                    service = await NoteOcr.HasLocalServiceAsync(token);
                    token.ThrowIfCancellationRequested();
                }
                ready = service || NoteOcr.Installed;
                if (!ready && download)
                {
                    info.Text = Strings.Format("StickyOcrDownloading", 0);
                    var progress = new Progress<int>(percent =>
                    {
                        if (!token.IsCancellationRequested && !ready) info.Text = percent < 0 ? T("OcrPreparing") : Strings.Format("StickyOcrDownloading", percent);
                    });
                    await NoteOcr.InstallAsync(progress, token);
                    token.ThrowIfCancellationRequested();
                    ready = true;
                }
                install.Visibility = ready ? Visibility.Collapsed : Visibility.Visible;
                if (!ready) { info.Text = T("OcrNeedsPlugin"); return; }
                if (image == null) { info.Text = T("OcrPickHint"); return; }
                info.Text = T("OcrReading");
                var input = image;
                var text = await Task.Run(() => NoteOcr.RecognizeAsync(input, service, token), token);
                token.ThrowIfCancellationRequested();
                ShowSource();
                result.Text = text; result.IsReadOnly = string.IsNullOrWhiteSpace(text);
                info.Text = result.IsReadOnly ? T("OcrEmpty") : T("OcrResult");
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex)
            {
                if (token.IsCancellationRequested) return;
                var message = ex is OperationCanceledException ? T("OcrTimedOut") : ex.Message;
                info.Text = imageName == null ? message : $"{imageName} · {message}";
                if (pendingLoad == null)
                {
                    service = false;
                    ready = NoteOcr.Installed;
                    install.Visibility = ready ? Visibility.Collapsed : Visibility.Visible;
                }
                if (pendingLoad != null || (image != null && (!download || ready))) retry.Visibility = Visibility.Visible;
            }
            finally { busy = false; if (!token.IsCancellationRequested) sources.IsEnabled = install.IsEnabled = result.IsEnabled = true; }
        }
        void LoadFile(string[] paths)
        {
            if (busy) return;
            if (paths.Length != 1 || !NoteImageStore.IsSupportedImageFile(paths[0])) { info.Text = T("OcrOneImage"); return; }
            SelectImage(() => ReadOcrFile(paths[0]), Path.GetFileName(paths[0]));
        }
        bool PasteImage()
        {
            if (busy) return false;
            try
            {
                var data = Clipboard.GetDataObject();
                if (data?.GetData(DataFormats.FileDrop) is string[] paths) { LoadFile(paths); return true; }
                if (data == null || !MarkdownTextBox.TryGetBitmapSource(data, out var bitmap, out var repair) || bitmap == null) return false;
                CheckOcrDimensions(bitmap);
                var pixels = new WriteableBitmap(bitmap); pixels.Freeze();
                SelectImage(() => NoteImageStore.EncodePng(repair ? NoteImageStore.NormalizeVacuousAlpha(pixels) : pixels), T("OcrClipboard"));
                return true;
            }
            catch (Exception ex) { info.Text = ex.Message; return true; }
        }
        tool.ReceiveFiles = LoadFile;
        pick.Click += (_, _) =>
        {
            var picker = new OpenFileDialog { Title = T("OcrPick"), Filter = Strings.Get("ImageFileDialogFilter"), CheckFileExists = true };
            if (picker.ShowDialog(_sideWindow ?? (Window)_window) == true) LoadFile(picker.FileNames);
        };
        paste.Click += (_, _) => { if (!PasteImage()) info.Text = T("OcrNoClipboard"); };
        page.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control && PasteImage()) e.Handled = true;
        };
        install.Click += (_, _) => _ = RunAsync(download: true);
        retry.Click += (_, _) => _ = RunAsync();
        if (imageId == null) _ = RunAsync();
        else SelectImage(() => PrepareOcrImage(_app.ImageStore.ReadImageForOcr(_paper.Id, imageId)), T("OcrNoteImage"));
        return page;
    }

    private static byte[] ReadOcrFile(string path)
    {
        using var file = File.OpenRead(path);
        if (file.Length > NoteImageStore.MaxInputImageBytes)
            throw new InvalidDataException(Strings.Format("ImageImportSourceTooLarge", NoteImageStore.MaxInputImageBytes / 1024 / 1024));
        var bytes = new byte[checked((int)file.Length)];
        file.ReadExactly(bytes);
        return PrepareOcrImage(bytes);
    }

    private static byte[] PrepareOcrImage(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        var frame = BitmapFrame.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.OnDemand);
        CheckOcrDimensions(frame);
        // Rapid accepts PNG and JPEG directly. WPF supplies the first frame for the other note image formats.
        return bytes is [0x89, 0x50, 0x4e, 0x47, ..] or [0xff, 0xd8, ..] ? bytes : NoteImageStore.EncodePng(frame);
    }

    private static void CheckOcrDimensions(BitmapSource bitmap)
    {
        if ((long)bitmap.PixelWidth * bitmap.PixelHeight > 32_000_000) throw new InvalidDataException(T("OcrTooLarge"));
    }
}
