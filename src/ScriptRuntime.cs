using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace DesktopStickyNotes;

internal sealed class ScriptRuntime(AppController controller)
{
    private readonly object _persistentLock = new();
    private readonly Dictionary<string, PersistentScriptSession> _persistentSessions = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _activeLock = new();
    private readonly HashSet<ActiveScriptExecution> _activeExecutions = new();

    private sealed class PersistentScriptSession(string key, Process process)
    {
        internal string Key { get; } = key;
        internal Process Process { get; } = process;
        internal HashSet<string> ScriptPaths { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private sealed class ActiveScriptExecution(Process process)
    {
        internal Process Process { get; } = process;
        internal CancellationTokenSource ShutdownCancellation { get; } = new();
        internal Task<(int ExitCode, string Output, string Error)> Completion { get; set; } = null!;
    }

    internal readonly record struct ScriptCapsuleSpec(string Engine, string Script, bool UsePersistentProcess);
    private readonly record struct ScriptCapsuleMarkerSpec(string Engine, bool UsePersistentProcess);

    internal bool TryRun(PaperData note, Action<string>? reportFailure = null)
    {
        if (note.Type != PaperTypes.Note || !TryParse(note.Content, out var spec))
        {
            return false;
        }

        if (controller.IsRunning)
        {
            _ = RunAsync(note.Id, spec, reportFailure);
        }
        return true;
    }

    internal static bool IsScriptCapsuleContent(string? text) =>
        TryParseMarker(text ?? "", out _, out _);

    internal static bool TryParse(string? text, out ScriptCapsuleSpec spec)
    {
        spec = default;
        text ??= "";
        if (!TryParseMarker(text, out var marker, out var scriptStart))
        {
            return false;
        }

        if (scriptStart < text.Length && text[scriptStart] == '\r')
        {
            scriptStart++;
        }
        if (scriptStart < text.Length && text[scriptStart] == '\n')
        {
            scriptStart++;
        }

        spec = new ScriptCapsuleSpec(
            marker.Engine,
            NormalizeScriptCapsuleIndent(text[scriptStart..]),
            marker.UsePersistentProcess);
        return true;
    }

    private static bool TryParseMarker(string text, out ScriptCapsuleMarkerSpec spec, out int firstLineEnd)
    {
        firstLineEnd = text.AsSpan().IndexOfAny('\r', '\n');
        if (firstLineEnd < 0)
        {
            firstLineEnd = text.Length;
        }

        var firstLine = text[..firstLineEnd];
        var marker = firstLine.Trim().ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        spec = marker switch
        {
            "!pf" or "!powerf" => new ScriptCapsuleMarkerSpec("auto", true),
            "!p" or "!power" => new ScriptCapsuleMarkerSpec("auto", false),
            "!pwsh" or "!ps7" => new ScriptCapsuleMarkerSpec("pwsh", false),
            "!ps5" or "!winps" => new ScriptCapsuleMarkerSpec("powershell", false),
            _ => default
        };
        return !string.IsNullOrEmpty(spec.Engine);
    }

    private static string NormalizeScriptCapsuleIndent(string script)
    {
        if (string.IsNullOrEmpty(script))
        {
            return script;
        }

        var normalized = script.Replace("\r\n", "\n").Replace('\r', '\n');
        var lines = normalized.Split('\n');
        var commonIndent = int.MaxValue;
        foreach (var line in lines)
        {
            if (!string.IsNullOrWhiteSpace(line))
            {
                commonIndent = Math.Min(commonIndent, LeadingWhitespaceLength(line));
            }
        }

        if (commonIndent is int.MaxValue or <= 0)
        {
            return script;
        }

        for (var index = 0; index < lines.Length; index++)
        {
            var remove = Math.Min(commonIndent, LeadingWhitespaceLength(lines[index]));
            lines[index] = lines[index][remove..];
        }

        return string.Join(Environment.NewLine, lines);
    }

    private static int LeadingWhitespaceLength(string text)
    {
        var length = 0;
        while (length < text.Length && text[length] is ' ' or '\t')
        {
            length++;
        }

        return length;
    }

    private async Task RunAsync(string paperId, ScriptCapsuleSpec spec, Action<string>? reportFailure)
    {
        if (string.IsNullOrWhiteSpace(spec.Script))
        {
            reportFailure?.Invoke(Strings.Get("ScriptCapsuleEmptyMessage"));
            return;
        }

        try
        {
            if (spec.UsePersistentProcess && controller.State.UsePersistentPowerShellProcess)
            {
                RunPersistentScriptCapsule(paperId, spec);
                return;
            }

            var result = await RunOnceAsync(paperId, spec);
            if (result.ExitCode != 0)
            {
                var detail = CompactScriptCapsuleOutput(result.Output, result.Error);
                reportFailure?.Invoke(Strings.Format("ScriptCapsuleExitFailureMessage", result.ExitCode, detail));
            }
        }
        catch (Exception ex)
        {
            reportFailure?.Invoke(ex.Message);
        }
    }

    private async Task<(int ExitCode, string Output, string Error)> RunOnceAsync(string paperId, ScriptCapsuleSpec spec)
    {
        string? path = null;
        Process? process = null;
        try
        {
            path = WriteScriptCapsuleFile(paperId, spec.Script);
            var executable = ResolvePowerShellExecutable(spec.Engine);
            var startInfo = new ProcessStartInfo
            {
                FileName = executable,
                UseShellExecute = false,
                CreateNoWindow = controller.State.HideScriptRunWindow,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            startInfo.ArgumentList.Add("-NoProfile");
            startInfo.ArgumentList.Add("-NonInteractive");
            startInfo.ArgumentList.Add("-ExecutionPolicy");
            startInfo.ArgumentList.Add("Bypass");
            startInfo.ArgumentList.Add("-EncodedCommand");
            startInfo.ArgumentList.Add(EncodedPowerShellLaunchCommand(path));

            process = new Process { StartInfo = startInfo };
            if (!process.Start())
            {
                throw new InvalidOperationException(Strings.Get("ScriptCapsuleStartFailureMessage"));
            }

            // Process ownership and temp-file cleanup must finish even when WPF shutdown drops
            // the UI continuation. Only the result/error presentation returns to the Dispatcher.
            var execution = new ActiveScriptExecution(process);
            lock (_activeLock)
            {
                _activeExecutions.Add(execution);
                execution.Completion = CompleteScriptCapsuleExecutionAsync(execution, path);
            }
            process = null;
            path = null;
            try
            {
                return await execution.Completion.ConfigureAwait(false);
            }
            finally
            {
                lock (_activeLock)
                {
                    _activeExecutions.Remove(execution);
                }
            }
        }
        finally
        {
            process?.Dispose();
            if (!string.IsNullOrWhiteSpace(path))
            {
                DeleteScriptCapsuleFile(path);
            }
        }
    }

    private static async Task<(int ExitCode, string Output, string Error)> CompleteScriptCapsuleExecutionAsync(
        ActiveScriptExecution execution,
        string path)
    {
        using var cancellation = execution.ShutdownCancellation;
        var process = execution.Process;
        using (process)
        {
            Task<string> outputTask = Task.FromResult(string.Empty);
            Task<string> errorTask = Task.FromResult(string.Empty);
            try
            {
                outputTask = process.StandardOutput.ReadToEndAsync(cancellation.Token);
                errorTask = process.StandardError.ReadToEndAsync(cancellation.Token);
                await process.WaitForExitAsync(cancellation.Token).ConfigureAwait(false);
                var output = await outputTask.ConfigureAwait(false);
                var error = await errorTask.ConfigureAwait(false);
                return (process.ExitCode, output, error);
            }
            finally
            {
                // A child can inherit output pipes after its parent exits. Shutdown cancels
                // the drain instead of waiting forever for that unrelated lifetime to end.
                cancellation.Cancel();
                try
                {
                    await Task.WhenAll(outputTask, errorTask).ConfigureAwait(false);
                }
                catch
                {
                    // The caller observes the execution failure; cleanup still completes.
                }

                DeleteScriptCapsuleFile(path);
            }
        }
    }

    private void RunPersistentScriptCapsule(string paperId, ScriptCapsuleSpec spec)
    {
        string? path = null;
        PersistentScriptSession? failedSession = null;
        try
        {
            path = WriteScriptCapsuleFile(paperId, spec.Script);
            var executable = ResolvePowerShellExecutable(spec.Engine);
            lock (_persistentLock)
            {
                var session = EnsurePersistentScriptProcess(executable, controller.State.HideScriptRunWindow);
                // PowerShell removes completed scripts immediately. Retain only files that
                // still need the session's fallback cleanup, including queued submissions.
                session.ScriptPaths.RemoveWhere(static scriptPath => !File.Exists(scriptPath));
                session.ScriptPaths.Add(path);
                var command = PersistentScriptCommand(path);
                path = null; // The session owns cleanup before any command reaches its input pipe.
                try
                {
                    var process = session.Process;
                    process.StandardInput.WriteLine("[Console]::OutputEncoding = [System.Text.Encoding]::UTF8");
                    process.StandardInput.WriteLine("$OutputEncoding = [System.Text.Encoding]::UTF8");
                    process.StandardInput.WriteLine(command);
                    process.StandardInput.Flush();
                }
                catch
                {
                    // A failed pipe cannot be reused. Transfer this whole session to the
                    // stop worker so even a partially submitted command keeps its file alive
                    // until its process has stopped.
                    _persistentSessions.Remove(session.Key);
                    failedSession = session;
                    throw;
                }
            }
        }
        catch
        {
            if (failedSession != null)
            {
                StopScriptProcessAsync(failedSession.Process, failedSession).GetAwaiter().GetResult();
            }

            throw;
        }
        finally
        {
            if (!string.IsNullOrWhiteSpace(path))
            {
                DeleteScriptCapsuleFile(path);
            }
        }
    }

    private PersistentScriptSession EnsurePersistentScriptProcess(string executable, bool hideWindow)
    {
        var key = $"{executable}|{hideWindow}";
        lock (_persistentLock)
        {
            if (_persistentSessions.TryGetValue(key, out var existing) && !existing.Process.HasExited)
            {
                return existing;
            }

            if (existing != null && _persistentSessions.Remove(key))
            {
                DisposePersistentScriptSession(existing);
            }

            var startInfo = new ProcessStartInfo
            {
                FileName = executable,
                UseShellExecute = false,
                CreateNoWindow = hideWindow,
                RedirectStandardInput = true,
                StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)
            };
            startInfo.ArgumentList.Add("-NoProfile");
            startInfo.ArgumentList.Add("-ExecutionPolicy");
            startInfo.ArgumentList.Add("Bypass");
            startInfo.ArgumentList.Add("-NoExit");
            startInfo.ArgumentList.Add("-Command");
            startInfo.ArgumentList.Add("-");

            var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
            var session = new PersistentScriptSession(key, process);
            process.Exited += (_, _) =>
            {
                lock (_persistentLock)
                {
                    if (_persistentSessions.TryGetValue(key, out var current) && ReferenceEquals(current, session))
                    {
                        // Keep cleanup inside the ownership lock: global shutdown must not
                        // miss an exited session whose files are still being removed.
                        DisposePersistentScriptSession(session);
                        _persistentSessions.Remove(key);
                    }
                }
            };
            try
            {
                if (!process.Start())
                {
                    throw new InvalidOperationException(Strings.Get("ScriptCapsuleStartFailureMessage"));
                }

                _persistentSessions[key] = session;
                return session;
            }
            catch
            {
                process.Dispose();
                throw;
            }
        }
    }

    private static string WriteScriptCapsuleFile(string paperId, string script)
    {
        var directory = ScriptCapsuleTempDirectory();
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, $"script-{paperId}-{Guid.NewGuid():N}.ps1");
        File.WriteAllText(path, script, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        return path;
    }

    private static string ScriptCapsuleTempDirectory()
    {
        return Path.Combine(Path.GetTempPath(), "DesktopStickyNotes", "Scripts");
    }

    private static void DeleteScriptCapsuleFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch
        {
            // Temporary script cleanup must not affect the user's note.
        }
    }

