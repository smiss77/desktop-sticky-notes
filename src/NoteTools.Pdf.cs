using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Microsoft.Win32;

namespace DesktopStickyNotes;

internal sealed partial class NoteTools
{
    private static bool IsPdfFile(string path) => string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase);

    private UIElement PdfPage(ToolPage tool)
    {
        CancellationTokenSource? currentRead = null;
        tool.OnClose = () => currentRead?.Cancel();
        var page = new DockPanel();
        var top = new StackPanel();
        DockPanel.SetDock(top, Dock.Top); page.Children.Add(top);
        var actions = new UniformGrid { Rows = 1 };
        var pick = ActionButton(T("PdfPick"));
        var cancel = ActionButton(Strings.Get("CommonCancel"), () => currentRead?.Cancel());
        var retry = ActionButton(T("PdfRetry"));
        cancel.Visibility = retry.Visibility = Visibility.Collapsed;
        actions.Children.Add(pick); actions.Children.Add(cancel); actions.Children.Add(retry); top.Children.Add(actions);
        var source = Label("", 12);
        source.Margin = new Thickness(3, 4, 3, 0); source.Visibility = Visibility.Collapsed; top.Children.Add(source);
        var info = Label(T("PdfPickHint"), 12, weak: true);
        info.TextWrapping = TextWrapping.Wrap; info.Margin = new Thickness(3, 4, 3, 2);
        AutomationProperties.SetLiveSetting(info, AutomationLiveSetting.Polite); top.Children.Add(info);
        var choices = new StackPanel { Visibility = Visibility.Collapsed };
        var install = PrimaryButton(T("OcrInstall"));
        var skip = ActionButton(T("PdfSkipScans"));
        choices.Children.Add(install); choices.Children.Add(skip); top.Children.Add(choices);
        var result = AddTextResult(page, info, T("PdfResult"), insertSelection: true);
        string? lastPath = null;
        TaskCompletionSource<bool>? scanChoice = null;
        install.Click += (_, _) => scanChoice?.TrySetResult(true);
        skip.Click += (_, _) => scanChoice?.TrySetResult(false);
        pick.Click += (_, _) =>
        {
            var picker = new OpenFileDialog { Title = T("PdfPick"), Filter = "PDF|*.pdf", CheckFileExists = true };
            if (picker.ShowDialog(_sideWindow ?? (Window)_window) == true) _ = ParseAsync(picker.FileName);
        };
        retry.Click += (_, _) => { if (lastPath != null) _ = ParseAsync(lastPath); };
        tool.ReceiveFiles = paths =>
        {
            if (paths.Length == 1 && IsPdfFile(paths[0])) _ = ParseAsync(paths[0]);
            else if (currentRead == null) info.Text = T("PdfOneFile");
        };

        async Task ParseAsync(string path)
        {
            currentRead?.Cancel();
            using var request = new CancellationTokenSource();
            currentRead = request;
            var token = request.Token;
            lastPath = path;
            var name = Path.GetFileName(path);
            cancel.Visibility = Visibility.Visible;
            choices.Visibility = retry.Visibility = Visibility.Collapsed;
            scanChoice = null;
            result.IsReadOnly = true;
            info.Text = Strings.Format("StickyPdfOpening", name);
            NotePdf? pdf = null;
            var current = 0;
            var service = false;
            try
            {
                pdf = await Task.Run(() => NotePdf.Open(path), token);
                var text = new StringBuilder();
                var skipped = 0;
                bool? useOcr = null;
                for (current = 1; current <= pdf.PageCount; current++)
                {
                    token.ThrowIfCancellationRequested();
                    var index = current - 1;
                    info.Text = Strings.Format("StickyPdfProgress", name, current, pdf.PageCount);
                    var part = await Task.Run(() => pdf.ReadText(index), token);
                    token.ThrowIfCancellationRequested();
                    if (part == null)
                    {
                        useOcr ??= await EnableOcrAsync();
                        token.ThrowIfCancellationRequested();
                        if (!useOcr.Value) { skipped++; continue; }
                        info.Text = Strings.Format("StickyPdfScanProgress", name, current, pdf.PageCount);
                        part = await Task.Run(async () =>
                        {
                            var image = pdf.RenderForOcr(index);
                            token.ThrowIfCancellationRequested();
                            return await NoteOcr.RecognizeAsync(image, service, token).ConfigureAwait(false);
                        }, token);
                        token.ThrowIfCancellationRequested();
                    }
                    if (string.IsNullOrWhiteSpace(part)) continue;
                    var gap = text.Length == 0 ? 0 : 2 * Environment.NewLine.Length;
                    if ((long)text.Length + gap + part.Length > NotePdf.MaxTextLength) throw NotePdf.Error("TooLong");
                    if (gap != 0) text.AppendLine().AppendLine();
                    text.Append(part);
                }
                source.Text = name; source.ToolTip = path; source.Visibility = Visibility.Visible;
                // Publish only complete jobs so cancellation or a bad file preserves the user's edits.
                result.Text = text.ToString(); result.ScrollToHome();
                info.Text = skipped > 0 ? Strings.Format("StickyPdfSkipped", pdf.PageCount, skipped)
                    : text.Length == 0 ? T("OcrEmpty") : Strings.Format("StickyPdfDone", pdf.PageCount);
                if (skipped > 0) retry.Visibility = Visibility.Visible;
            }
            catch (Exception) when (token.IsCancellationRequested)
            {
                if (ReferenceEquals(currentRead, request)) { info.Text = T("PdfCancelled"); retry.Visibility = Visibility.Visible; }
            }
            catch (Exception ex)
            {
                var detail = ex is OperationCanceledException ? T("OcrTimedOut") : ex.Message;
                info.Text = current > 0 ? Strings.Format("StickyPdfPageError", name, current, detail) : $"{name} · {detail}";
                retry.Visibility = Visibility.Visible;
            }
            finally
            {
                if (pdf != null) await Task.Run(pdf.Dispose);
                if (ReferenceEquals(currentRead, request))
                {
                    currentRead = null; scanChoice = null;
                    choices.Visibility = cancel.Visibility = Visibility.Collapsed;
                    result.IsReadOnly = result.Text.Length == 0;
                }
            }

            async Task<bool> EnableOcrAsync()
            {
                if (NoteOcr.Installed) return true;
                service = await NoteOcr.HasLocalServiceAsync(token);
                token.ThrowIfCancellationRequested();
                if (service) return true;
                var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                scanChoice = answer;
                info.Text = Strings.Format("StickyPdfNeedsOcr", current);
                choices.Visibility = Visibility.Visible;
                var download = await answer.Task.WaitAsync(token);
                token.ThrowIfCancellationRequested();
                choices.Visibility = Visibility.Collapsed; scanChoice = null;
                if (!download) return false;
                var installing = true;
                var progress = new Progress<int>(percent =>
                {
                    if (installing && !token.IsCancellationRequested)
                        info.Text = percent < 0 ? T("OcrPreparing") : Strings.Format("StickyOcrDownloading", percent);
                });
                info.Text = Strings.Format("StickyOcrDownloading", 0);
                try { await NoteOcr.InstallAsync(progress, token); }
                finally { installing = false; }
                return true;
            }
        }
        return page;
    }
}
