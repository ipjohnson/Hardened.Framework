using System.Text.RegularExpressions;

static class Mocks
{
    // A [Mock] parameter gets a VerificationGlue mock, whose setup and checks keep NSubstitute's form.
    // The file moves to VerificationGlue.Mocks whole, so Arg and Received bind to one library.
    public static string MoveToVerificationGlueMocks(string text, SourceFile file, Report report)
    {
        text = Regex.Replace(
            text,
            @"^using NSubstitute(\.ExceptionExtensions)?;\r?\n",
            "",
            RegexOptions.Multiline
        );
        if (!Regex.IsMatch(text, @"^using VerificationGlue\.Mocks;", RegexOptions.Multiline))
        {
            var firstUsing = Regex.Match(text, @"^using [^\r\n]*\r?\n", RegexOptions.Multiline);
            var directive = "using VerificationGlue.Mocks;" + file.NewLine;
            text = firstUsing.Success ? text.Insert(firstUsing.Index, directive) : directive + text;
        }
        text = Regex.Replace(
            text,
            @"\bSubstitute\.For<([^<>()]+(?:<[^<>()]*>)?)>\(\)",
            "Mock.Of<$1>()"
        );
        text = Regex.Replace(text, @"\bSubstitute\.ForPartsOf<", "Mock.Of<");
        foreach (
            Match match in Regex.Matches(
                text,
                @"\bSubstitute\.For<|Raise\.|Arg\.Invoke|ThrowsForAnyArgs|ThrowsAsyncForAnyArgs|WhenForAnyArgs|ReturnsNullForAnyArgs"
            )
        )
        {
            report.Add(
                file.Path,
                ProjectMigration.LineOf(text, match.Index),
                $"{match.Value}: no VerificationGlue.Mocks counterpart this tool writes"
            );
        }
        return text;
    }
}