    internal static void CleanupOldTempFiles()
    {
        try
        {
            var directory = ScriptCapsuleTempDirectory();
            if (!Directory.Exists(directory))
            {
                return;
            }

            var cutoff = DateTime.UtcNow - TimeSpan.FromDays(1);
            foreach (var path in Directory.EnumerateFiles(directory, "script-*.ps1"))
            {
                try
                {
                    if (File.GetLastWriteTimeUtc(path) < cutoff)
                    {
                        File.Delete(path);
                    }
                }
                catch
                {
                    // Best-effort cleanup only.
                }
            }
        }
        catch
        {
            // Best-effort cleanup only.
        }
    }

    internal void Prewarm()
    {
        // Settings callbacks and queued prewarming share this entry point. A nested message
        // loop during shutdown must not publish a new pool after the exit snapshot was taken.
        if (!controller.IsRunning || !controller.State.UsePersistentPowerShellProcess)
        {
            return;
        }

        try
        {
            var executable = ResolvePowerShellExecutable("auto");
            EnsurePersistentScriptProcess(executable, controller.State.HideScriptRunWindow);
        }
        catch
        {
            // Prewarming is best-effort; explicit script execution will report failures.
        }
    }

    private string ResolvePowerShellExecutable(string engine)
    {
        if (engine == "pwsh")
        {
            return FindPowerShellExecutable("pwsh.exe")
                ?? throw new InvalidOperationException(Strings.Get("ScriptCapsulePowerShell7NotFound"));
        }

        if (engine == "powershell")
        {
            return "powershell.exe";
        }

        if (controller.State.PreferPowerShell7)
        {
            var pwsh = FindPowerShellExecutable("pwsh.exe");
            if (!string.IsNullOrWhiteSpace(pwsh))
            {
                return pwsh;
            }
        }

        return "powershell.exe";
    }

