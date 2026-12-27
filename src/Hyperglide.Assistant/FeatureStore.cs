using System.Security.Cryptography;
using System.Text.Json;
namespace Hyperglide.Assistant;

/// <summary>What a feature keeps: one encrypted file, read once and written whole. UI thread.</summary>
public sealed class FeatureStore<T>(string path, Func<byte[], byte[]> protect, Func<byte[], byte[]> unprotect) where T : class, new()
{
    private T? value;
    private bool isHeld;

    /// <summary>Change it and call Save.</summary>
    public T Value => value ??= Load();

    /// <summary>False when it couldn't be written; it stays in memory and goes out with the next save.</summary>
    public bool Save()
    {
        var data = Value;
        if (isHeld) return false; // What is in the file is unknown: writing would lose it.
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            FileRetry.WriteThrough(path + ".new", protect(JsonSerializer.SerializeToUtf8Bytes(data)));
            FileRetry.Replace(path + ".new", path);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException) { return false; }
    }

    private T Load()
    {
        try { return JsonSerializer.Deserialize<T>(unprotect(FileRetry.Run(() => File.ReadAllBytes(path)))) ?? new(); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { }
        catch (Exception e) when (e is JsonException or CryptographicException or NotSupportedException)
        {
            try { File.Move(path, path + ".damaged", true); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { isHeld = true; }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { isHeld = true; }
        return new();
    }
}
