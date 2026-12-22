using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace MineLauncher.Services;

/// <summary>
/// Downloads specific CurseForge files by project ID and file ID.
/// Requires an approved CurseForge API key. Keep your key private.
/// </summary>
public sealed class CurseForgeService
{
    private readonly HttpClient _http = new();
    private readonly string _apiKey;
    private const string ApiBase = "https://api.curseforge.com/v1";

    public CurseForgeService(string apiKey)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException("Укажи одобренный CurseForge API key в настройках лаунчера.");
        _apiKey = apiKey.Trim();
    }

    public async Task DownloadFileAsync(int projectId, int fileId, string modsDirectory, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        if (projectId <= 0 || fileId <= 0) throw new ArgumentException("Project ID и File ID должны быть положительными числами.");
        Directory.CreateDirectory(modsDirectory);
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{ApiBase}/mods/{projectId}/files/{fileId}");
        request.Headers.Add("x-api-key", _apiKey);
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var data = doc.RootElement.GetProperty("data");
        var url = data.TryGetProperty("downloadUrl", out var urlEl) ? urlEl.GetString() : null;
        var fileName = data.GetProperty("fileName").GetString();
        if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(fileName))
            throw new InvalidOperationException("CurseForge не вернул ссылку загрузки. Файл может быть недоступен для сторонней загрузки или требовать разрешения автора.");
        if (!fileName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Файл {fileName} не является .jar модом.");
        var destination = Path.Combine(modsDirectory, Path.GetFileName(fileName));
        progress?.Report($"Скачивание {fileName}…");
        using var downloadRequest = new HttpRequestMessage(HttpMethod.Get, url);
        // CurseForge announced CDN API-key enforcement for direct downloads; send the key.
        downloadRequest.Headers.Add("x-api-key", _apiKey);
        using var download = await _http.SendAsync(downloadRequest, HttpCompletionOption.ResponseHeadersRead, ct);
        download.EnsureSuccessStatusCode();
        await using (var input = await download.Content.ReadAsStreamAsync(ct))
        await using (var output = File.Create(destination))
            await input.CopyToAsync(output, ct);

        // If CurseForge provides a SHA-1, verify the downloaded content.
        if (data.TryGetProperty("hashes", out var hashes) && hashes.ValueKind == JsonValueKind.Array)
        {
            foreach (var hash in hashes.EnumerateArray())
            {
                if (hash.TryGetProperty("algo", out var algo) && algo.GetInt32() == 1 &&
                    hash.TryGetProperty("value", out var value))
                {
                    await using var stream = File.OpenRead(destination);
                    var actual = Convert.ToHexString(await SHA1.HashDataAsync(stream, ct)).ToLowerInvariant();
                    if (!actual.Equals(value.GetString(), StringComparison.OrdinalIgnoreCase))
                    {
                        File.Delete(destination);
                        throw new InvalidDataException($"SHA-1 не совпал для {fileName}; файл удалён.");
                    }
                    break;
                }
            }
        }
        progress?.Report($"Готово: {fileName}");
    }
}
