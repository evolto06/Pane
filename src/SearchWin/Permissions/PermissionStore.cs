using SearchWin.Store;

namespace SearchWin.Permissions;

/// <summary>What a site may use. A site asks once; the answer is kept.</summary>
public enum PermissionKind
{
    Camera,
    Microphone,
    Location,
    Notifications
}

public enum PermissionAnswer
{
    Ask,
    Allow,
    Block
}

/// <summary>
/// permissions.json: host → kind → answer. A site that has not been asked is "Ask": the first request puts
/// a question to the person, and what they say is kept and applied to every later request without asking.
/// Answers given in a private tab are kept for the session only, never written down.
/// </summary>
public sealed class PermissionStore
{
    private readonly string _path;
    private readonly Dictionary<string, Dictionary<string, PermissionAnswer>> _saved;
    private readonly Dictionary<string, Dictionary<string, PermissionAnswer>> _session = new(StringComparer.Ordinal);

    public event Action? Changed;

    public PermissionStore(string rootFolder)
    {
        _path = StorePaths.FilePath(rootFolder, "permissions.json");
        _saved = JsonFile.Load<Dictionary<string, Dictionary<string, PermissionAnswer>>>(_path, () => []);
    }

    public PermissionAnswer Get(string host, PermissionKind kind, bool isPrivate = false)
    {
        var key = kind.ToString();
        if (isPrivate && _session.TryGetValue(host, out var temp) && temp.TryGetValue(key, out var t)) return t;
        if (_saved.TryGetValue(host, out var kinds) && kinds.TryGetValue(key, out var a)) return a;
        return PermissionAnswer.Ask;
    }

    public void Set(string host, PermissionKind kind, PermissionAnswer answer, bool isPrivate = false)
    {
        if (host.Length == 0) return;
        var table = isPrivate ? _session : _saved;
        if (!table.TryGetValue(host, out var kinds)) table[host] = kinds = new Dictionary<string, PermissionAnswer>();
        if (answer == PermissionAnswer.Ask) kinds.Remove(kind.ToString());
        else kinds[kind.ToString()] = answer;
        if (kinds.Count == 0) table.Remove(host);
        if (!isPrivate) JsonFile.Save(_path, _saved);
        Changed?.Invoke();
    }

    /// <summary>
    /// The decision for one request. Returns true to allow, false to refuse; when the site has no answer
    /// yet, <paramref name="ask"/> puts the question once and its answer is kept. Null from <paramref name="ask"/>
    /// (the question was dismissed) refuses this time and keeps nothing.
    /// </summary>
    public async Task<bool> DecideAsync(string host, PermissionKind kind, bool isPrivate, Func<Task<bool?>> ask)
    {
        switch (Get(host, kind, isPrivate))
        {
            case PermissionAnswer.Allow: return true;
            case PermissionAnswer.Block: return false;
        }
        var answer = await ask();
        if (answer is null) return false;
        Set(host, kind, answer.Value ? PermissionAnswer.Allow : PermissionAnswer.Block, isPrivate);
        return answer.Value;
    }
}
