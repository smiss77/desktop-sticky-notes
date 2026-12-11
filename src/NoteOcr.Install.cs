using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using SharpCompress.Archives.SevenZip;

namespace DesktopStickyNotes;

internal static partial class NoteOcr
{
    private const string PackageUrl = "https://github.com/hiroi-sora/Umi-OCR_plugins/releases/download/2.0.0/win7_x64_RapidOCR-json.7z";
    private const string PackageHash = "2905A3763B16ACAF72B69DED839518C702D011F31AA2D6C2060F9805F5646EFA";
    private const int PackageSize = 64182469;
    private const string EngineName = "RapidOCR-json.exe";
    private const string DetectionModel = "ch_PP-OCRv3_det_infer.onnx";
    private const string AngleModel = "ch_ppocr_mobile_v2.0_cls_infer.onnx";
    private const string ReadingModel = "rec_ch_PP-OCRv4_infer.onnx";
    private const string DictionaryName = "dict_chinese.txt";
    private static readonly string EngineDirectory = Path.Combine(AppContext.BaseDirectory, "native", "umi-ocr", "rapid-2.0.0");
    private static readonly string ReadyFile = Path.Combine(EngineDirectory, "installed");
    private static readonly string[] EngineFiles = [EngineName, "models/" + DetectionModel, "models/" + AngleModel, "models/" + ReadingModel, "models/" + DictionaryName];
    private static readonly HttpClient Downloader = new();
    private static readonly SemaphoreSlim InstallGate = new(1);
    private static readonly CancellationTokenSource Lifetime = new();

    internal static bool Installed => File.Exists(ReadyFile) && EngineFiles.All(name => File.Exists(Path.Combine(EngineDirectory, name)));

    internal static async Task InstallAsync(IProgress<int> progress, CancellationToken cancellation)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation, Lifetime.Token);
        timeout.CancelAfter(TimeSpan.FromMinutes(12));
        var token = timeout.Token;
        await InstallGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (Installed) return;
            Directory.CreateDirectory(Path.Combine(EngineDirectory, "models"));
            File.Delete(ReadyFile);
            var archivePath = Path.Combine(EngineDirectory, "download.part");
            using var archive = new FileStream(archivePath, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
            await DownloadPackageAsync(archive, progress, token).ConfigureAwait(false);
            progress.Report(-1);
            archive.Position = 0;
            if (Convert.ToHexString(await SHA256.HashDataAsync(archive, token).ConfigureAwait(false)) != PackageHash)
                throw new InvalidDataException(Strings.Get("StickyDownloadInvalid"));
            archive.Position = 0;
            await Task.Run(() => ExtractEngine(archive, token), token).ConfigureAwait(false);
            // All verified files must be published before other notes may start the engine.
            File.WriteAllText(ReadyFile, PackageHash);
        }
        finally { InstallGate.Release(); }
    }

    private static void ExtractEngine(Stream input, CancellationToken token)
    {
        using var archive = SevenZipArchive.OpenArchive(input);
        using var reader = archive.ExtractAllEntries();
        var expected = EngineFiles.ToDictionary(name => "win7_x64_RapidOCR-json/" + name, StringComparer.Ordinal);
        while (reader.MoveToNextEntry())
        {
            token.ThrowIfCancellationRequested();
            if (!expected.Remove(reader.Entry.Key?.Replace('\\', '/') ?? "", out var name)) continue;
            var target = Path.Combine(EngineDirectory, name);
            var staging = target + ".part";
            try
            {
                using (var entry = reader.OpenEntryStream())
                using (var output = File.Create(staging)) entry.CopyTo(output);
                token.ThrowIfCancellationRequested();
                File.Move(staging, target, overwrite: true);
            }
            finally { File.Delete(staging); }
        }
        if (expected.Count != 0) throw new InvalidDataException(Strings.Get("StickyDownloadInvalid"));
    }

    private static async Task DownloadPackageAsync(Stream output, IProgress<int> progress, CancellationToken token)
    {
        using var response = await Downloader.GetAsync(PackageUrl, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        var buffer = new byte[81920];
        var reported = -1;
        int count;
        while ((count = await input.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
        {
            if (output.Position + count > PackageSize) throw new InvalidDataException(Strings.Get("StickyDownloadInvalid"));
            await output.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
            var percent = (int)(output.Position * 100 / PackageSize);
            if (percent != reported) { reported = percent; progress.Report(percent); }
        }
        if (output.Length != PackageSize) throw new InvalidDataException(Strings.Get("StickyDownloadInvalid"));
    }
}
