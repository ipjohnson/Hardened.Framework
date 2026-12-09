using System.Text;

sealed class Report
{
    readonly List<(string Path, int Line, string Message)> entries = [];

    public int Count => entries.Count;

    // In file and line order, so the list reads top to bottom however the tool found each entry.
    public IEnumerable<string> Lines =>
        entries
            .Select(e =>
                (
                    Path: Path.GetRelativePath(Environment.CurrentDirectory, e.Path),
                    e.Line,
                    e.Message
                )
            )
            .OrderBy(e => e.Path, StringComparer.Ordinal)
            .ThenBy(e => e.Line)
            .Select(e => $"{e.Path}:{e.Line}: {e.Message}");

    public void Add(string path, int line, string message) => entries.Add((path, line, message));
}

// A text file read so that writing it back keeps its byte order mark and its line endings.
sealed record SourceFile(string Path, string Text, bool Bom)
{
    public string NewLine => Text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

    public static SourceFile Read(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        var text = Encoding.UTF8.GetString(bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0));
        return new SourceFile(path, text, bom);
    }

    public bool Write(string text)
    {
        if (text == Text)
        {
            return false;
        }
        File.WriteAllText(Path, text, new UTF8Encoding(Bom));
        return true;
    }
}
