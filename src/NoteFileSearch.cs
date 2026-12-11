using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace DesktopStickyNotes;

internal static class NoteFileSearch
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint FindWindow(string className, string? title);

    private const string ManagedInstance = "DesktopStickyNotes";
    private const string DownloadUrl = "https://www.voidtools.com/Everything-1.4.1.1032.x64.zip";
    private const string PackageHash = "698DF475EC44E638F66F1B6A32D28FEA613CEC78D3B6310E6ABE53431EEB940C";
    private static readonly string EngineDirectory = Path.Combine(AppContext.BaseDirectory, "native", "everything", "engine");
    private static readonly string ManagedExe = Path.Combine(EngineDirectory, "Everything.exe");
    private static readonly SemaphoreSlim SetupGate = new(1);
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(45) };
    private static bool _startedManaged;

    internal static string? ActiveInstance() => new[] { "", "1.5a", ManagedInstance }.FirstOrDefault(instance =>
        FindWindow("EVERYTHING_TASKBAR_NOTIFICATION" + (instance.Length == 0 ? "" : "_(" + instance + ")"), null) != 0);

    private static string? InstalledExe() => new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 }
        .Select(folder => Path.Combine(Environment.GetFolderPath(folder), "Everything", "Everything.exe")).FirstOrDefault(File.Exists);

    internal static bool CanStart => File.Exists(ManagedExe) || InstalledExe() != null;

    internal static async Task<bool> EnsureEverythingAsync(bool download, CancellationToken token)
    {
        await SetupGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (ActiveInstance() != null) return true;
            var installed = InstalledExe();
            if (installed != null) Launch(installed, "-startup");
            else
            {
                if (!File.Exists(ManagedExe))
                {
                    if (!download) return false;
                    Directory.CreateDirectory(EngineDirectory);
                    var bytes = await DownloadAsync(token).ConfigureAwait(false);
                    if (Convert.ToHexString(SHA256.HashData(bytes)) != PackageHash) throw new InvalidDataException(Strings.Get("StickyDownloadInvalid"));
                    using var archive = new ZipArchive(new MemoryStream(bytes));
                    using var input = archive.GetEntry("everything.exe")!.Open();
                    var temp = ManagedExe + ".part";
                    try
                    {
                        using (var output = File.Create(temp)) await input.CopyToAsync(output, token).ConfigureAwait(false);
                        File.Move(temp, ManagedExe, true);
                    }
                    finally { File.Delete(temp); }
                }
                var config = Path.Combine(EngineDirectory, ManagedInstance + ".ini");
                MigrateIndexFile("PaperTodo.ini", config);
                MigrateIndexFile("Everything-PaperTodo.db", Path.Combine(EngineDirectory, $"Everything-{ManagedInstance}.db"));
                if (!File.Exists(config))
                {
                    using var identity = WindowsIdentity.GetCurrent();
                    var canReadNtfs = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
                    var ini = "[Everything]\r\napp_data=0\r\nrun_as_admin=0\r\nrun_in_background=1\r\nshow_tray_icon=0\r\nshow_in_taskbar=0\r\n";
                    if (!canReadNtfs)
                    {
                        var roots = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).Select(d => d.Name).ToArray();
                        ini += "auto_include_fixed_volumes=0\r\nauto_include_fixed_refs_volumes=0\r\nauto_include_removable_volumes=0\r\n" +
                            "folders=" + string.Join(',', roots) + "\r\nfolder_monitor_changes=" + string.Join(',', roots.Select(_ => "1")) + "\r\n";
                    }
                    DurableAtomicFileWriter.Shared.Write(config, Encoding.UTF8.GetBytes(ini));
                }
                token.ThrowIfCancellationRequested();
                Launch(ManagedExe, "-instance", ManagedInstance, "-config", config, "-startup");
                _startedManaged = true;
            }
            for (var i = 0; i < 80; i++)
            {
                if (ActiveInstance() != null) return true;
                await Task.Delay(125, token).ConfigureAwait(false);
            }
            throw new IOException(Strings.Get("StickyEngineUnavailable"));
        }
        finally { SetupGate.Release(); }
    }

    private static void MigrateIndexFile(string oldName, string destination)
    {
        var source = Path.Combine(EngineDirectory, oldName);
        if (!File.Exists(destination) && File.Exists(source)) File.Move(source, destination);
    }

    private static async Task<byte[]> DownloadAsync(CancellationToken token)
    {
        for (var attempt = 0; ; attempt++)
        {
            try { return await Client.GetByteArrayAsync(DownloadUrl, token).ConfigureAwait(false); }
            catch (HttpRequestException) when (attempt < 2) { await Task.Delay(450, token).ConfigureAwait(false); }
        }
    }

    private static void Launch(string exe, params string[] arguments)
    {
        var start = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(exe)! };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        Process.Start(start)?.Dispose();
    }

    internal static void StopManaged()
    {
        if (_startedManaged && File.Exists(ManagedExe)) Launch(ManagedExe, "-instance", ManagedInstance, "-quit");
        _startedManaged = false;
    }

    internal static async Task<(string Engine, string[] Paths)> FindAsync(string query, CancellationToken token)
    {
        var cli = Path.Combine(System.AppContext.BaseDirectory, "native", "everything", "es.exe");
        if (File.Exists(cli) && ActiveInstance() is string instance)
        {
            var paths = await QueryEverythingAsync(cli, instance, query, token).ConfigureAwait(false);
            return ("Everything", paths ?? throw new IOException(Strings.Get("StickyIndexBusy")));
        }
        var indexed = await Task.Run(() => QueryWindowsIndex(query, token), token).ConfigureAwait(false);
        return ("Windows Search", indexed);
    }

    internal static async Task<string[]?> QueryEverythingAsync(string cli, string instance, string query, CancellationToken token)
    {
        var start = new ProcessStartInfo(cli)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
            StandardOutputEncoding = Encoding.UTF8
        };
        if (instance.Length != 0) { start.ArgumentList.Add("-instance"); start.ArgumentList.Add(instance); }
        start.ArgumentList.Add("-n"); start.ArgumentList.Add("40");
        start.ArgumentList.Add("-code-page"); start.ArgumentList.Add("65001");
        start.ArgumentList.Add("-timeout"); start.ArgumentList.Add("120000");
        // Keep user input in one search argument even when it begins with an ES switch.
        foreach (var word in query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)) start.ArgumentList.Add("file:" + word);
        using var process = Process.Start(start)!;
        using var cancel = token.Register(() => { try { process.Kill(); } catch (InvalidOperationException) { } });
        var output = await process.StandardOutput.ReadToEndAsync(token).ConfigureAwait(false);
        await process.WaitForExitAsync(token).ConfigureAwait(false);
        return process.ExitCode == 0 ? output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToArray() : null;
    }

    // Windows ships the read-only Search provider and ADO. Only indexed paths are queried.
    private static string[] QueryWindowsIndex(string query, CancellationToken token)
    {
        dynamic connection = Activator.CreateInstance(Type.GetTypeFromProgID("ADODB.Connection", true)!)!;
        dynamic? rows = null;
        try
        {
            connection.ConnectionTimeout = 3;
            connection.CommandTimeout = 5;
            connection.Open("Provider=Search.CollatorDSO.1;Extended Properties='Application=Windows';");
            var pattern = query.Replace("'", "''").Replace("[", "[[]").Replace("%", "[%]").Replace("_", "[_]");
            string sql = $"SELECT TOP 40 System.ItemPathDisplay FROM SystemIndex WHERE System.FileName LIKE '%{pattern}%' AND NOT System.Kind = 'folder'";
            rows = connection.Execute(sql);
            var found = new List<string>();
            while (!rows.EOF)
            {
                token.ThrowIfCancellationRequested();
                if (rows.Fields.Item(0).Value is string path && File.Exists(path)) found.Add(path);
                rows.MoveNext();
            }
            return found.ToArray();
        }
        finally
        {
            if (rows != null) { rows.Close(); Marshal.FinalReleaseComObject(rows); }
            if (connection.State != 0) connection.Close();
            Marshal.FinalReleaseComObject(connection);
        }
    }
}
