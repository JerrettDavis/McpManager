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
                        // A drive-rooted Windows path can end in a single backslash before its
                        // closing quote. Elsewhere an escaped quote is literal, even before a space.
                        if (nextCharacter == quoteCharacter && current.Length >= 2 &&
                            char.IsAsciiLetter(current[0]) && current[1] == ':' &&
                            (current.Length == 2 || current[2] == '\\'))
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
}
