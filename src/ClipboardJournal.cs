using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace DesktopStickyNotes;

internal enum ClipKind { Text, Image, Files }
internal sealed record ClipRecord(Guid Id, DateTimeOffset Time, ClipKind Kind, string Preview, string[]? Files = null);

internal sealed class ClipboardJournal(string directory) : IDisposable
{
    internal const int PageSize = 30;
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private Task _writes = Task.CompletedTask;
    private HwndSource? _source;
    private uint _lastSequence;
    private int _copyRequest;
    private bool _paused;
    private bool _disposed;
    internal string? Error { get; private set; }
    internal event Action? Changed;

    [DllImport("user32.dll")] private static extern bool AddClipboardFormatListener(nint hwnd);
    [DllImport("user32.dll")] private static extern bool RemoveClipboardFormatListener(nint hwnd);
    [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();

    internal void Start(bool paused)
    {
        _source = new HwndSource(new HwndSourceParameters("DesktopStickyNotes Clipboard") { ParentWindow = new IntPtr(-3) });
        _source.AddHook(OnMessage);
        _paused = paused;
        _lastSequence = GetClipboardSequenceNumber();
        if (!AddClipboardFormatListener(_source.Handle)) Error = Strings.Get("StickyClipboardUnavailable");
    }

    internal void Pause(bool value) { _paused = value; _lastSequence = GetClipboardSequenceNumber(); }
    private string Stem(ClipRecord entry) => Path.Combine(directory, entry.Time.UtcDateTime.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), $"{entry.Time.UtcTicks:D19}-{entry.Id:N}");
    internal string Payload(ClipRecord entry) => Stem(entry) + (entry.Kind == ClipKind.Image ? ".png" : ".txt");
    private string Index(ClipRecord entry) => Stem(entry) + ".json";

    internal async Task<bool> CopyToClipboardAsync(ClipRecord entry)
    {
        var request = ++_copyRequest;
        var data = new DataObject();
        switch (entry.Kind)
        {
            case ClipKind.Text:
                data.SetText(await File.ReadAllTextAsync(Payload(entry)), TextDataFormat.UnicodeText);
                break;
            case ClipKind.Image:
                using (var png = new MemoryStream(await File.ReadAllBytesAsync(Payload(entry)), writable: false))
                {
                    var bitmap = await Task.Run(() =>
                    {
                        var image = new BitmapImage();
                        image.BeginInit();
                        image.CacheOption = BitmapCacheOption.OnLoad;
                        image.StreamSource = png;
                        image.EndInit();
                        image.Freeze();
                        return image;
                    });
                    png.Position = 0;
                    data.SetData("PNG", png, autoConvert: false);
                    data.SetImage(bitmap);
                    return Publish();
                }
            case ClipKind.Files when entry.Files is { Length: > 0 } paths:
                data.SetData(DataFormats.FileDrop, paths);
                break;
            default:
                throw new InvalidDataException();
        }
        return Publish();

        bool Publish()
        {
            // A slower image read must not replace a later selection on the clipboard.
            if (request != _copyRequest || _disposed) return false;
            Clipboard.SetDataObject(data, copy: true);
            return true;
        }
    }

    private IEnumerable<string> IndexFiles(bool oldestFirst = false)
    {
        if (!Directory.Exists(directory)) return [];
        IOrderedEnumerable<string> Sort(IEnumerable<string> paths) => oldestFirst
            ? paths.Order(StringComparer.Ordinal)
            : paths.OrderDescending(StringComparer.Ordinal);
        return Sort(Directory.EnumerateDirectories(directory, "????-??-??"))
            .SelectMany(day => Sort(Directory.EnumerateFiles(day, "*.json")));
    }

