using System;
using System.Collections.Generic;
using System.Text;

namespace navigationshurely.admininput;

public enum TokenType { Word, String, Semicolon, OutputRedirect, AppendRedirect }
public sealed record Token(TokenType Type, string Value);

/// <summary>Shell lexer for quotes, escaped characters, semicolons and output redirects.</summary>
public sealed class Tokeniser
{
    public bool TryTokenise(string input, out IReadOnlyList<Token> tokens, out string error)
    {
        ArgumentNullException.ThrowIfNull(input);
        var result = new List<Token>();
        var buffer = new StringBuilder();
        char quote = '\0';
        bool escaped = false;
        bool quotedToken = false;
        bool tokenStarted = false;
        error = string.Empty;

        void Flush()
        {
            if (!tokenStarted) return;
            result.Add(new Token(quotedToken ? TokenType.String : TokenType.Word, buffer.ToString()));
            buffer.Clear();
            tokenStarted = false;
            quotedToken = false;
        }

        for (int i = 0; i < input.Length; i++)
        {
            char character = input[i];

            if (escaped)
            {
                buffer.Append(character);
                tokenStarted = true;
                escaped = false;
                continue;
            }

            if (quote != '\0')
            {
                if (character == quote)
                    quote = '\0';
                else if (character == '\\' && quote == '"')
                    escaped = true;
                else
                    buffer.Append(character);

                tokenStarted = true;
                continue;
            }

            if (character == '\\')
            {
                escaped = true;
                tokenStarted = true;
                continue;
            }

            if (character is '"' or '\'')
            {
                quote = character;
                quotedToken = true;
                tokenStarted = true;
                continue;
            }

            if (character == ';')
            {
                Flush();
                result.Add(new Token(TokenType.Semicolon, ";"));
                continue;
            }

            if (character == '>')
            {
                Flush();
                if (i + 1 < input.Length && input[i + 1] == '>')
                {
                    result.Add(new Token(TokenType.AppendRedirect, ">>"));
                    i++;
                }
                else
                {
                    result.Add(new Token(TokenType.OutputRedirect, ">"));
                }
                continue;
            }

            if (char.IsWhiteSpace(character))
            {
                Flush();
                continue;
            }

            buffer.Append(character);
            tokenStarted = true;
        }

        if (escaped)
            buffer.Append('\\');

        if (quote != '\0')
        {
            tokens = Array.Empty<Token>();
            error = "Syntax error: unmatched quote.";
            return false;
        }

        Flush();
        tokens = result;
        return true;
    }
}
