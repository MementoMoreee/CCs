using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace MineLauncher.Services;

/// <summary>Локальная защита админ-раздела. Для публичного лаунчера права нужно проверять на сервере.</summary>
public static class AdminSecurity
{
    private sealed class AdminCredential { public string Salt { get; set; } = ""; public string Hash { get; set; } = ""; }
    private static string FilePath => Path.Combine(JsonStore.Root, "admin-credential.json");
    public static bool IsConfigured => File.Exists(FilePath);

    public static bool Setup(string password)
    {
        if (password.Length < 10) return false;
        Directory.CreateDirectory(JsonStore.Root);
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, 210_000, HashAlgorithmName.SHA256, 32);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(new AdminCredential { Salt = Convert.ToBase64String(salt), Hash = Convert.ToBase64String(hash) }));
        return true;
    }

    public static bool Verify(string password)
    {
        try
        {
            var credential = JsonSerializer.Deserialize<AdminCredential>(File.ReadAllText(FilePath));
            if (credential == null) return false;
            var salt = Convert.FromBase64String(credential.Salt);
            var expected = Convert.FromBase64String(credential.Hash);
            var actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, 210_000, HashAlgorithmName.SHA256, expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch { return false; }
    }
}
