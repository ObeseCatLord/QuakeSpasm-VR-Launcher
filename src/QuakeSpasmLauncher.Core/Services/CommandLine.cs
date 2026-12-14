using System.Text;

namespace QuakeSpasmLauncher.Core.Services;

public static class CommandLine
{
    public static IReadOnlyList<string> Split(string commandLine)
    {
        var tokens = new List<string>();
        var token = new StringBuilder();
        var inQuotes = false;
        var quoteChar = '\0';

        for (var i = 0; i < commandLine.Length; i++)
        {
            var c = commandLine[i];
            if (inQuotes)
            {
                if (c == quoteChar)
                {
                    inQuotes = false;
                    continue;
                }

                if (c == '\\' && i + 1 < commandLine.Length && (commandLine[i + 1] == quoteChar || commandLine[i + 1] == '\\'))
                {
                    token.Append(commandLine[++i]);
                    continue;
                }

                token.Append(c);
                continue;
            }

            if (char.IsWhiteSpace(c))
            {
                FlushToken(tokens, token);
                continue;
            }

            if (c is '"' or '\'')
            {
                inQuotes = true;
                quoteChar = c;
                continue;
            }

            token.Append(c);
        }

        FlushToken(tokens, token);
        return tokens;
    }

    public static string Join(IEnumerable<string> tokens)
    {
        return string.Join(" ", tokens.Where(token => !string.IsNullOrWhiteSpace(token)).Select(QuoteIfNeeded));
    }

    private static string QuoteIfNeeded(string token)
    {
        if (token.Length == 0)
        {
            return "\"\"";
        }

        if (!token.Any(char.IsWhiteSpace) && !token.Contains('"') && !token.Contains('\''))
        {
            return token;
        }

        return "\"" + token.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
    }

    private static void FlushToken(List<string> tokens, StringBuilder token)
    {
        if (token.Length == 0)
        {
            return;
        }

        tokens.Add(token.ToString());
        token.Clear();
    }
}
