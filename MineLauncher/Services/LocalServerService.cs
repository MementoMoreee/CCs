using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MineLauncher.Services;

public sealed record ServerJarInfo(string JarPath, string JavaComponent, int JavaMajor);

/// <summary>Встроенный выделенный сервер Minecraft для игры по локальной сети / Radmin VPN.</summary>
public sealed class LocalServerService
{
    public static string HostRoot => Path.Combine(JsonStore.Root, "hosted");
    public event Action<string>? Output;
    public event Action<int>? Exited;
    private Process? _proc;
    public bool IsRunning { get { try { return _proc is { HasExited: false }; } catch { return false; } } }

    public async Task<ServerJarInfo> PrepareAsync(string version, string dir, IProgress<string>? progress, CancellationToken ct = default)
    {
        Directory.CreateDirectory(dir);
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("MineLauncher/2.0");
        progress?.Report("Получение информации о версии " + version + "…");
        var manifest = JsonDocument.Parse(await http.GetStringAsync("https://piston-meta.mojang.com/mc/game/version_manifest_v2.json", ct));
        string? verUrl = null;
        foreach (var v in manifest.RootElement.GetProperty("versions").EnumerateArray())
            if (v.GetProperty("id").GetString() == version) { verUrl = v.GetProperty("url").GetString(); break; }
        if (verUrl == null) throw new InvalidOperationException($"Версия {version} не найдена в манифесте Mojang.");
        var ver = JsonDocument.Parse(await http.GetStringAsync(verUrl, ct)).RootElement;
        if (!ver.TryGetProperty("downloads", out var dl) || !dl.TryGetProperty("server", out var srv))
            throw new InvalidOperationException($"Для версии {version} нет серверного файла.");
        var url = srv.GetProperty("url").GetString()!;
        var component = "jre-legacy"; var major = 8;
        if (ver.TryGetProperty("javaVersion", out var jv))
        {
            component = jv.GetProperty("component").GetString() ?? component;
            major = jv.GetProperty("majorVersion").GetInt32();
        }
        var jar = Path.Combine(dir, "server.jar");
        if (!File.Exists(jar))
        {
            progress?.Report("Скачивание server.jar…");
            var bytes = await http.GetByteArrayAsync(url, ct);
            await File.WriteAllBytesAsync(jar, bytes, ct);
            progress?.Report("server.jar скачан.");
        }
        return new ServerJarInfo(jar, component, major);
    }

    public string? FindJava(string component, int major, string customPath)
    {
        if (!string.IsNullOrWhiteSpace(customPath) && File.Exists(customPath))
            return customPath.EndsWith("javaw.exe", StringComparison.OrdinalIgnoreCase) ? customPath[..^5] + ".exe" : customPath;
        try
        {
            var instances = Path.Combine(JsonStore.Root, "instances");
            if (Directory.Exists(instances))
                foreach (var inst in Directory.GetDirectories(instances))
                {
                    var rt = Path.Combine(inst, "runtime", component);
                    if (!Directory.Exists(rt)) continue;
                    var java = Directory.EnumerateFiles(rt, "java.exe", SearchOption.AllDirectories).FirstOrDefault();
                    if (java != null) return java;
                }
        }
        catch { }
        var home = Environment.GetEnvironmentVariable("JAVA_HOME");
        if (!string.IsNullOrEmpty(home) && File.Exists(Path.Combine(home, "bin", "java.exe"))) return Path.Combine(home, "bin", "java.exe");
        foreach (var d in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try { var p = Path.Combine(d.Trim('"'), "java.exe"); if (File.Exists(p)) return p; } catch { }
        }
        return null;
    }

    private static void SetProperty(string file, string key, string value)
    {
        var lines = File.Exists(file) ? File.ReadAllLines(file).ToList() : new List<string>();
        var idx = lines.FindIndex(l => l.StartsWith(key + "=", StringComparison.Ordinal));
        if (idx >= 0) lines[idx] = $"{key}={value}"; else lines.Add($"{key}={value}");
        File.WriteAllLines(file, lines);
    }

    public void Start(string java, string dir, int ramMb, int port, bool offlineMode, string motd)
    {
        if (IsRunning) return;
        File.WriteAllText(Path.Combine(dir, "eula.txt"), "eula=true\n");
        var props = Path.Combine(dir, "server.properties");
        SetProperty(props, "server-port", port.ToString());
        SetProperty(props, "online-mode", offlineMode ? "false" : "true");
        SetProperty(props, "motd", Regex.Replace(motd, @"[\r\n=]", " "));

        var psi = new ProcessStartInfo(java)
        {
            WorkingDirectory = dir, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true
        };
        psi.ArgumentList.Add($"-Xmx{ramMb}M");
        psi.ArgumentList.Add("-Xms512M");
        psi.ArgumentList.Add("-jar");
        psi.ArgumentList.Add("server.jar");
        psi.ArgumentList.Add("nogui");
        var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
        p.OutputDataReceived += (_, e) => { if (e.Data != null) Output?.Invoke(e.Data); };
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) Output?.Invoke(e.Data); };
        p.Exited += (_, _) => { int code = -1; try { code = p.ExitCode; } catch { } Exited?.Invoke(code); };
        p.Start();
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        _proc = p;
    }

    public void SendCommand(string cmd)
    {
        try { if (IsRunning) _proc!.StandardInput.WriteLine(cmd); } catch { }
    }

    public void Stop()
    {
        var p = _proc;
        if (p == null) return;
        try
        {
            if (!p.HasExited)
            {
                p.StandardInput.WriteLine("stop");
                if (!p.WaitForExit(15000)) p.Kill(true);
            }
        }
        catch { try { p.Kill(true); } catch { } }
    }
}
