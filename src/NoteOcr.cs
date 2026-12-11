using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;

namespace DesktopStickyNotes;

internal static partial class NoteOcr
{
    private static readonly HttpClient LocalService = new(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false, UseCookies = false })
    {
        BaseAddress = new Uri("http://127.0.0.1:1224"), Timeout = TimeSpan.FromMinutes(2), MaxResponseContentBufferSize = 4 * 1024 * 1024
    };

    internal static async Task<bool> HasLocalServiceAsync(CancellationToken cancellation)
    {
        using var probe = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        probe.CancelAfter(TimeSpan.FromMilliseconds(1200));
        try
        {
            using var response = await LocalService.GetAsync("/api/ocr/get_options", probe.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return false;
            using var options = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(probe.Token).ConfigureAwait(false));
            return options.RootElement.ValueKind == JsonValueKind.Object && options.RootElement.TryGetProperty("data.format", out var format) &&
                format.ValueKind == JsonValueKind.Object && format.TryGetProperty("optionsList", out _);
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested) { return false; }
        catch (HttpRequestException) { return false; }
        catch (JsonException) { return false; }
    }

    internal static async Task<string> RecognizeAsync(byte[] image, bool useLocalService, CancellationToken cancellation)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation, Lifetime.Token);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        if (!useLocalService) return await RunRapidAsync(image, timeout.Token).ConfigureAwait(false);
        var request = new { base64 = image, options = new Dictionary<string, string> { ["data.format"] = "text", ["tbpu.parser"] = "multi_line" } };
        using var response = await LocalService.PostAsJsonAsync("/api/ocr", request, timeout.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return ResultText(await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false));
    }

    internal static string ResultText(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var code = root.GetProperty("code").GetInt32();
        if (code == 101) return "";
        if (code != 100) throw new InvalidDataException($"{Strings.Get("StickyOcrFailed")} ({code})");
        var data = root.GetProperty("data");
        if (data.ValueKind == JsonValueKind.String) return (data.GetString() ?? "").ReplaceLineEndings();
        var blocks = data.EnumerateArray().OrderBy(block => block.GetProperty("box")[0][1].GetDouble())
            .ThenBy(block => block.GetProperty("box")[0][0].GetDouble());
        return string.Join(Environment.NewLine, blocks.Select(block => block.GetProperty("text").GetString()));
    }
}
