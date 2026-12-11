using System.Text.Json;

namespace DesktopStickyNotes;

internal static class StateJsonReadPolicy
{
    public const JsonCommentHandling CommentHandling = JsonCommentHandling.Skip;
    public const bool AllowTrailingCommas = true;

    public static JsonDocumentOptions DocumentOptions => new()
    {
        CommentHandling = CommentHandling,
        AllowTrailingCommas = AllowTrailingCommas
    };
}
