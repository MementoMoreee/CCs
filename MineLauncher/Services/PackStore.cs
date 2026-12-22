using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MineLauncher.Services;

public record PackFile(string Path, string Url, string Hash);
public record Pack(string Id, string Title, string Minecraft, string Loader, string Summary, PackFile[] Files)
{
    public string Folder => "aurora-pack-" + Id;
    public string Label => $"{Title}  ·  {Minecraft}";
}

public sealed class PackStore(string root, HttpClient http)
{
    const long MaxFile = 128L << 20;
    const long MaxTotal = 2L << 30;
    static readonly PackFile Api = new("mods/fabric-api.jar",
        "https://github.com/FabricMC/fabric-api/releases/download/0.116.5%2B1.21.1/fabric-api-0.116.5%2B1.21.1.jar",
        "0e66918a77abbfac7b564e7002e608fe7d3213c773f05844166032e7eae9569c");
    static readonly PackFile Lithium = new("mods/lithium.jar",
        "https://github.com/CaffeineMC/lithium/releases/download/mc1.21.1-0.15.4/lithium-fabric-0.15.4%2Bmc1.21.1.jar",
        "92329d98c57f5a22091a0adb509fdb1d60113a5602c708b799b13134bad13baa");
    static readonly PackFile Culling = new("mods/entityculling.jar",
        "https://github.com/tr7zw/EntityCulling/releases/download/1.12.3/entityculling-fabric-1.12.3-mc1.21.1.jar",
        "6bb30c1998c26563ba8b95cdc191cda8490a941c823149c4300a363353ae5175");
    static readonly PackFile Skins = new("mods/skinlayers3d.jar",
        "https://github.com/tr7zw/3d-Skin-Layers/releases/download/1.12.0/skinlayers3d-fabric-1.12.0-mc1.21.1.jar",
        "c5103d5542ee1d3d5e72c2bee07b989069c8cf6efb2ce17a476f07035d5bb9a5");

    public static readonly Pack[] Catalog =
    [
        new("lite-1", "Aurora Lite", "1.21.1", "0.16.14",
            "Fabric API, Lithium и Entity Culling. Оптимизация мира и отрисовки.", [Api, Lithium, Culling]),
        new("plus-1", "Aurora Plus", "1.21.1", "0.16.14",
            "Все моды Lite и 3D Skin Layers для объёмных деталей скина.", [Api, Lithium, Culling, Skins])
    ];

    static bool VersionOk(string? version) => version != null && Regex.IsMatch(version, @"\A[0-9]+(\.[0-9]+){1,3}\z");
    static bool Valid(Pack p) => p.Id != null && Regex.IsMatch(p.Id, @"\A[a-z0-9-]{1,64}\z")
        && VersionOk(p.Minecraft) && VersionOk(p.Loader) && p.Title is { Length: > 0 and <= 100 };

    public IEnumerable<Pack> Installed()
    {
        if (!Directory.Exists(root)) yield break;
        foreach (var dir in Directory.EnumerateDirectories(root, "aurora-pack-*"))
        {
            Pack? p;
            try { p = JsonSerializer.Deserialize<Pack>(File.ReadAllText(Path.Combine(dir, "aurora.json"))); }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { continue; }
            if (p != null && Valid(p) && Path.GetFileName(dir) == p.Folder) yield return p;
        }
    }

    static string SafePath(string path)
    {
        var parts = path.Split('/');
        if (parts.Length < 2 || parts[0] is not ("mods" or "config" or "resourcepacks" or "shaderpacks" or "defaultconfigs" or "kubejs")
            || path.Length > 240 || parts.Any(x => x.Length == 0 || x.EndsWith('.') || x.EndsWith(' ') ||
                x.IndexOfAny("<>:\"\\|?*".ToCharArray()) >= 0 || x.Any(char.IsControl) ||
                Regex.IsMatch(x, @"^(con|nul|prn|aux|com[0-9]|lpt[0-9])(\.|$)", RegexOptions.IgnoreCase)))
            throw new InvalidDataException($"Недопустимый путь в сборке: {path}");
        return path;
    }

