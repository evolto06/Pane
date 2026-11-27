using System.IO;
using System.Reflection;

namespace SearchWin.Assets.Scripts;

/// <summary>
/// Loads injected JavaScript files from embedded resources (never C# string literals).
/// </summary>
public static class ScriptLoader
{
    private static readonly Dictionary<string, string> Cache = new(StringComparer.Ordinal);
    private static readonly object Gate = new();

    public static string Load(string fileName)
    {
        lock (Gate)
        {
            if (Cache.TryGetValue(fileName, out var cached))
                return cached;

            var asm = Assembly.GetExecutingAssembly();
            var resourceName = asm.GetManifestResourceNames()
                .FirstOrDefault(n => n.EndsWith("." + fileName, StringComparison.OrdinalIgnoreCase))
                ?? throw new FileNotFoundException($"Embedded script resource '{fileName}' not found.");

            using var stream = asm.GetManifestResourceStream(resourceName)!;
            using var reader = new StreamReader(stream);
            var text = reader.ReadToEnd();
            Cache[fileName] = text;
            return text;
        }
    }
}