    private static string? FindPowerShellExecutable(string fileName)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PATH")))
        {
            candidates.AddRange(
                (Environment.GetEnvironmentVariable("PATH") ?? "")
                    .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
                    .Select(path => Path.Combine(path.Trim(), fileName)));
        }

        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (!string.IsNullOrWhiteSpace(programFiles))
        {
            candidates.Add(Path.Combine(programFiles, "PowerShell", "7", fileName));
        }

        return candidates.FirstOrDefault(File.Exists);
    }

    internal static string PersistentScriptCommand(string path)
    {
        var encodedPath = Convert.ToBase64String(Encoding.Unicode.GetBytes(path));
        var literal = $"([Text.Encoding]::Unicode.GetString([Convert]::FromBase64String('{encodedPath}')))";
        return $"try {{ & {literal} }} finally {{ Remove-Item -LiteralPath {literal} -ErrorAction SilentlyContinue }}";
    }

    private static string EncodedPowerShellLaunchCommand(string path)
    {
        var escapedPath = path.Replace("'", "''", StringComparison.Ordinal);
        var command = string.Join(
            "; ",
            "[Console]::OutputEncoding = [System.Text.Encoding]::UTF8",
            "$OutputEncoding = [System.Text.Encoding]::UTF8",
            $"& '{escapedPath}'");
        return Convert.ToBase64String(Encoding.Unicode.GetBytes(command));
    }

