namespace SearchWin.Design;

/// <summary>
/// Short, quiet animation durations aligned with upstream Motion.
/// </summary>
public static class Motion
{
    public static readonly TimeSpan Quick = TimeSpan.FromMilliseconds(140);
    public static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(220);
    public static readonly TimeSpan Glide = TimeSpan.FromMilliseconds(260);
    public static readonly TimeSpan ColumnFold = TimeSpan.FromMilliseconds(160);
}
