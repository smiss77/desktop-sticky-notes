using System.ComponentModel;
using System.Diagnostics;
using System.Net.Http;
using System.Windows;

namespace DesktopStickyNotes;

public sealed partial class AppController
{
    private const string ProjectUrl = "https://github.com/smiss77/desktop-sticky-notes";
    private const string VersionFeed = "https://gist.githubusercontent.com/smiss77/80450bc432cb85945efa75898113ea10/raw/desktop-sticky-notes-version.txt";
    private bool _checkingUpdate;

    private async Task CheckForUpdateAsync()
    {
        if (_checkingUpdate || !IsRunning) return;
        _checkingUpdate = true;
        RefreshTrayMenu();
        var title = Strings.Get("CheckForUpdates");
        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(12), MaxResponseContentBufferSize = 1024 };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("DesktopStickyNotes/" + ProductVersion);
            var text = await client.GetStringAsync(VersionFeed);
            if (!Version.TryParse(text.Trim(), out var latest) || latest.Build < 0 || latest.Revision != -1) throw new FormatException();
            if (!IsRunning) return;
            if (latest <= Version.Parse(ProductVersion))
            {
                MessageBox.Show(Strings.Format("UpdateCurrent", ProductVersion), title, MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (MessageBox.Show(Strings.Format("UpdateAvailable", ProductVersion, latest), title, MessageBoxButton.YesNo,
                MessageBoxImage.Information, MessageBoxResult.No) == MessageBoxResult.Yes)
                Process.Start(new ProcessStartInfo($"{ProjectUrl}/releases/tag/v{latest}") { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or FormatException or Win32Exception or InvalidOperationException)
        {
            if (IsRunning) MessageBox.Show(Strings.Get("UpdateUnavailable"), title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { _checkingUpdate = false; if (IsRunning) RefreshTrayMenu(); }
    }
}