    public static Pack ReadPack(ZipArchive zip)
    {
        var index = zip.GetEntry("modrinth.index.json");
        if (index == null || index.Length > 4_000_000 || zip.Entries.Count > 8192)
            throw new InvalidDataException("Проверь формат .mrpack.");
        using var input = index.Open();
        using var document = JsonDocument.Parse(input);
        var data = document.RootElement;
        var deps = data.GetProperty("dependencies");
        if (data.GetProperty("formatVersion").GetInt32() != 1 || data.GetProperty("game").GetString() != "minecraft"
            || !deps.TryGetProperty("fabric-loader", out var loader))
            throw new InvalidDataException("Поддерживаются сборки Minecraft Java для Fabric.");
        var files = new List<PackFile>();
        foreach (var f in data.GetProperty("files").EnumerateArray())
        {
            if (f.TryGetProperty("env", out var env) && env.TryGetProperty("client", out var client) &&
                client.GetString() == "unsupported") continue;
            var url = f.GetProperty("downloads").EnumerateArray().Select(e => e.GetString())
                .FirstOrDefault(u => Uri.TryCreate(u, UriKind.Absolute, out var uri) && uri.Scheme == "https"
                    && uri.Host == "cdn.modrinth.com" && uri.IsDefaultPort && uri.UserInfo == "");
            var hash = f.GetProperty("hashes").GetProperty("sha512").GetString();
            if (url == null || hash?.Length != 128 || !hash.All(char.IsAsciiHexDigit) || files.Count >= 1024)
                throw new InvalidDataException("Нужны файлы с CDN Modrinth и проверкой SHA-512.");
            files.Add(new(SafePath(f.GetProperty("path").GetString()!), url, hash));
        }
        var pack = new Pack(Guid.NewGuid().ToString("N"), data.GetProperty("name").GetString()!,
            deps.GetProperty("minecraft").GetString()!, loader.GetString()!, "Импорт Modrinth", files.ToArray());
        if (!Valid(pack)) throw new InvalidDataException("Неподдерживаемое название или версия сборки.");
        return pack;
    }

    public async Task InstallAsync(Pack pack, ZipArchive? zip, IProgress<string> progress, CancellationToken ct)
    {
        if (!Valid(pack)) throw new InvalidDataException();
        ct.ThrowIfCancellationRequested();
        Directory.CreateDirectory(root);
        var target = Path.Combine(root, pack.Folder);
        var stage = Path.Combine(root, ".install-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        long total = 0;
        var buffer = new byte[81920];
        var verified = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        async Task CopyAsync(Stream source, string relative, string? hash, bool replace = false)
        {
            var path = Path.Combine(stage, SafePath(relative));
            if (replace && verified.Contains(path)) throw new InvalidDataException("Конфликт файлов сборки: " + relative);
            if (hash != null) verified.Add(path);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await using var output = new FileStream(path, replace ? FileMode.Create : FileMode.CreateNew, FileAccess.Write);
            using var digest = IncrementalHash.CreateHash(hash?.Length == 64 ? HashAlgorithmName.SHA256 : HashAlgorithmName.SHA512);
            int n;
            while ((n = await source.ReadAsync(buffer, ct)) > 0)
            {
                if ((total += n) > MaxTotal || output.Length + n > MaxFile)
                    throw new InvalidDataException("Превышен размер сборки или файла.");
                digest.AppendData(buffer, 0, n);
                await output.WriteAsync(buffer.AsMemory(0, n), ct);
            }
            if (hash != null && !Convert.ToHexString(digest.GetHashAndReset()).Equals(hash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Ошибка проверки файла " + relative);
        }

        try
        {
            int number = 0;
            foreach (var file in pack.Files)
            {
                progress.Report($"{++number}/{pack.Files.Length}   ·   {Path.GetFileName(file.Path)}");
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromMinutes(2));
                using var response = await http.GetAsync(file.Url, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                response.EnsureSuccessStatusCode();
                await using var stream = await response.Content.ReadAsStreamAsync(ct);
                await CopyAsync(stream, file.Path, file.Hash);
            }
            if (zip != null)
                foreach (var prefix in new[] { "overrides/", "client-overrides/" })
                    foreach (var file in zip.Entries.Where(x => x.FullName.StartsWith(prefix, StringComparison.Ordinal) && x.Name != ""))
                    {
                        using var stream = file.Open();
                        await CopyAsync(stream, file.FullName[prefix.Length..], null, true);
                    }
            await File.WriteAllTextAsync(Path.Combine(stage, "aurora.json"), JsonSerializer.Serialize(pack), ct);
            ct.ThrowIfCancellationRequested();
            Directory.Move(stage, target);
        }
        finally { if (Directory.Exists(stage)) Directory.Delete(stage, true); }
    }
}
