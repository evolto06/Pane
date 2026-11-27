using System.IO;
using System.Text.Json;

namespace SearchWin.Store;

/// <summary>
/// Reading and writing one small JSON file: a file that cannot be read is moved aside and the default
/// is used; a write goes through a temporary file and File.Replace (see <see cref="AtomicFile"/>).
/// </summary>
public static class JsonFile
{
    public static T Load<T>(string path, Func<T> fallback)
    {
        if (!File.Exists(path)) return fallback();
        try
        {
            return JsonSerializer.Deserialize<T>(File.ReadAllText(path), StorePaths.JsonOptions) ?? fallback();
        }
        catch
        {
            StorePaths.Quarantine(path);
            return fallback();
        }
    }

    public static void Save<T>(string path, T value) => AtomicFile.WriteJson(path, value);
}
