using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SearchWin.Store;

/// <summary>
/// Storage paths, atomic writes (temp file + File.Replace), and quarantine for unreadable files.
/// </summary>
public static class StorePaths
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true
    };

    /// <summary>The same, written without indentation: for the long files (history) that are read at launch.</summary>
    public static readonly JsonSerializerOptions CompactJsonOptions = new(JsonOptions) { WriteIndented = false };

    public static string DefaultRootFolder()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "SearchWin");
    }

    public static string FilePath(string rootFolder, string fileName) =>
        Path.Combine(rootFolder, fileName);

    /// <summary>
    /// Moves a corrupt JSON file aside as &lt;stem&gt;.unreadable-&lt;stamp&gt;.json.
    /// </summary>
    public static string? Quarantine(string filePath)
    {
        if (!File.Exists(filePath))
            return null;

        var dir = Path.GetDirectoryName(filePath) ?? ".";
        var stem = Path.GetFileNameWithoutExtension(filePath);
        var stamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var aside = Path.Combine(dir, $"{stem}.unreadable-{stamp}.json");
        var suffix = 1;
        while (File.Exists(aside))
        {
            aside = Path.Combine(dir, $"{stem}.unreadable-{stamp}-{suffix++}.json");
        }

        try
        {
            File.Move(filePath, aside);
            return aside;
        }
        catch
        {
            return null;
        }
    }
}

/// <summary>
/// Serialized atomic file writer: writes to a temporary sibling file and replaces the target atomically.
/// </summary>
public static class AtomicFile
{
    private static readonly object Gate = new();

    public static void WriteAllBytes(string filePath, byte[] data)
    {
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var tempFile = Path.Combine(dir ?? ".", $".{Path.GetFileName(filePath)}.{Guid.NewGuid():N}.tmp");

        lock (Gate)
        {
            try
            {
                using (var fs = new FileStream(tempFile, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
                {
                    fs.Write(data, 0, data.Length);
                    fs.Flush(true);
                }

                if (File.Exists(filePath))
                {
                    File.Replace(tempFile, filePath, null, ignoreMetadataErrors: true);
                }
                else
                {
                    File.Move(tempFile, filePath);
                }
            }
            finally
            {
                if (File.Exists(tempFile))
                {
                    try { File.Delete(tempFile); } catch { }
                }
            }
        }
    }

    public static void WriteJson<T>(string filePath, T value) => WriteJson(filePath, value, StorePaths.JsonOptions);

    public static void WriteJson<T>(string filePath, T value, JsonSerializerOptions options)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value, options);
        WriteAllBytes(filePath, bytes);
    }
}
