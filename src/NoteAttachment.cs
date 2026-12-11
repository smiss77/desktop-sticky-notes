using System.IO;

namespace DesktopStickyNotes;

public sealed record NoteAttachment(string Id, string Name, long Bytes)
{
    internal string StoredPath(string root)
    {
        if (!Guid.TryParseExact(Id, "N", out _) || string.IsNullOrWhiteSpace(Name) ||
            Name is "." or ".." || Name != Path.GetFileName(Name) || Name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new InvalidDataException(Strings.Get("StickyInvalidFile"));
        return Path.Combine(root, "attachments", Id, Name);
    }

    internal static async Task<NoteAttachment> ImportAsync(string root, string source, CancellationToken token)
    {
        // Opening first avoids creating an empty attachment when the source has disappeared.
        await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true);
        var item = new NoteAttachment(Guid.NewGuid().ToString("N"), Path.GetFileName(source), input.Length);
        var target = item.StoredPath(root);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        try
        {
            await using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true);
            await input.CopyToAsync(output, token).ConfigureAwait(false);
            await output.FlushAsync(token).ConfigureAwait(false);
            return item;
        }
        catch
        {
            item.Discard(root);
            throw;
        }
    }

    internal void Discard(string root)
    {
        var target = StoredPath(root);
        File.Delete(target);
        Directory.Delete(Path.GetDirectoryName(target)!, recursive: false);
    }

    internal static void CollectUnused(string root, IReadOnlySet<string> protectedIds)
    {
        var store = new DirectoryInfo(Path.Combine(root, "attachments"));
        if (!store.Exists || store.Attributes.HasFlag(FileAttributes.ReparsePoint)) return;
        foreach (var dir in store.EnumerateDirectories())
        {
            if (!Guid.TryParseExact(dir.Name, "N", out _) || protectedIds.Contains(dir.Name) || dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
            // Only an app-created single-file slot is eligible. Leave user additions alone.
            var contents = dir.EnumerateFileSystemInfos().Take(2).ToArray();
            if (contents.Length == 1 && contents[0] is FileInfo file && !file.Attributes.HasFlag(FileAttributes.ReparsePoint)) file.Delete();
            if (!dir.EnumerateFileSystemInfos().Any()) dir.Delete(false);
        }
    }
}
