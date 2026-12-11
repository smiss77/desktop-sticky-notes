using System.Windows;
using System.Windows.Media;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;

namespace DesktopStickyNotes;

public readonly record struct NoteTextStyle(bool Bold, bool Italic, bool Underline, int Size);
public readonly record struct NoteFormatRun(int Start, int Length, NoteTextStyle Style);

public sealed partial class MarkdownTextBox
{
    private readonly List<NoteFormatRun> _formats = [];
    private int _typingOffset = -1;
    private NoteTextStyle _typingStyle;
    private NoteTextStyle _insertStyle;
    internal event Action? FormatChanged;

    internal void LoadFormats(IEnumerable<NoteFormatRun>? saved)
    {
        if (saved == null) return;
        foreach (var run in saved.OrderBy(r => r.Start))
        {
            if (run.Start < 0 || run.Start >= Document.TextLength || run.Length <= 0) continue;
            var start = Math.Max(run.Start, _formats.Count == 0 ? 0 : End(_formats[^1]));
            var end = (int)Math.Min(Document.TextLength, (long)run.Start + run.Length);
            var size = run.Style.Size is >= 8 and <= 96 ? run.Style.Size : 0;
            AppendRun(_formats, start, end - start, run.Style with { Size = size });
        }
    }

    internal List<NoteFormatRun>? SaveFormats() => _formats.Count == 0 ? null : [.. _formats];

    private static int End(NoteFormatRun run) => run.Start + run.Length;

    private int FirstRunAt(int offset)
    {
        var low = 0;
        var high = _formats.Count;
        while (low < high)
        {
            var mid = low + (high - low) / 2;
            if (End(_formats[mid]) <= offset) low = mid + 1;
            else high = mid;
        }
        return low;
    }

    private NoteTextStyle StyleAt(int offset)
    {
        var i = FirstRunAt(offset);
        return i < _formats.Count && _formats[i].Start <= offset ? _formats[i].Style : default;
    }

    internal NoteTextStyle CurrentFormat => SelectionLength > 0 ? StyleAt(SelectionStart)
        : _typingOffset == CaretOffset ? _typingStyle : StyleAt(Math.Max(0, CaretOffset - 1));

    internal void ToggleBold() { var on = !AllSelectedHave(s => s.Bold); ChangeFormat(s => s with { Bold = on }); }
    internal void ToggleItalic() { var on = !AllSelectedHave(s => s.Italic); ChangeFormat(s => s with { Italic = on }); }
    internal void ToggleUnderline() { var on = !AllSelectedHave(s => s.Underline); ChangeFormat(s => s with { Underline = on }); }

    private bool AllSelectedHave(Func<NoteTextStyle, bool> matches)
    {
        if (SelectionLength == 0) return matches(CurrentFormat);
        var runs = SliceFormats(SelectionStart, SelectionLength);
        return runs.Sum(r => r.Length) == SelectionLength && runs.All(r => matches(r.Style));
    }

    internal void ChangeFormat(Func<NoteTextStyle, NoteTextStyle> edit)
    {
        if (IsReadOnly) return;
        if (SelectionLength == 0)
        {
            _typingStyle = edit(CurrentFormat);
            _typingOffset = CaretOffset;
            FormatChanged?.Invoke();
            return;
        }

        var start = SelectionStart;
        var length = SelectionLength;
        var before = SliceFormats(start, length);
        var after = new List<NoteFormatRun>();
        var pos = 0;
        foreach (var run in before)
        {
            AppendRun(after, pos, run.Start - pos, edit(default));
            AppendRun(after, run.Start, run.Length, edit(run.Style));
            pos = End(run);
        }
        AppendRun(after, pos, length - pos, edit(default));
        if (before.SequenceEqual(after)) return;
        var change = new FormatEdit(this, start, length, before, length, after);
        Document.UndoStack.Push(change);
        change.Redo();
    }

    private List<NoteFormatRun> SliceFormats(int start, int length)
    {
        var result = new List<NoteFormatRun>();
        var end = start + length;
        for (var i = FirstRunAt(start); i < _formats.Count && _formats[i].Start < end; i++)
        {
            var run = _formats[i];
            var left = Math.Max(start, run.Start);
            AppendRun(result, left - start, Math.Min(end, End(run)) - left, run.Style);
        }
        return result;
    }

