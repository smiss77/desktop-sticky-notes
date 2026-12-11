using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

// Existing shortcuts and startup entries can keep their original target after an in-place upgrade.
internal static class LegacyLauncher
{
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern IntPtr GetCommandLineW();

    [DllImport("shlwapi.dll", ExactSpelling = true)]
    private static extern IntPtr PathGetArgsW(IntPtr commandLine);

    [STAThread]
    private static int Main()
    {
        string executable = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "DesktopStickyNotes.exe");
        if (!File.Exists(executable)) return 1;
        var args = Marshal.PtrToStringUni(PathGetArgsW(GetCommandLineW())) ?? "";
        using (Process.Start(new ProcessStartInfo(executable, args) { UseShellExecute = false })) { }
        return 0;
    }
}
