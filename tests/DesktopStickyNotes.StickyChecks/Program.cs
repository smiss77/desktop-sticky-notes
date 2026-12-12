using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DesktopStickyNotes;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        var temp = Directory.CreateTempSubdirectory("DesktopStickyNotes-StickyChecks-");
        try
        {
            CheckCalculator();
            CheckToolChanges();
            CheckScriptMarkers();
            CheckPdf(temp.FullName);
            Require(NoteOcr.ResultText("""{"code":101,"data":"No text"}""").Length == 0, "empty OCR image");
            Require(NoteOcr.ResultText("""{"code":100,"data":"first\nsecond"}""") == "first" + Environment.NewLine + "second", "Umi text response");
            const string rapid = """{"code":100,"data":[{"box":[[5,20]],"text":"第二行"},{"box":[[4,2]],"text":"first"}]}""";
            Require(NoteOcr.ResultText(rapid) == "first" + Environment.NewLine + "第二行", "Rapid reading order and Unicode");
            var image = BitmapSource.Create(2, 1, 96, 96, PixelFormats.Bgr32, null, new byte[] { 30, 90, 160, 0, 0, 30, 100, 0 }, 8);
            image.Freeze();
            CheckNote(temp.FullName, image);
            CheckImageCompression(temp.FullName);
            CheckJournal(temp.FullName, image);
            CheckHistoryPolicy(temp.FullName);
            Console.WriteLine("PASS arithmetic, mixed note, moved original, restore, attachments, ink, clipboard images/files/repeats/pause/paging/clear/privacy/damaged history");
        }
        finally { temp.Delete(recursive: true); }
    }

    private static void Require(bool value, string reason) { if (!value) throw new InvalidOperationException(reason); }

    private static void CheckToolChanges()
    {
        Require(NoteTools.PlanToolChange(null, "Draw", false, true, false) == NoteTools.ToolChange.Open, "first tool");
        Require(NoteTools.PlanToolChange("Draw", "History", true, true, false) == NoteTools.ToolChange.Open, "switch tool");
        Require(NoteTools.PlanToolChange("Draw", "Draw", true, true, false) == NoteTools.ToolChange.Close, "toggle visible tool");
        Require(NoteTools.PlanToolChange("ParsePdf", "ParsePdf", true, false, false) == NoteTools.ToolChange.Keep, "reuse PDF results");
        Require(NoteTools.PlanToolChange("ParsePdf", "ParsePdf", false, false, false) == NoteTools.ToolChange.Restore, "restore hidden PDF results");
        Require(NoteTools.PlanToolChange("Draw", "Draw", false, false, true) == NoteTools.ToolChange.Open, "edit a different image");
    }

    private static void CheckScriptMarkers()
    {
        Require(!ScriptRuntime.TryParse("note\n!p", out _), "only first line can be a script marker");
        Require(ScriptRuntime.TryParse("!PF title\r\n  one\r\n    two", out var multi) &&
            multi.UsePersistentProcess && multi.Engine == "auto" && multi.Script == "one" + Environment.NewLine + "  two", "persistent script indentation");
        Require(ScriptRuntime.TryParse("!ps7\ntext", out var single) && single.Engine == "pwsh" && !single.UsePersistentProcess && single.Script == "text", "one-shot marker");
        Require(ScriptRuntime.TryParse("!winps", out var empty) && empty.Engine == "powershell" && empty.Script.Length == 0, "empty script");
        const string path = @"C:\测试 目录\Ben's note.ps1";
        var command = ScriptRuntime.PersistentScriptCommand(path);
        Require(command.All(char.IsAscii) && System.Text.Encoding.Unicode.GetString(Convert.FromBase64String(command.Split('\'')[1])) == path,
            "persistent script path survives non-UTF8 console input");
    }

    private static void CheckPdf(string root)
    {
        var path = Path.Combine(root, "测试 文档.PDF");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "fixtures", "pdf-mixed.pdf"), path);
        using var pdf = NotePdf.Open(path);
        Require(pdf.PageCount == 4 && pdf.ReadText(0) == "TEXT LAYER 040", "embedded PDF text");
        Require(pdf.ReadText(1) == null && pdf.ReadText(2) == "" && pdf.ReadText(3) == "FINAL TEXT PAGE", "scan, blank and trailing text page");
        using var stream = new MemoryStream(pdf.RenderForOcr(1));
        var bitmap = new FormatConvertedBitmap(BitmapFrame.Create(stream), PixelFormats.Gray8, null, 0);
        var pixels = new byte[bitmap.PixelWidth * bitmap.PixelHeight];
        bitmap.CopyPixels(pixels, bitmap.PixelWidth, 0);
        Require(bitmap.PixelWidth <= 2048 && pixels.Any(p => p < 64) && pixels.Any(p => p > 240), "scanned PDF rendered with ink on white");
    }

    private static void CheckCalculator()
    {
        var standard = NoteTools.CalculatorLayout();
        var scientific = NoteTools.CalculatorLayout(scientific: true);
        Require(standard.Columns == 4 && standard.Keys.Length == 16 &&
            standard.Keys.ToHashSet().SetEquals("0123456789.÷×−+%".Select(key => key.ToString())), "standard keypad by default");
        Require(scientific.Columns == 6 && scientific.Keys.Length == 42 && scientific.Keys.Distinct().Count() == 42 &&
            standard.Keys.All(scientific.Keys.Contains) && scientific.Keys.Contains("sin"), "full scientific keypad");
        Require(NoteCalculator.TryCalculate("12.5×8−20÷2+50%", out var total) && total == "90.5", "standard keypad operators");
        Require(NoteCalculator.UsesAngleUnit("2+ASIN （1）") && NoteCalculator.UsesAngleUnit("tan(30)") &&
            !NoteCalculator.UsesAngleUnit("sinh(1)+2"), "only angle-dependent functions need the unit in standard mode");
        foreach (var (text, answer) in new[] { ("(18 + 6) × 2.5", "60"), ("0.1+0.2", "0.3"), ("-20*15%", "-3"), ("10 - 6 ÷ (-2)", "13") })
            Require(NoteCalculator.TryCalculate(text, out var result) && result == answer, text);
        foreach (var (formula, expected, radians) in new[]
        {
            ("sin(30)", "0.5", false), ("sin(π/2)", "1", true), ("asin(1)", "90", false),
            ("(sqrt(81)+cbrt(8)) mod 6", "5", false), ("5!+2^-2", "120.25", false),
            ("ln(e)+log(100)+cosh(0)", "4", false)
        })
            Require(NoteCalculator.TryCalculate(formula, out var result, radians) && result == expected, formula);
        Require(!NoteCalculator.TryCalculate("tan(π/2)", out _, radians: true), "undefined tangent in radians");
        foreach (var invalid in new[] { "1/0", "0..4", "(2+3", "2 3", "1+", "1e999", "exec()" })
            Require(!NoteCalculator.TryCalculate(invalid, out _), invalid);
    }

    private static void CheckNote(string root, BitmapSource image)
    {
        var stateStore = new StateStore(root, DurableAtomicFileWriter.Shared);
        File.WriteAllText(stateStore.FilePath, "{\"papers\":[{\"type\":\"note\",\"content\":\"meeting\"}]}");
        var state = stateStore.Load();
        var note = state.Papers.Single();
        Require(note.Attachments.Count == 0 && note.SketchInk == null && note.Content == "meeting", "3.40 import");
        Require(!note.HideNoteToolbars, "existing notes open with toolbars");
        note.HideNoteToolbars = true;
        var file = Path.Combine(root, "附件 1.pdf");
        var original = "%PDF-1.4\nDesktopStickyNotes attachment roundtrip\n%%EOF"u8.ToArray();
        File.WriteAllBytes(file, original);
        var attachment = NoteAttachment.ImportAsync(root, file, default).GetAwaiter().GetResult();
        note.Attachments.Add(attachment);
        var duplicate = NoteAttachment.ImportAsync(root, file, default).GetAwaiter().GetResult();
        Require(attachment.StoredPath(root) != duplicate.StoredPath(root), "same filename collision");
        File.Move(file, file + ".moved");
        using (var images = new NoteImageStore(Path.Combine(root, "note-assets.lmdb")))
        {
            images.Load();
            var asset = images.ImportBitmapSource(note.Id, image);
            note.Content += Environment.NewLine + MarkdownImageReferences.CreateReference(asset.Id);
        }
        var strokes = new StrokeCollection { new Stroke(new StylusPointCollection { new StylusPoint(1, 1), new StylusPoint(35, 70) }) };
        using var ink = new MemoryStream(); strokes.Save(ink); note.SketchInk = Convert.ToBase64String(ink.ToArray());
        note.OnDesktop = true;
        stateStore.SaveJsonSync(stateStore.SerializeState(state), 1);
        var restored = new StateStore(root, DurableAtomicFileWriter.Shared).Load().Papers.Single();
        Require(restored.OnDesktop && restored.Content.StartsWith("meeting"), "note restore");
        Require(restored.HideNoteToolbars, "note remembers hidden toolbars");
        Require(File.ReadAllBytes(restored.Attachments.Single().StoredPath(root)).SequenceEqual(original), "PDF copy after moving original");
        using var input = new MemoryStream(Convert.FromBase64String(restored.SketchInk!));
        Require(new StrokeCollection(input).Single().StylusPoints.Count == 2, "ink restore");
        using var reopened = new NoteImageStore(Path.Combine(root, "note-assets.lmdb"));
        reopened.Load();
        var id = MarkdownImageReferences.CollectImageIds(restored.Content).Single();
        Require(reopened.GetBitmapSourceForClipboard(id)?.PixelWidth == 2, "independent image restore");
        Require(reopened.GetBitmapSource(id, targetPixelWidth: 1)?.PixelWidth == 2, "a narrow image should use its original pixels");
        var kept = new HashSet<string>();
        Require(stateStore.TryCollectProtectedImageIds(state, out _, kept), "attachment protection");
        NoteAttachment.CollectUnused(root, kept);
        Require(File.Exists(attachment.StoredPath(root)) && !File.Exists(duplicate.StoredPath(root)), "file collection");
    }

    private static void CheckImageCompression(string root)
    {
        const int width = 3072, height = 48, stride = width * 3;
        var pixels = new byte[stride * height];
        new Random(7).NextBytes(pixels);
        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr24, null, pixels, stride);
        var file = Path.Combine(root, "wide.png");
        File.WriteAllBytes(file, NoteImageStore.EncodePng(bitmap));
        using var store = new NoteImageStore(Path.Combine(root, "compression.lmdb"));
        store.Load();
        var fromFile = store.ImportImageFiles("note", [file]).Single();
        var fromClipboard = store.ImportBitmapSource("note", bitmap);
        foreach (var asset in new[] { fromFile, fromClipboard })
            Require(asset.Width == 2048 && asset.Height == 32 && asset.Mime == "image/png" && asset.ByteLength < new FileInfo(file).Length,
                "automatic compression must shrink file and clipboard images");
    }

    private static void CheckHistoryPolicy(string root)
    {
        var dir = Path.Combine(root, "history-policy");
        using var permission = new MemoryStream(new byte[] { 1, 0, 0, 0, 0, 0, 0, 0 }) { Position = 3 };
        using (var journal = new ClipboardJournal(dir))
        {
            foreach (var (flag, text) in new (object, string)[]
            {
                (new byte[4], "private bytes"), (new MemoryStream(new byte[4]), "private stream"),
                (0, "private integer"), (0u, "private DWORD"),
                (new byte[] { 1, 1, 0, 0 }, "invalid flag"), (new byte[] { 1 }, "incomplete flag"),
                (new byte[] { 1, 0, 0, 0 }, "public bytes"), (permission, "public stream"), (1u, "public DWORD")
            })
            {
                var data = new DataObject(DataFormats.UnicodeText, text);
                data.SetData("CanIncludeInClipboardHistory", flag, autoConvert: false);
                journal.Record(data, DateTimeOffset.Now);
            }
        }
        using var reader = new ClipboardJournal(dir);
        Require(reader.ReadPage(0).Select(e => e.Preview).Order().SequenceEqual(new[] { "public bytes", "public DWORD", "public stream" }.Order()),
            "only explicitly permitted clipboard data should be saved");
        Require(Directory.GetFiles(dir, "*.txt", SearchOption.AllDirectories).Length == 3, "unexpected clipboard payload on disk");
        Require(permission.Position == 3, "reading the history flag moved the source stream");
    }

    private static void CheckJournal(string root, BitmapSource image)
    {
        var dir = Path.Combine(root, "clipboard-history"); var now = DateTimeOffset.Now;
        var journal = new ClipboardJournal(dir);
        for (int i = 0; i < 31; i++) journal.Record(new DataObject(DataFormats.UnicodeText, i == 1 ? "B" : "A"), now.AddSeconds(i));
        var bitmap = new DataObject(); ClipboardHelper.AddImageFormats(bitmap, image);
        Require(MarkdownTextBox.TryGetBitmapSource(bitmap, out _, out _), "clipboard bitmap decoder");
        journal.Record(bitmap, now.AddSeconds(32));
        journal.Record(new DataObject(DataFormats.FileDrop, new[] { Path.Combine(root, "demo.pdf") }), now.AddSeconds(33));
        journal.Pause(true);
        journal.Record(new DataObject(DataFormats.UnicodeText, "not retained"), now.AddSeconds(34));
        journal.Pause(false);
        var excluded = new DataObject(DataFormats.UnicodeText, "private"); excluded.SetData("ExcludeClipboardContentFromMonitorProcessing", new byte[] { 1 });
        journal.Record(excluded, now.AddSeconds(35));
        journal.Dispose();
        System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        Require(journal.Error == null, journal.Error ?? "journal error");
        using var restored = new ClipboardJournal(dir);
        var entries = restored.ReadPage(0).Take(ClipboardJournal.PageSize).Concat(restored.ReadPage(1)).Reverse().ToArray();
        Require(entries.Length == 33 && entries.Select(x => x.Id).Distinct().Count() == 33,
            $"Expected 33 events, read {entries.Length}, found {Directory.GetFiles(dir, "*.json", SearchOption.AllDirectories).Length} saved indexes. Types: {string.Join(',', entries.GroupBy(e => e.Kind).Select(g => $"{g.Key}={g.Count()}"))}");
        Require(string.Concat(entries.Take(3).Select(x => File.ReadAllText(restored.Payload(x)))) == "ABA", "copy order");
        Require(entries[2].Time - entries[0].Time == TimeSpan.FromSeconds(2), "copy time");
        Require(entries[^1].Kind == ClipKind.Files && entries[^1].Files![0].EndsWith("demo.pdf"), "file history");
        Require(entries[^2].Kind == ClipKind.Image && File.ReadAllBytes(restored.Payload(entries[^2])).Take(4).SequenceEqual(new byte[] { 137, 80, 78, 71 }), "image history");
        foreach (var damaged in new[] { entries[2] with { Preview = null! }, entries[^1] with { Files = [null!] } })
            File.WriteAllBytes(Path.ChangeExtension(restored.Payload(damaged), ".json"), JsonSerializer.SerializeToUtf8Bytes(damaged));
        Require(restored.ReadPage(0, "B").Single().Id == entries[1].Id, "a damaged record hid a valid search result");
        Require(restored.ReadPage(0, pageSize: 40).Length == 31, "a damaged record appeared in history");
        restored.ClearAsync().GetAwaiter().GetResult();
        Require(!Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Any(), "history clearing");
    }
}