    private static void AppendRun(List<NoteFormatRun> result, int start, int length, NoteTextStyle style)
    {
        if (length <= 0 || style == default) return;
        if (result.Count > 0 && End(result[^1]) == start && result[^1].Style == style)
            result[^1] = result[^1] with { Length = result[^1].Length + length };
        else result.Add(new(start, length, style));
    }

    private void ReplaceFormats(int start, int oldLength, int newLength, List<NoteFormatRun> insert)
    {
        var end = start + oldLength;
        var delta = newLength - oldLength;
        var next = new List<NoteFormatRun>(_formats.Count + insert.Count);
        foreach (var run in _formats)
        {
            if (run.Start >= start) break;
            AppendRun(next, run.Start, Math.Min(End(run), start) - run.Start, run.Style);
        }
        foreach (var run in insert) AppendRun(next, start + run.Start, run.Length, run.Style);
        for (var i = FirstRunAt(end); i < _formats.Count; i++)
        {
            var run = _formats[i];
            var left = Math.Max(end, run.Start);
            AppendRun(next, left + delta, End(run) - left, run.Style);
        }
        _formats.Clear();
        _formats.AddRange(next);
    }

    private void AdjustFormatsForTextChange(DocumentChangeEventArgs e)
    {
        if (!Document.UndoStack.AcceptChanges) { _typingOffset = -1; return; }
        if (_typingOffset == e.Offset) _typingOffset = e.Offset + e.InsertionLength;
        else _typingOffset = -1;
        if ((_formats.Count == 0 || FirstRunAt(e.Offset) == _formats.Count) && _insertStyle == default) return;
        var before = SliceFormats(e.Offset, e.RemovalLength);
        var after = new List<NoteFormatRun>();
        AppendRun(after, 0, e.InsertionLength, _insertStyle);
        // AvalonEdit groups this operation with the text replacement. Retain only the affected styles for undo.
        Document.UndoStack.PushOptional(new FormatEdit(this, e.Offset, e.RemovalLength, before, e.InsertionLength, after));
        ReplaceFormats(e.Offset, e.RemovalLength, e.InsertionLength, after);
    }

    private sealed class FormatEdit(MarkdownTextBox editor, int start, int oldLength, List<NoteFormatRun> before,
        int newLength, List<NoteFormatRun> after) : IUndoableOperation
    {
        public void Undo() => Apply(newLength, oldLength, before);
        public void Redo() => Apply(oldLength, newLength, after);
        private void Apply(int removed, int inserted, List<NoteFormatRun> styles)
        {
            editor.ReplaceFormats(start, removed, inserted, styles);
            editor._typingOffset = -1;
            editor.TextArea.TextView.Redraw();
            editor.FormatChanged?.Invoke();
        }
    }

    private sealed class NoteFormatColorizer(MarkdownTextBox editor) : DocumentColorizingTransformer
    {
        protected override void ColorizeLine(DocumentLine line)
        {
            for (var i = editor.FirstRunAt(line.Offset); i < editor._formats.Count; i++)
            {
                var run = editor._formats[i];
                if (run.Start >= line.EndOffset) break;
                var start = Math.Max(line.Offset, run.Start);
                var end = Math.Min(line.EndOffset, End(run));
                if (end <= start) continue;
                ChangeLinePart(start, end, element =>
                {
                    if (element is not VisualLineText) return;
                    var props = element.TextRunProperties;
                    var face = props.Typeface;
                    var style = run.Style;
                    if (style.Bold || style.Italic)
                        props.SetTypeface(new Typeface(style.Bold ? AppTypography.FontFamilyFor(true, true) : face.FontFamily,
                            style.Italic ? FontStyles.Italic : face.Style,
                            style.Bold ? NoteTypography.HeadingFontWeight : face.Weight, face.Stretch));
                    if (style.Underline)
                    {
                        var decorations = props.TextDecorations?.Clone() ?? new TextDecorationCollection();
                        foreach (var item in TextDecorations.Underline) if (!decorations.Contains(item)) decorations.Add(item);
                        props.SetTextDecorations(decorations);
                    }
                    if (style.Size > 0)
                    {
                        var size = editor.ScaledFontSize(style.Size * AppTypography.ScaleFactor);
                        props.SetFontRenderingEmSize(size);
                        props.SetFontHintingEmSize(size);
                    }
                });
            }
        }
    }
}
