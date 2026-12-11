using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DesktopStickyNotes;

internal sealed class NotePdf : IDisposable
{
    internal const int MaxTextLength = 1_000_000;
    // PDFium requires serialization even when calls operate on different documents.
    private static readonly object Gate = new();
    private static int _openDocuments;
    private IntPtr _document;
    internal int PageCount { get; }

    private NotePdf(IntPtr document, int pages) { _document = document; PageCount = pages; }

    internal static NotePdf Open(string path)
    {
        lock (Gate)
        {
            if (_openDocuments == 0) Native.FPDF_InitLibrary();
            var document = IntPtr.Zero;
            try
            {
                document = Native.FPDF_LoadDocument(path, IntPtr.Zero);
                if (document == IntPtr.Zero)
                    throw Error(Native.FPDF_GetLastError() == 4 ? "Password" : "OpenFailed");
                const uint allowCopy = 1 << 4;
                if ((Native.FPDF_GetDocPermissions(document) & allowCopy) == 0) throw Error("CopyRestricted");
                var pages = Native.FPDF_GetPageCount(document);
                if (pages < 1) throw Error("OpenFailed");
                var pdf = new NotePdf(document, pages);
                _openDocuments++;
                return pdf;
            }
            catch
            {
                if (document != IntPtr.Zero) Native.FPDF_CloseDocument(document);
                if (_openDocuments == 0) Native.FPDF_DestroyLibrary();
                throw;
            }
        }
    }

    internal static InvalidDataException Error(string key) => new(Strings.Get("StickyPdf" + key));

    private T WithPage<T>(int index, Func<IntPtr, T> read)
    {
        lock (Gate)
        {
            ObjectDisposedException.ThrowIf(_document == IntPtr.Zero, this);
            var page = Native.FPDF_LoadPage(_document, index);
            if (page == IntPtr.Zero) throw Error("PageFailed");
            try { return read(page); }
            finally { Native.FPDF_ClosePage(page); }
        }
    }

    // Null means the page has content to render for OCR. An empty string means a blank page.
    internal string? ReadText(int index) => WithPage<string?>(index, page =>
    {
        if (Native.FPDFPage_CountObjects(page) == 0) return "";
        var textPage = Native.FPDFText_LoadPage(page);
        if (textPage == IntPtr.Zero) throw Error("PageFailed");
        try
        {
            var count = Native.FPDFText_CountChars(textPage);
            if (count < 0) throw Error("PageFailed");
            if (count > MaxTextLength) throw Error("TooLong");
            if (count == 0) return null;
            var buffer = new ushort[count + 1];
            var written = Native.FPDFText_GetText(textPage, 0, count, buffer);
            if (written <= 1) return null;
            var text = new string(MemoryMarshal.Cast<ushort, char>(buffer.AsSpan(0, written - 1))).Trim();
            return text.Any(c => !char.IsControl(c) && !char.IsWhiteSpace(c) && c != '\uFFFD') ? text.ReplaceLineEndings() : null;
        }
        finally { Native.FPDFText_ClosePage(textPage); }
    });

    internal byte[] RenderForOcr(int index)
    {
        var pixels = WithPage(index, page =>
        {
            var w = Native.FPDF_GetPageWidthF(page);
            var h = Native.FPDF_GetPageHeightF(page);
            if (!(w > 0 && h > 0 && float.IsFinite(w) && float.IsFinite(h))) throw Error("PageFailed");
            // Match the OCR engine's longest input edge, including rotated and oversized pages.
            var scale = Math.Min(200d / 72, 2048d / Math.Max(w, h));
            var width = Math.Max(1, (int)Math.Round(w * scale));
            var height = Math.Max(1, (int)Math.Round(h * scale));
            var bitmap = Native.FPDFBitmap_Create(width, height, 0);
            if (bitmap == IntPtr.Zero) throw Error("PageFailed");
            try
            {
                if (Native.FPDFBitmap_FillRect(bitmap, 0, 0, width, height, 0xffffffff) == 0) throw Error("PageFailed");
                Native.FPDF_RenderPageBitmap(bitmap, page, 0, 0, width, height, 0, 1); // FPDF_ANNOT
                var stride = Native.FPDFBitmap_GetStride(bitmap);
                var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null,
                    Native.FPDFBitmap_GetBuffer(bitmap), checked(stride * height), stride);
                image.Freeze();
                return image;
            }
            finally { Native.FPDFBitmap_Destroy(bitmap); }
        });
        return NoteImageStore.EncodePng(pixels);
    }

    public void Dispose()
    {
        lock (Gate)
        {
            if (_document == IntPtr.Zero) return;
            Native.FPDF_CloseDocument(_document);
            _document = IntPtr.Zero;
            if (--_openDocuments == 0) Native.FPDF_DestroyLibrary();
        }
    }

    private static class Native
    {
        private const string Dll = "pdfium";
        [DllImport(Dll)] internal static extern void FPDF_InitLibrary();
        [DllImport(Dll)] internal static extern void FPDF_DestroyLibrary();
        [DllImport(Dll)] internal static extern IntPtr FPDF_LoadDocument([MarshalAs(UnmanagedType.LPUTF8Str)] string path, IntPtr password);
        [DllImport(Dll)] internal static extern uint FPDF_GetLastError();
        [DllImport(Dll)] internal static extern uint FPDF_GetDocPermissions(IntPtr document);
        [DllImport(Dll)] internal static extern int FPDF_GetPageCount(IntPtr document);
        [DllImport(Dll)] internal static extern void FPDF_CloseDocument(IntPtr document);
        [DllImport(Dll)] internal static extern IntPtr FPDF_LoadPage(IntPtr document, int index);
        [DllImport(Dll)] internal static extern void FPDF_ClosePage(IntPtr page);
        [DllImport(Dll)] internal static extern int FPDFPage_CountObjects(IntPtr page);
        [DllImport(Dll)] internal static extern IntPtr FPDFText_LoadPage(IntPtr page);
        [DllImport(Dll)] internal static extern int FPDFText_CountChars(IntPtr textPage);
        [DllImport(Dll)] internal static extern int FPDFText_GetText(IntPtr textPage, int start, int count, [Out] ushort[] buffer);
        [DllImport(Dll)] internal static extern void FPDFText_ClosePage(IntPtr textPage);
        [DllImport(Dll)] internal static extern float FPDF_GetPageWidthF(IntPtr page);
        [DllImport(Dll)] internal static extern float FPDF_GetPageHeightF(IntPtr page);
        [DllImport(Dll)] internal static extern IntPtr FPDFBitmap_Create(int width, int height, int alpha);
        [DllImport(Dll)] internal static extern int FPDFBitmap_FillRect(IntPtr bitmap, int x, int y, int width, int height, uint color);
        [DllImport(Dll)] internal static extern void FPDF_RenderPageBitmap(IntPtr bitmap, IntPtr page, int x, int y, int width, int height, int rotate, int flags);
        [DllImport(Dll)] internal static extern IntPtr FPDFBitmap_GetBuffer(IntPtr bitmap);
        [DllImport(Dll)] internal static extern int FPDFBitmap_GetStride(IntPtr bitmap);
        [DllImport(Dll)] internal static extern void FPDFBitmap_Destroy(IntPtr bitmap);
    }
}
