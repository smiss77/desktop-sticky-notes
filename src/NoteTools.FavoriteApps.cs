using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace DesktopStickyNotes;

internal static class FavoriteApp
{
    internal static bool IsLaunchItem(string? path) => !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path) &&
        Path.GetExtension(path).ToLowerInvariant() is ".exe" or ".lnk" or ".appref-ms";

    // Ask Explorer for the actual .lnk icon, including shortcuts with custom icons.
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShellFileInfo
    {
        internal IntPtr Icon;
        internal int IconIndex;
        internal uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] internal string DisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] internal string TypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr SHGetFileInfoW(string path, uint attributes, out ShellFileInfo info, uint size, uint flags);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
    [DllImport("ole32.dll")] private static extern int CoInitializeEx(IntPtr reserved, uint mode);
    [DllImport("ole32.dll")] private static extern void CoUninitialize();

    internal static (string Name, BitmapSource? Icon) ReadTile(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        var initialized = CoInitializeEx(IntPtr.Zero, 0); // MTA worker, balance S_OK and S_FALSE.
        ShellFileInfo info = default;
        try
        {
            if (!File.Exists(path)) return (name, null);
            if (path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && FileVersionInfo.GetVersionInfo(path).FileDescription is { } description && !string.IsNullOrWhiteSpace(description))
                name = description.Trim();
            const uint iconFlag = 0x100; // SHGFI_ICON; the default size is the large shell icon.
            if (SHGetFileInfoW(path, 0, out info, (uint)Marshal.SizeOf<ShellFileInfo>(), iconFlag) == IntPtr.Zero || info.Icon == IntPtr.Zero) return (name, null);
            var image = Imaging.CreateBitmapSourceFromHIcon(info.Icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            image.Freeze(); return (name, image);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or COMException or ArgumentException or NotSupportedException)
        {
            return (name, null);
        }
        finally
        {
            if (info.Icon != IntPtr.Zero) DestroyIcon(info.Icon);
            if (initialized >= 0) CoUninitialize();
        }
    }
}

internal sealed partial class NoteTools
{
    private UIElement FavoriteAppsPage(ToolPage tool)
    {
        DispatcherOperation? refresh = null;
        CancellationTokenSource? iconRead = null;
        var apps = _app.State.FavoriteAppPaths;
        var page = new DockPanel();
        var add = PrimaryButton(T("AddApp"), PickApps);
        DockPanel.SetDock(add, Dock.Bottom); page.Children.Add(add);
        var tiles = new UniformGrid { Columns = 2, VerticalAlignment = VerticalAlignment.Top };
        var list = new StackPanel();
        var empty = Label(T("EmptyApps"), 12, weak: true); empty.TextWrapping = TextWrapping.Wrap;
        empty.Margin = new Thickness(6, 8, 6, 0);
        list.Children.Add(empty); list.Children.Add(tiles); page.Children.Add(Scroll(list));

        void AppsChanged(object? sender, NotifyCollectionChangedEventArgs args)
        {
            if (refresh?.Status != DispatcherOperationStatus.Pending)
                refresh = Dispatcher.BeginInvoke(Refresh, DispatcherPriority.Background);
        }

        async void Refresh()
        {
            iconRead?.Cancel();
            using var request = new CancellationTokenSource(); iconRead = request;
            tiles.Children.Clear();
            var paths = apps.ToArray();
            empty.Visibility = paths.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            var updates = new List<(string Path, Button Open, TextBlock Name, Grid Icon)>();
            try
            {
                foreach (var path in paths)
                {
                    var name = Path.GetFileNameWithoutExtension(path);
                    var label = Label(name, 13); label.FontWeight = FontWeights.SemiBold;
                    label.TextAlignment = TextAlignment.Center; label.TextWrapping = TextWrapping.Wrap;
                    label.MaxHeight = 38; label.Margin = new Thickness(2, 5, 2, 0);
                    var icon = new Grid { Width = 40, Height = 40 };
                    var fallback = Label(NoteToolCatalog.Glyphs["Apps"], 29, weak: true);
                    fallback.FontFamily = Symbols; fallback.HorizontalAlignment = HorizontalAlignment.Center; icon.Children.Add(fallback);
                    var face = new StackPanel(); face.Children.Add(icon); face.Children.Add(label);
                    var open = ActionButton(name, () => Launch(path));
                    open.Content = face; open.ToolTip = path; open.MinHeight = 88;
                    open.SetResourceReference(Control.BackgroundProperty, "HoverBrushKey");
                    var tile = new Grid { Margin = new Thickness(3) }; tile.Children.Add(open);
                    var remove = ActionButton($"{T("RemoveApp")} · {name}", () => { apps.Remove(path); _app.MarkDirty(); });
                    remove.Content = "×"; remove.Width = remove.Height = remove.MinHeight = 21;
                    remove.Margin = new Thickness(1); remove.Padding = new Thickness(0);
                    remove.HorizontalAlignment = HorizontalAlignment.Right; remove.VerticalAlignment = VerticalAlignment.Top;
                    tile.Children.Add(remove); tiles.Children.Add(tile);
                    updates.Add((path, open, label, icon));
                }
                foreach (var tile in updates)
                {
                    var (name, icon) = await Task.Run(() => FavoriteApp.ReadTile(tile.Path), request.Token);
                    if (request.IsCancellationRequested) return;
                    tile.Name.Text = name; AutomationProperties.SetName(tile.Open, name);
                    tile.Open.ToolTip = name + "\n" + tile.Path;
                    if (icon == null) continue;
                    tile.Icon.Children.Clear(); tile.Icon.Children.Add(new Image { Source = icon, Stretch = Stretch.Uniform });
                }
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested) { }
            catch (Exception ex) { if (!request.IsCancellationRequested) Status(ex.Message); }
            finally { if (ReferenceEquals(iconRead, request)) iconRead = null; }
        }
        apps.CollectionChanged += AppsChanged;
        tool.OnClose = () =>
        {
            apps.CollectionChanged -= AppsChanged;
            refresh?.Abort();
            iconRead?.Cancel();
        };
        Refresh();
        return page;
    }

    private void PickApps()
    {
        var picker = new OpenFileDialog { Title = T("AddApp"), Filter = T("AppLaunchItems") + "|*.exe;*.lnk;*.appref-ms",
            Multiselect = true, CheckFileExists = true, DereferenceLinks = false };
        if (picker.ShowDialog(_sideWindow ?? (Window)_window) != true) return;
        var apps = _app.State.FavoriteAppPaths;
        foreach (var path in picker.FileNames.Where(FavoriteApp.IsLaunchItem))
        {
            if (!apps.Contains(path, StringComparer.OrdinalIgnoreCase)) { apps.Add(path); _app.MarkDirty(); }
        }
    }

    private void Launch(string path)
    {
        try
        {
            if (!File.Exists(path)) { Status(T("AppMissing")); return; }
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(path)! })?.Dispose();
            Status(null);
        }
        catch (Exception ex) { Status(ex.Message); }
    }
}
