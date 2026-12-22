using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Security.Cryptography;
using Aurora;
using MineLauncher.Services;

static class LauncherTests
{
    static void Check(bool success, string name)
    {
        if (!success) throw new Exception(name);
        Console.WriteLine("PASS " + name);
    }

    public static async Task Worlds()
    {
        var list = new FriendWorlds();
        var now = DateTime.UtcNow;
        var friend = new FriendWorld("Valley", "127.0.0.1:43210", "Aurora Link");
        list.Observe(new LanGame { Host = "127.0.0.1", Port = 43210, Motd = "Valley", LastSeen = now });
        Check(list.List([friend], now).Single().Name == "Valley", "LAN + Aurora deduplication");
        Check(list.List([], now.AddSeconds(16)).Length == 0, "expired announcement");
        Check(list.List([friend], now).Single().Address == friend.Address, "friend without multicast");
        Check(list.List([], now).Length == 0, "friend disconnected");

        using var cts = new CancellationTokenSource(5000);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port, cts.Token);
        using var mc = await listener.AcceptTcpClientAsync(cts.Token);
        var read = FriendWorlds.MinecraftStatusAsync(client.GetStream(), "127.0.0.1", port, cts.Token);
        var request = new byte[22];
        await mc.GetStream().ReadExactlyAsync(request, cts.Token);
        Check(request[0] == 19 && request[^2] == 1 && request[^1] == 0, "Minecraft status request");
        var json = Encoding.UTF8.GetBytes("""{"version":{"name":"1.21.1"},"description":"Hello"}""");
        byte[] response = [(byte)(json.Length + 2), 0, (byte)json.Length, ..json];
        await mc.GetStream().WriteAsync(response, cts.Token);
        Check(await read, "Minecraft status response");
        await mc.GetStream().WriteAsync(new byte[] { 4, 1, 2, 3, 4 }, cts.Token);
        Check(!await FriendWorlds.MinecraftStatusAsync(client.GetStream(), "127.0.0.1", port, cts.Token), "non-Minecraft reply rejected");
    }

    sealed class Fixture : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("sample") });
    }

    public static async Task Packs(bool live)
    {
        var root = Directory.CreateTempSubdirectory("aurora-tests-").FullName;
        try
        {
            using var client = live ? new HttpClient() : new HttpClient(new Fixture());
            var store = new PackStore(root, client);
            var progress = new Progress<string>();
            if (live)
            {
                foreach (var pack in PackStore.Catalog)
                {
                    await store.InstallAsync(pack, null, progress, default);
                    foreach (var file in pack.Files)
                    {
                        using var jar = ZipFile.OpenRead(Path.Combine(root, pack.Folder, file.Path));
                        Check(jar.GetEntry("fabric.mod.json") != null, pack.Title + " " + file.Path);
                    }
                }
                Check(store.Installed().Count() == PackStore.Catalog.Length, "reopen installed packs");
                return;
            }

            var archive = Path.Combine(root, "sample.mrpack");
            using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
            {
                using (var writer = new StreamWriter(zip.CreateEntry("modrinth.index.json").Open()))
                    writer.Write(JsonSerializer.Serialize(new {
                        formatVersion = 1, game = "minecraft", name = "Test",
                        dependencies = new Dictionary<string, string> { ["minecraft"] = "1.21.1", ["fabric-loader"] = "0.16.14" },
                        files = new[] { new { path = "mods/sample.jar", downloads = new[] { "https://cdn.modrinth.com/test.jar" },
                            hashes = new { sha512 = Convert.ToHexString(SHA512.HashData("sample"u8)) } } }
                    }));
                using var config = new StreamWriter(zip.CreateEntry("overrides/config/game.txt").Open());
                config.Write("settings");
            }
            using var input = ZipFile.OpenRead(archive);
            var imported = PackStore.ReadPack(input);
            await store.InstallAsync(imported, input, progress, default);
            Check(File.ReadAllText(Path.Combine(root, imported.Folder, "config/game.txt")) == "settings", "mrpack overrides");
            Check(store.Installed().Single().Loader == "0.16.14", "mrpack metadata");
            foreach (var bad in new[] { imported.Files[0] with { Hash = new string('0', 128) },
                imported.Files[0] with { Path = "mods/../../bad.jar" } })
            {
                try { await store.InstallAsync(imported with { Id = "bad", Files = [bad] }, null, progress, default); }
                catch (InvalidDataException) { continue; }
                throw new Exception("Invalid archive accepted");
            }
            Check(Directory.GetDirectories(root).Length == 1, "failed hash and invalid path leave no partial installs");
        }
        finally { Directory.Delete(root, true); }
    }
}
