namespace McpManager.Infrastructure.Connectors;

internal static class ArgumentTokenizer
{
    internal static IEnumerable<string> Tokenize(string arguments)
    {
        var tokens = new List<string>();
        var current = new System.Text.StringBuilder();
        char? quoteCharacter = null;
        var tokenStarted = false;
        for (var index = 0; index < arguments.Length; index++)
        {
            var character = arguments[index];

            if (quoteCharacter != null)
            {
                if (character == '\\' && index + 1 < arguments.Length)
                {
                    var nextCharacter = arguments[index + 1];
                    if (nextCharacter == quoteCharacter || nextCharacter == '\\')
                    {
                        // Only a quote at an argument boundary can close a Windows path.
                        // Keep the separator and let the next iteration consume the quote.
                        if (nextCharacter == quoteCharacter &&
                            (index + 2 == arguments.Length || char.IsWhiteSpace(arguments[index + 2])) &&
                            IsWindowsPath(current.ToString(), nextCharacter))
                        {
                            current.Append(character);
                            tokenStarted = true;
                            continue;
                        }

                        current.Append(nextCharacter);
                        tokenStarted = true;
                        index++;
                        continue;
                    }
                }

                if (character == quoteCharacter)
                {
                    quoteCharacter = null;
                }
                else
                {
                    current.Append(character);
                    tokenStarted = true;
                }

                continue;
            }

            if (character is '"' or '\'')
            {
                quoteCharacter = character;
                tokenStarted = true;
                continue;
            }

            if (char.IsWhiteSpace(character))
            {
                if (tokenStarted)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                    tokenStarted = false;
                }

                continue;
            }

            current.Append(character);
            tokenStarted = true;
        }

        if (tokenStarted)
        {
            tokens.Add(current.ToString());
        }

        return tokens;
    }

    private static bool IsWindowsPath(string value, char delimiter)
    {
        // Embedded quotes indicate literal text, even when followed by a space.
        if (value.Contains(delimiter))
        {
            return false;
        }

        return value.Contains('\\') || value is "." or ".." ||
            (value.Length == 2 && char.IsAsciiLetter(value[0]) && value[1] == ':');
    }
}