    internal ClipRecord[] ReadPage(int page, string query = "", CancellationToken token = default,
        bool oldestFirst = false, int pageSize = PageSize)
    {
        var result = new List<ClipRecord>();
        var skip = (long)Math.Max(0, page) * pageSize;
        foreach (var path in IndexFiles(oldestFirst))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var item = JsonSerializer.Deserialize<ClipRecord>(File.ReadAllBytes(path));
                if (item?.Preview == null || !Enum.IsDefined(item.Kind) ||
                    (item.Kind == ClipKind.Files && item.Files is not { Length: > 0 }) ||
                    item.Files?.Any(string.IsNullOrWhiteSpace) == true ||
                    !string.Equals(Index(item), path, StringComparison.OrdinalIgnoreCase) || !Matches(item, query, token)) continue;
                if (skip > 0) { skip--; continue; }
                result.Add(item);
                if (result.Count > pageSize) break;
            }
            catch (FileNotFoundException) { }
            catch (JsonException) { /* A damaged event does not hide the other copies. */ }
        }
        return result.ToArray();
    }

    private bool Matches(ClipRecord item, string query, CancellationToken token)
    {
        if (query.Length == 0 || item.Preview.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            item.Files?.Any(p => p.Contains(query, StringComparison.OrdinalIgnoreCase)) == true) return true;
        if (item.Kind != ClipKind.Text) return false;
        using var reader = File.OpenText(Payload(item));
        var buffer = new char[4096 + query.Length - 1];
        int carry = 0, read;
        while ((read = reader.Read(buffer, carry, buffer.Length - carry)) > 0)
        {
            token.ThrowIfCancellationRequested();
            var length = carry + read;
            if (buffer.AsSpan(0, length).Contains(query, StringComparison.OrdinalIgnoreCase)) return true;
            carry = Math.Min(query.Length - 1, length);
            Array.Copy(buffer, length - carry, buffer, 0, carry);
        }
        return false;
    }

    private nint OnMessage(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == 0x031D && !_paused && !_disposed)
        {
            var sequence = GetClipboardSequenceNumber();
            if (sequence != _lastSequence)
            {
                _lastSequence = sequence;
                Capture(sequence, DateTimeOffset.Now);
            }
        }
        return 0;
    }

    private async void Capture(uint sequence, DateTimeOffset time)
    {
        for (int attempt = 0; attempt < 5; attempt++)
        {
            if (_disposed || _paused || sequence != GetClipboardSequenceNumber()) return;
            try
            {
                var data = Clipboard.GetDataObject();
                if (data == null) throw new ExternalException();
                Record(data, time);
                return;
            }
            catch (ExternalException) { await Task.Delay(24 * (attempt + 1)); }
            catch (Exception ex) { Report(ex); return; }
        }
        if (!_disposed && !_paused && sequence == GetClipboardSequenceNumber()) Report(new IOException(Strings.Get("StickyClipboardUnavailable")));
    }

    internal void Record(IDataObject data, DateTimeOffset time)
    {
        if (_paused || _disposed) return;
        if (data.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing", false)) return;
        const string historyFlag = "CanIncludeInClipboardHistory";
        if (data.GetDataPresent(historyFlag, false) && !AllowsHistory(data.GetData(historyFlag, false))) return;
        var id = Guid.NewGuid();
        if (data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } paths)
        {
            Save(new(id, time, ClipKind.Files, string.Join(" · ", paths.Take(3).Select(Path.GetFileName)), paths));
        }
        else if (data.GetData(DataFormats.UnicodeText) is string { Length: > 0 } text)
        {
            var preview = text[..Math.Min(160, text.Length)].ReplaceLineEndings(" ");
            Save(new(id, time, ClipKind.Text, preview), path => File.WriteAllText(path, text));
        }
        else if (MarkdownTextBox.TryGetBitmapSource(data, out var image, out var repair) && image != null)
        {
            // A frozen BitmapFrame can still refer to its STA decoder. Detach the pixels before encoding on a worker.
            var pixels = new WriteableBitmap(image);
            pixels.Freeze();
            Save(new(id, time, ClipKind.Image, $"{image.PixelWidth} × {image.PixelHeight}"), path =>
            {
                using var stream = File.Create(path);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(repair ? NoteImageStore.NormalizeVacuousAlpha(pixels) : pixels));
                encoder.Save(stream);
            });
        }
    }

    // Windows uses a little-endian DWORD. A present but unreadable flag cannot grant permission.
    private static bool AllowsHistory(object? flag)
    {
        if (flag is byte[] bytes) return bytes is [1, 0, 0, 0, ..];
        if (flag is not Stream { CanRead: true, CanSeek: true } stream) return flag is 1 or 1u;
        var position = stream.Position;
        try
        {
            stream.Position = 0;
            Span<byte> value = stackalloc byte[sizeof(uint)];
            return stream.ReadAtLeast(value, value.Length, throwOnEndOfStream: false) == value.Length && value is [1, 0, 0, 0];
        }
        finally { stream.Position = position; }
    }

    private void Save(ClipRecord entry, Action<string>? writePayload = null) => _ = Enqueue(() =>
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Index(entry))!);
        try
        {
            writePayload?.Invoke(Payload(entry));
            DurableAtomicFileWriter.Shared.Write(Index(entry), JsonSerializer.SerializeToUtf8Bytes(entry));
        }
        catch
        {
            File.Delete(Payload(entry));
            throw;
        }
    });

    internal Task ClearAsync() => Enqueue(() =>
    {
        foreach (var path in IndexFiles())
        {
            File.Delete(Path.ChangeExtension(path, ".txt"));
            File.Delete(Path.ChangeExtension(path, ".png"));
            File.Delete(path);
        }
    });

    // All calls originate on the dispatcher. Disk writes and image encoding run in copy order.
    private Task Enqueue(Action action) => _writes = _writes.ContinueWith(_ =>
    {
        try { action(); }
        catch (Exception ex) { Report(ex); }
        _dispatcher.BeginInvoke(() => Changed?.Invoke());
    }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);

    private void Report(Exception ex) => _dispatcher.BeginInvoke(() => { Error = ex.Message; Changed?.Invoke(); });

    public void Dispose()
    {
        _disposed = true;
        if (_source != null) { RemoveClipboardFormatListener(_source.Handle); _source.Dispose(); _source = null; }
        _writes.GetAwaiter().GetResult();
    }
}