    private static string CompactScriptCapsuleOutput(string output, string error)
    {
        var text = string.Join(
            Environment.NewLine,
            new[] { error.Trim(), output.Trim() }.Where(line => !string.IsNullOrWhiteSpace(line)));
        if (string.IsNullOrWhiteSpace(text))
        {
            return Strings.Get("ScriptCapsuleNoOutput");
        }

        const int maxLength = 1800;
        return text.Length <= maxLength ? text : text[^maxLength..];
    }

    internal void StopPersistent() => StopPersistentAsync().GetAwaiter().GetResult();

    private Task StopPersistentAsync()
    {
        PersistentScriptSession[] sessions;
        lock (_persistentLock)
        {
            sessions = _persistentSessions.Values.ToArray();
            _persistentSessions.Clear();
        }

        return Task.WhenAll(sessions.Select(session => StopScriptProcessAsync(session.Process, session)));
    }

    private static void DisposePersistentScriptSession(PersistentScriptSession session)
    {
        foreach (var path in session.ScriptPaths)
        {
            DeleteScriptCapsuleFile(path);
        }

        session.ScriptPaths.Clear();
        session.Process.Dispose();
    }

    internal Task StopAllAsync()
    {
        var persistent = StopPersistentAsync();
        ActiveScriptExecution[] activeExecutions;
        lock (_activeLock)
        {
            activeExecutions = _activeExecutions.ToArray();
            _activeExecutions.Clear();
        }

        return Task.WhenAll(activeExecutions
            .Select(StopActiveScriptExecutionAsync)
            .Append(persistent));
    }

    private static async Task StopActiveScriptExecutionAsync(ActiveScriptExecution execution)
    {
        await StopScriptProcessAsync(execution.Process).ConfigureAwait(false);
        try
        {
            execution.ShutdownCancellation.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Completion already disposed its cancellation source and Process.
        }

        try
        {
            // This Task contains no WPF continuation. Exit waits for output cancellation,
            // temporary-file deletion and Process disposal, not merely native process exit.
            await execution.Completion.ConfigureAwait(false);
        }
        catch
        {
            // Cancellation or an ordinary script error must not interrupt global cleanup.
        }
    }

    // Windows redirected pipes use synchronous handles. Their async output reads can occupy
    // ThreadPool workers until the child exits, so stopping must not queue behind those reads.
    // Keep each bounded stop on its own worker, including the grace/kill waits; an async
    // LongRunning delegate would return its continuation to the same starved ThreadPool.
    private static Task StopScriptProcessAsync(Process process, PersistentScriptSession? persistentSession = null) => Task.Factory.StartNew(() =>
    {
        try
        {
            if (process.HasExited)
            {
                return;
            }

            if (persistentSession != null)
            {
                try
                {
                    if (process.StartInfo.RedirectStandardInput)
                    {
                        process.StandardInput.Close();
                    }
                }
                catch
                {
                    // The process may already be exiting or its input pipe may be broken.
                }

                if (process.WaitForExit(250))
                {
                    return;
                }
            }

            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }

            process.WaitForExit(1000);
        }
        catch
        {
            // An active execution may finish/dispose concurrently. Other processes still stop.
        }
        finally
        {
            // The non-WPF execution completion owns normal process/temp-file disposal. Clearing
            // the persistent pools transfers their sole disposal responsibility to this worker.
            if (persistentSession != null)
            {
                DisposePersistentScriptSession(persistentSession);
            }
        }
    }, CancellationToken.None,
        TaskCreationOptions.LongRunning | TaskCreationOptions.DenyChildAttach, TaskScheduler.Default);
}
