namespace DefinitionServer.Services;

/// <summary>
/// Dependency-free line-level diff (LCS), presented as a unified diff with a few lines of context
/// around each change and long unchanged runs collapsed. Used by the review page so an approver
/// can see exactly what a submission changes rather than eyeballing two full files.
/// </summary>
public static class TextDiff {
    public enum Op { Equal, Insert, Delete }

    public sealed class Row {
        public bool IsGap { get; init; }
        public int GapCount { get; init; }
        public Op Kind { get; init; }
        public string Text { get; init; } = string.Empty;
        public string OldNo { get; init; } = string.Empty;
        public string NewNo { get; init; } = string.Empty;
    }

    public static List<Row> Unified(string oldText, string newText, int context = 3) {
        var a = SplitLines(oldText);
        var b = SplitLines(newText);

        // O(n*m) DP table — guard against pathologically large files.
        if ((long)a.Length * b.Length > 6_000_000)
            return Dump(a, b);

        int n = a.Length, m = b.Length;
        var dp = new int[n + 1, m + 1];
        for (int i = n - 1; i >= 0; i--)
            for (int j = m - 1; j >= 0; j--)
                dp[i, j] = a[i] == b[j] ? dp[i + 1, j + 1] + 1 : Math.Max(dp[i + 1, j], dp[i, j + 1]);

        var flat = new List<Row>();
        int x = 0, y = 0;
        while (x < n && y < m) {
            if (a[x] == b[y]) { flat.Add(Equal(a[x], x, y)); x++; y++; }
            else if (dp[x + 1, y] >= dp[x, y + 1]) { flat.Add(Del(a[x], x)); x++; }
            else { flat.Add(Ins(b[y], y)); y++; }
        }
        while (x < n) { flat.Add(Del(a[x], x)); x++; }
        while (y < m) { flat.Add(Ins(b[y], y)); y++; }

        return Collapse(flat, context);
    }

    public static bool HasChanges(IEnumerable<Row> rows) => rows.Any(r => r.IsGap || r.Kind != Op.Equal);

    private static string[] SplitLines(string text) =>
        (text ?? string.Empty).Replace("\r\n", "\n").Replace("\r", "\n").Split('\n');

    private static Row Equal(string t, int xi, int yi) =>
        new() { Kind = Op.Equal, Text = t, OldNo = (xi + 1).ToString(), NewNo = (yi + 1).ToString() };
    private static Row Del(string t, int xi) => new() { Kind = Op.Delete, Text = t, OldNo = (xi + 1).ToString() };
    private static Row Ins(string t, int yi) => new() { Kind = Op.Insert, Text = t, NewNo = (yi + 1).ToString() };

    private static List<Row> Dump(string[] a, string[] b) {
        var rows = new List<Row>();
        for (int i = 0; i < a.Length; i++) rows.Add(Del(a[i], i));
        for (int j = 0; j < b.Length; j++) rows.Add(Ins(b[j], j));
        return rows;
    }

    private static List<Row> Collapse(List<Row> flat, int context) {
        var keep = new bool[flat.Count];
        for (int i = 0; i < flat.Count; i++) {
            if (flat[i].Kind == Op.Equal) continue;
            for (int k = Math.Max(0, i - context); k <= Math.Min(flat.Count - 1, i + context); k++)
                keep[k] = true;
        }

        var rows = new List<Row>();
        int idx = 0;
        while (idx < flat.Count) {
            if (keep[idx]) { rows.Add(flat[idx]); idx++; continue; }
            int start = idx;
            while (idx < flat.Count && !keep[idx]) idx++;
            rows.Add(new Row { IsGap = true, GapCount = idx - start });
        }
        return rows;
    }
}
