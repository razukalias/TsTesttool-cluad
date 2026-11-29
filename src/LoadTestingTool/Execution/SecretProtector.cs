using System.Security.Cryptography;
using System.Text;

namespace LoadTestingTool.Execution;

/// <summary>
/// Keeps a password out of the workbook: the cell holds <c>enc:v1:…</c> (AES-256-GCM) and the runner decrypts it in memory when the step runs.
/// The key is a random 32-byte file in the user's own application-data folder, created the first time a password is saved, and is readable only by that user
/// (file mode 600 on Linux and macOS, the user's profile folder on Windows). So the workbook alone is useless to anyone else, and a password saved on one
/// machine or by one user decrypts only there; on another machine it is set again with <b>Set password…</b>.
/// </summary>
public sealed class SecretProtector
{
    public const string Prefix = "enc:v1:";
    private readonly string _keyFile;

    public SecretProtector(string? keyFile = null) => _keyFile = keyFile ?? DefaultKeyFile();

    public static string DefaultKeyFile() => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DataEngine", "secret.key");

    public static bool IsProtected(string? text) => text is not null && text.TrimStart().StartsWith(Prefix, StringComparison.Ordinal);

    /// <summary>Encrypts <paramref name="plain"/>; creates the key file when there is none.</summary>
    public string Protect(string plain)
    {
        var key = ReadKey(create: true)!;
        var nonce = RandomNumberGenerator.GetBytes(12);
        var data = Encoding.UTF8.GetBytes(plain);
        var cipher = new byte[data.Length];
        var tag = new byte[16];
        using (var aes = new AesGcm(key, 16)) aes.Encrypt(nonce, data, cipher, tag);
        return Prefix + Convert.ToBase64String(nonce.Concat(tag).Concat(cipher).ToArray());
    }

    /// <summary>The clear text of an <c>enc:v1:</c> value; any other text is returned as it is.</summary>
    public string Unprotect(string text)
    {
        if (!IsProtected(text)) return text;
        const string Reason = "The saved password cannot be read on this computer or by this user. It was saved on another machine or by another user, or the key file was lost: set the password again with Set password…";
        var key = ReadKey(create: false) ?? throw new InvalidDataException(Reason);
        try
        {
            var raw = Convert.FromBase64String(text.Trim()[Prefix.Length..]);
            if (raw.Length < 28) throw new InvalidDataException(Reason);
            var plain = new byte[raw.Length - 28];
            using var aes = new AesGcm(key, 16);
            aes.Decrypt(raw.AsSpan(0, 12), raw.AsSpan(28), raw.AsSpan(12, 16), plain);
            return Encoding.UTF8.GetString(plain);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException) { throw new InvalidDataException(Reason); }
    }

    private byte[]? ReadKey(bool create)
    {
        if (File.Exists(_keyFile))
        {
            var existing = File.ReadAllBytes(_keyFile);
            if (existing.Length == 32) return existing;
            if (!create) return null;
        }
        else if (!create) return null;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_keyFile))!);
        var key = RandomNumberGenerator.GetBytes(32);
        File.WriteAllBytes(_keyFile, key);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(_keyFile, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        return key;
    }
}

/// <summary>Builds the connection string of a SQL step that carries it in its StepConfig: the <c>{password}</c> marker is filled with the decrypted password at the last moment.</summary>
public static class SqlConnectionStrings
{
    public const string PasswordMarker = "{password}";

    public static string Build(string connectionString, string? password, SecretProtector protector, Func<string, string> resolve)
    {
        var text = resolve(connectionString);
        if (string.IsNullOrWhiteSpace(password)) return text;
        var clear = protector.Unprotect(resolve(password));
        // a password may hold ; or " : quote it so it stays one value
        var value = clear.IndexOfAny([';', '"', '\'', '=', ' ']) >= 0 ? "\"" + clear.Replace("\"", "\"\"") + "\"" : clear;
        return text.Contains(PasswordMarker, StringComparison.OrdinalIgnoreCase)
            ? text.Replace(PasswordMarker, value, StringComparison.OrdinalIgnoreCase)
            : text.TrimEnd().TrimEnd(';') + ";Password=" + value;
    }

    /// <summary>For logs: any Password= or Pwd= value is hidden, in case someone typed it into the string.</summary>
    public static string Mask(string connectionString)
        => System.Text.RegularExpressions.Regex.Replace(connectionString, "(?i)\\b(password|pwd)\\s*=\\s*(\"[^\"]*\"|'[^']*'|[^;]*)", "$1=***");
}
