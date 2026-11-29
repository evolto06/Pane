using System.Diagnostics;
using Microsoft.Web.WebView2.Core;

namespace SearchWin.Tabs;

/// <summary>Lists the processes of the shared WebView2 environment and reads their private memory.</summary>
public sealed class WebView2MemorySource : IMemorySource
{
    private readonly Func<CoreWebView2Environment?> _environment;

    public WebView2MemorySource(Func<CoreWebView2Environment?> environment) => _environment = environment;

    public int OwnPid => Environment.ProcessId;

    public async Task<IReadOnlyList<MemoryProcessInfo>> ListProcessesAsync()
    {
        var env = _environment();
        if (env is null) return [];
        try
        {
            var extended = await env.GetProcessExtendedInfosAsync();
            return extended.Select(e => new MemoryProcessInfo(
                (int)e.ProcessInfo.ProcessId,
                e.ProcessInfo.Kind.ToString(),
                e.AssociatedFrameInfos.Select(f => f.Source ?? "").ToList())).ToList();
        }
        catch
        {
            try
            {
                return env.GetProcessInfos().Select(p => new MemoryProcessInfo((int)p.ProcessId, p.Kind.ToString(), [])).ToList();
            }
            catch
            {
                return [];
            }
        }
    }

    public long? PrivateBytes(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return p.PrivateMemorySize64;
        }
        catch
        {
            return null; // gone, or not ours to read
        }
    }
}
