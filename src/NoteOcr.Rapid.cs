using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;

namespace DesktopStickyNotes;

internal static partial class NoteOcr
{
    private static readonly SemaphoreSlim WorkerGate = new(1);
    private const int IdleMilliseconds = 60000;
    private static readonly Timer IdleTimer = new(_ => StopIdleWorker());
    private static long _idleUntil;
    private static Process? _worker;

    private static async Task<string> RunRapidAsync(byte[] image, CancellationToken token)
    {
        await WorkerGate.WaitAsync(token).ConfigureAwait(false);
        var completed = false;
        CancellationTokenRegistration cancelWorker = default;
        try
        {
            token.ThrowIfCancellationRequested();
            var starting = _worker == null || _worker.HasExited;
            if (starting)
            {
                CloseWorker();
                _worker = StartWorker();
            }
            var worker = _worker!;
            // A synchronous Windows pipe can be waiting for the native caller even after its token is cancelled.
            cancelWorker = token.Register(() => Terminate(worker));
            if (starting)
            {
                while (true)
                {
                    var line = await worker.StandardOutput.ReadLineAsync(token).ConfigureAwait(false);
                    if (line == null) throw new IOException(Strings.Get("StickyOcrUnavailable"));
                    if (line.Contains("OCR init completed.", StringComparison.Ordinal)) break;
                }
            }
            var json = JsonSerializer.Serialize(new { image_base64 = image });
            await worker.StandardInput.WriteLineAsync(json.AsMemory(), token).ConfigureAwait(false);
            await worker.StandardInput.FlushAsync(token).ConfigureAwait(false);
            var output = await worker.StandardOutput.ReadLineAsync(token).ConfigureAwait(false) ?? throw new IOException(Strings.Get("StickyOcrUnavailable"));
            var result = ResultText(output);
            _idleUntil = Environment.TickCount64 + IdleMilliseconds;
            IdleTimer.Change(IdleMilliseconds, Timeout.Infinite);
            completed = true;
            return result;
        }
        finally
        {
            cancelWorker.Dispose();
            if (token.IsCancellationRequested || !completed) CloseWorker();
            WorkerGate.Release();
        }
    }

    private static Process StartWorker()
    {
        var start = new ProcessStartInfo(Path.Combine(EngineDirectory, EngineName))
        {
            WorkingDirectory = EngineDirectory, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8
        };
        foreach (var option in new[] { "--ensureAscii=1", "--models=models", "--det=" + DetectionModel, "--cls=" + AngleModel,
            "--rec=" + ReadingModel, "--keys=" + DictionaryName, "--maxSideLen=2048", "--numThread=4" }) start.ArgumentList.Add(option);
        return Process.Start(start) ?? throw new IOException(Strings.Get("StickyOcrUnavailable"));
    }

    private static void StopIdleWorker()
    {
        if (!WorkerGate.Wait(0)) return;
        try
        {
            var remaining = _idleUntil - Environment.TickCount64;
            if (remaining <= 0) CloseWorker();
            else IdleTimer.Change((int)remaining, Timeout.Infinite);
        }
        finally { WorkerGate.Release(); }
    }

    private static void CloseWorker()
    {
        using var ownedWorker = _worker;
        _worker = null;
        if (ownedWorker == null) return;
        Terminate(ownedWorker);
        ownedWorker.WaitForExit(3000);
    }

    private static void Terminate(Process ownedWorker)
    {
        try { if (!ownedWorker.HasExited) ownedWorker.Kill(); }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) when (ownedWorker.HasExited) { }
    }

    internal static void StopManaged()
    {
        Lifetime.Cancel();
        InstallGate.Wait();
        InstallGate.Release();
        WorkerGate.Wait();
        try { IdleTimer.Change(Timeout.Infinite, Timeout.Infinite); CloseWorker(); }
        finally { WorkerGate.Release(); }
    }
}
