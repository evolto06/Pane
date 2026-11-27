using System.Text;

namespace SearchWin.Store;

/// <summary>
/// Fast byte-level fuzzy matching and typo forgiveness, ported from upstream Fuzzy.swift.
/// </summary>
public static class Fuzzy
{
    public static int? Match(IReadOnlyList<byte[]> typedWords, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        var slipped = false;
        foreach (var word in typedWords)
        {
            if (!Contains(bytes, word))
            {
                if (!Nearly(word, bytes))
                    return null;
                slipped = true;
            }
        }
        return slipped ? 0 : 1;
    }

    public static bool Contains(ReadOnlySpan<byte> text, ReadOnlySpan<byte> word) =>
        word.IsEmpty || text.IndexOf(word) >= 0;

    public static bool StartsWord(ReadOnlySpan<byte> word, ReadOnlySpan<byte> text)
    {
        if (word.IsEmpty || text.Length < word.Length)
            return false;

        var anywhere = !InWord(word[0]);
        var from = 0;
        while (from <= text.Length - word.Length)
        {
            var idx = text[from..].IndexOf(word);
            if (idx < 0)
                return false;

            var abs = from + idx;
            if (anywhere || abs == 0 || !InWord(text[abs - 1]))
                return true;

            from = abs + 1;
        }
        return false;
    }

    private static bool InWord(byte b) =>
        b >= 0x80 || (b >= (byte)'0' && b <= (byte)'9') || (b >= (byte)'a' && b <= (byte)'z');

    public static bool Nearly(ReadOnlySpan<byte> typed, ReadOnlySpan<byte> text)
    {
        var allowed = typed.Length < 4 ? 0 : typed.Length < 8 ? 1 : 2;
        if (allowed <= 0)
            return false;

        var width = typed.Length + allowed + 1;
        int[]? before = null;
        int[]? above = null;
        int[]? row = null;

        var start = 0;
        while (start < text.Length)
        {
            if (!InWord(text[start]))
            {
                start++;
                continue;
            }

            var end = start;
            while (end < text.Length && InWord(text[end]))
                end++;

            var word = text[start..end];
            start = end;

            if (word.Length < 2 || word.Length < typed.Length - allowed)
                continue;
            if (!(word[0] == typed[0] || (word[0] == typed[1] && word[1] == typed[0])))
                continue;

            if (row is null)
            {
                before = new int[width];
                above = new int[width];
                row = new int[width];
            }

            var columns = Math.Min(word.Length, width - 1);
            for (var j = 0; j <= columns; j++)
                above![j] = j;

            var far = false;
            for (var i = 1; i <= typed.Length; i++)
            {
                row[0] = i;
                var least = i;
                for (var j = 1; j <= columns; j++)
                {
                    var cost = typed[i - 1] == word[j - 1] ? 0 : 1;
                    var best = Math.Min(
                        Math.Min(above![j] + 1, row[j - 1] + 1),
                        above[j - 1] + cost);

                    if (i > 1 && j > 1 && typed[i - 1] == word[j - 2] && typed[i - 2] == word[j - 1])
                    {
                        best = Math.Min(best, before![j - 2] + 1);
                    }

                    row[j] = best;
                    least = Math.Min(least, best);
                }

                if (least > allowed)
                {
                    far = true;
                    break;
                }

                (before, above, row) = (above, row, before!);
            }

            if (!far)
            {
                for (var j = 1; j <= columns; j++)
                {
                    if (above![j] <= allowed)
                        return true;
                }
            }
        }

        return false;
    }
}
