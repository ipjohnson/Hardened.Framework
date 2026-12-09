// Maps a line of a file before the rewrite to the same line in what the tool wrote, so a report
// names the line a person finds when they open the file.
static class LineMap
{
    // A line the rewrite left alone is matched exactly, by a longest common subsequence of lines.
    // A line inside a changed block keeps its distance from the end of the block, because the
    // rewriter adds attribute lines after the test attribute and before the rows a report names.
    public static Func<int, int> Between(string before, string after)
    {
        if (before == after)
        {
            return line => line;
        }
        var a = before.Split('\n');
        var b = after.Split('\n');
        var prefix = 0;
        while (prefix < a.Length && prefix < b.Length && a[prefix] == b[prefix])
        {
            prefix++;
        }
        var suffix = 0;
        while (
            suffix < a.Length - prefix
            && suffix < b.Length - prefix
            && a[a.Length - 1 - suffix] == b[b.Length - 1 - suffix]
        )
        {
            suffix++;
        }

        var n = a.Length - prefix - suffix;
        var m = b.Length - prefix - suffix;
        var common = new int[n + 1, m + 1];
        for (var i = n - 1; i >= 0; i--)
        {
            for (var j = m - 1; j >= 0; j--)
            {
                common[i, j] =
                    a[prefix + i] == b[prefix + j]
                        ? common[i + 1, j + 1] + 1
                        : Math.Max(common[i + 1, j], common[i, j + 1]);
            }
        }

        var map = new int[a.Length];
        for (var k = 0; k < prefix; k++)
        {
            map[k] = k;
        }
        for (var k = 0; k < suffix; k++)
        {
            map[a.Length - 1 - k] = b.Length - 1 - k;
        }

        int oldIndex = 0,
            newIndex = 0,
            blockOld = 0,
            blockNew = 0;
        void Flush()
        {
            for (var k = blockOld; k < oldIndex; k++)
            {
                map[prefix + k] = prefix + Math.Max(blockNew, newIndex - (oldIndex - k));
            }
        }
        while (oldIndex < n || newIndex < m)
        {
            if (oldIndex < n && newIndex < m && a[prefix + oldIndex] == b[prefix + newIndex])
            {
                Flush();
                map[prefix + oldIndex] = prefix + newIndex;
                oldIndex++;
                newIndex++;
                blockOld = oldIndex;
                blockNew = newIndex;
            }
            else if (
                newIndex < m
                && (
                    oldIndex == n
                    || common[oldIndex, newIndex + 1] >= common[oldIndex + 1, newIndex]
                )
            )
            {
                newIndex++;
            }
            else
            {
                oldIndex++;
            }
        }
        Flush();
        return line => line - 1 < map.Length ? map[line - 1] + 1 : line;
    }
}
