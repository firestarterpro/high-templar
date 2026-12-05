using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace HighTemplar.Persistence;

/// <summary>Locations under the 2.0 state root (<c>%LOCALAPPDATA%\HighTemplar2\</c>). The prototype's folder is never written.</summary>
public sealed record HighTemplarPaths(string Root)
{
    public string Settings => Path.Combine(Root, "settings.dat");
    public string Transcripts => Path.Combine(Root, "transcripts.dat");
    public string Glossary => Path.Combine(Root, "glossary.dat");
    public string Projects => Path.Combine(Root, "projects.dat");
    public string Usage => Path.Combine(Root, "usage.json");
    public string MigrationMarker => Path.Combine(Root, "migration.json");
    public string Logs => Path.Combine(Root, "logs");

    public static HighTemplarPaths ForCurrentUser()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create);
        if (!Path.IsPathFullyQualified(local)) throw new InvalidOperationException("Windows did not resolve an absolute Local AppData directory.");
        return new(Path.Combine(local, "HighTemplar2"));
    }

    /// <summary>Default location of the prototype's protected state, used only as a read-only migration source.</summary>
    public static string PrototypeStatePath()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(local, "High Templar", "state.dat");
    }
}

public interface IBlobProtector
{
    byte[] Protect(byte[] data);
    byte[] Unprotect(byte[] data);
}

/// <summary>Windows DPAPI, CurrentUser scope (same protection scope as the prototype).</summary>
[SupportedOSPlatform("windows")]
public sealed class DpapiBlobProtector : IBlobProtector
{
    public byte[] Protect(byte[] data) => ProtectedData.Protect(data, null, DataProtectionScope.CurrentUser);
    public byte[] Unprotect(byte[] data) => ProtectedData.Unprotect(data, null, DataProtectionScope.CurrentUser);
}

public sealed class StateAccessException(string operation, string path, Exception cause)
    : Exception($"{operation}. Path: {path}. {cause.GetType().Name}", cause);

internal static class Json
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() }
    };
}

/// <summary>Atomic protected file: encrypt, write a temp file, replace. A crash leaves the old file intact.</summary>
public sealed class ProtectedFile(string path, IBlobProtector protector)
{
    public string Path => path;
    public bool Exists => File.Exists(path);

    public T? Read<T>()
    {
        byte[] encrypted;
        try { encrypted = File.ReadAllBytes(path); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return default; }
        catch (Exception e) { throw new StateAccessException("Read protected state", path, e); }
        byte[] json;
        try { json = protector.Unprotect(encrypted); }
        catch (Exception e) { throw new StateAccessException("Decrypt state for the current Windows user", path, e); }
        try { return JsonSerializer.Deserialize<T>(json, Json.Options); }
        catch (Exception e) { throw new StateAccessException("Read state format", path, e); }
        finally { Array.Clear(json); }
    }

    public void Write<T>(T value)
    {
        string? directory = System.IO.Path.GetDirectoryName(path);
        try
        {
            if (directory is { Length: > 0 }) Directory.CreateDirectory(directory);
            byte[] plain = JsonSerializer.SerializeToUtf8Bytes(value, Json.Options);
            byte[] sealedBytes;
            try { sealedBytes = protector.Protect(plain); } finally { Array.Clear(plain); }
            string temp = path + ".tmp";
            File.WriteAllBytes(temp, sealedBytes);
            File.Move(temp, path, true);
        }
        catch (Exception e) when (e is not StateAccessException) { throw new StateAccessException("Write protected state", path, e); }
    }
}
