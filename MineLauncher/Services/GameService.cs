using System.Diagnostics;
using System.IO;
using System.Net.Http;
using CmlLib.Core;
using CmlLib.Core.Auth;
using CmlLib.Core.ModLoaders.FabricMC;
using CmlLib.Core.ProcessBuilder;
using MineLauncher.Models;

namespace MineLauncher.Services;

public sealed record LaunchResult(Process Process, string LogPath);

/// <summary>
/// Установка и запуск клиента.
/// ГЛАВНОЕ ИСПРАВЛЕНИЕ «вылета с кодом 1»: раньше после установки Fabric его библиотеки
/// не скачивались (InstallAsync вызывался только для ванильной версии), и игра падала
/// с ClassNotFoundException. Теперь после Fabric вызывается InstallAsync для fabric-версии.
/// Плюс: Fabric ставится только если он реально нужен (есть моды), а вывод игры пишется в журнал.
/// </summary>
public static class GameService
{
    public static string InstanceDir(ServerEntry s) => Path.Combine(JsonStore.Root, "instances", Util.SafeName(s.Name));
    public static string LogDir => Path.Combine(JsonStore.Root, "logs");

    public static async Task<LaunchResult> LaunchAsync(
        ServerEntry server, MSession session, LauncherSettings settings,
        IProgress<(string Text, double? Percent)> progress,
        Action<int, string, string> onExit, CancellationToken ct = default)
    {
        var instance = InstanceDir(server);
        Directory.CreateDirectory(instance);
        Directory.CreateDirectory(LogDir);
        var path = new MinecraftPath(instance);
        var version = server.MinecraftVersion.Trim();
        if (version.Length == 0) throw new InvalidOperationException("Не указана версия Minecraft.");

        MinecraftLauncher NewLauncher()
        {
            var l = new MinecraftLauncher(path);
            l.FileProgressChanged += (_, a) =>
            {
                var total = Math.Max(1, a.TotalTasks);
                progress.Report(($"Подготовка: {a.Name} ({a.ProgressedTasks}/{total})", a.ProgressedTasks * 100.0 / total));
            };
            return l;
        }

        var launcher = NewLauncher();
        progress.Report(($"Установка Minecraft {version}…", 0));
        await launcher.InstallAsync(version, ct);

        var mods = Util.ParseModIds(server.CurseForgeModIds);
        var launchVersion = version;
        if (server.UseFabric || mods.Count > 0)
        {
            progress.Report(("Установка Fabric…", null));
            var fabric = new FabricInstaller(new HttpClient());
            launchVersion = string.IsNullOrWhiteSpace(server.FabricLoaderVersion)
                ? await fabric.Install(version, path)
                : await fabric.Install(version, server.FabricLoaderVersion, path);

            // Новый лаунчер, чтобы он увидел только что созданный fabric-профиль,
            // и докачка библиотек Fabric (именно этого шага раньше не было).
            launcher = NewLauncher();
            progress.Report(("Загрузка библиотек Fabric…", 0));
            await launcher.InstallAsync(launchVersion, ct);
        }

        var modsDir = Path.Combine(instance, "mods");
        Directory.CreateDirectory(modsDir);
        if (mods.Count > 0)
        {
            if (string.IsNullOrWhiteSpace(settings.CurseForgeApiKey))
                throw new InvalidOperationException("Для модов CurseForge нужен API key (Настройки).");
            var cf = new CurseForgeService(settings.CurseForgeApiKey);
            var textProgress = new Progress<string>(s => progress.Report((s, null)));
            foreach (var (p, f) in mods) await cf.DownloadFileAsync(p, f, modsDir, textProgress, ct);
        }

        var options = new MLaunchOption
        {
            Session = session,
            MaximumRamMb = settings.RamMb
        };
        if (!string.IsNullOrWhiteSpace(server.Address))
        {
            var (host, port) = Util.ParseAddress(server.Address);
            options.ServerIp = host;
            options.ServerPort = port;
        }
        progress.Report(($"Запуск {launchVersion}…", 100));
        var process = await launcher.BuildProcessAsync(launchVersion, options);
        if (!string.IsNullOrWhiteSpace(settings.JavaPath) && File.Exists(settings.JavaPath))
            process.StartInfo.FileName = settings.JavaPath;

        var logPath = Path.Combine(LogDir, $"launch-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
        var writer = new StreamWriter(new FileStream(logPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite)) { AutoFlush = true };
        var args = process.StartInfo.Arguments ?? "";
        if (!string.IsNullOrEmpty(session.AccessToken)) args = args.Replace(session.AccessToken, "***");
        writer.WriteLine($"Start: {DateTime.Now:O}");
        writer.WriteLine($"Minecraft: {version}  Профиль запуска: {launchVersion}  Игрок: {session.Username}");
        writer.WriteLine($"Instance: {instance}");
        writer.WriteLine($"Java: {process.StartInfo.FileName}");
        writer.WriteLine($"Args: {args}");
        writer.WriteLine("----- вывод игры -----");

        var tail = new Queue<string>();
        void OnLine(string? line)
        {
            if (line == null) return;
            lock (writer)
            {
                try { writer.WriteLine(line); } catch { }
                tail.Enqueue(line);
                while (tail.Count > 25) tail.Dequeue();
            }
        }

        process.StartInfo.UseShellExecute = false;
        process.StartInfo.CreateNoWindow = true;
        process.StartInfo.RedirectStandardOutput = true;
        process.StartInfo.RedirectStandardError = true;
        process.OutputDataReceived += (_, e) => OnLine(e.Data);
        process.ErrorDataReceived += (_, e) => OnLine(e.Data);
        process.EnableRaisingEvents = true;
        process.Exited += (_, _) =>
        {
            try
            {
                process.WaitForExit(); // дочитать выводы
                string text;
                lock (writer) { writer.WriteLine($"----- завершено {DateTime.Now:O}, код {process.ExitCode} -----"); text = string.Join("\n", tail); }
                onExit(process.ExitCode, logPath, text);
            }
            catch { }
        };
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return new LaunchResult(process, logPath);
    }
}
