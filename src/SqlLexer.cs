using System.Globalization;
using System.Text;

namespace SqliteUnderTheHood;

internal enum TokenKind { Word, Identifier, Text, Number, Symbol, End }
internal sealed record SqlToken(TokenKind Kind, string Text)
{
    public bool Is(string keyword) => Kind == TokenKind.Word && Text.Equals(keyword, StringComparison.OrdinalIgnoreCase);
}

internal static class SqlLexer
{
    public static IReadOnlyList<SqlToken> Tokenize(string input)
    {
        var result = new List<SqlToken>();
        for (var position = 0; position < input.Length;)
        {
            var ch = input[position];
            if (char.IsWhiteSpace(ch)) { position++; continue; }
            if (ch == '-' && position + 1 < input.Length && input[position + 1] == '-')
            { while (position < input.Length && input[position] != '\n') position++; continue; }
            if (ch == '/' && position + 1 < input.Length && input[position + 1] == '*')
            {
                var end = input.IndexOf("*/", position + 2, StringComparison.Ordinal);
                if (end < 0) throw new ArgumentException("Unterminated SQL comment.");
                position = end + 2; continue;
            }
            if (ch is '\'' or '"' or '`' or '[')
            {
                var endQuote = ch == '[' ? ']' : ch;
                var value = new StringBuilder();
                position++;
                var closed = false;
                while (position < input.Length)
                {
                    var part = input[position++];
                    if (part == endQuote)
                    {
                        if (endQuote != ']' && position < input.Length && input[position] == endQuote) position++;
                        else { closed = true; break; }
                    }
                    value.Append(part);
                }
                if (!closed) throw new ArgumentException("Unterminated SQL quote.");
                result.Add(new(ch == '\'' ? TokenKind.Text : TokenKind.Identifier, value.ToString())); continue;
            }
            if (char.IsLetter(ch) || ch == '_')
            {
                var start = position++;
                while (position < input.Length && (char.IsLetterOrDigit(input[position]) || input[position] is '_' or '$')) position++;
                result.Add(new(TokenKind.Word, input[start..position])); continue;
            }
            if (char.IsAsciiDigit(ch) || ch == '.' && position + 1 < input.Length && char.IsAsciiDigit(input[position + 1]))
            {
                var start = position++;
                while (position < input.Length && (char.IsAsciiDigit(input[position]) || input[position] == '.')) position++;
                if (position < input.Length && input[position] is 'e' or 'E')
                {
                    position++;
                    if (position < input.Length && input[position] is '+' or '-') position++;
                    while (position < input.Length && char.IsAsciiDigit(input[position])) position++;
                }
                var text = input[start..position];
                if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out _)) throw new ArgumentException("Invalid numeric literal.");
                result.Add(new(TokenKind.Number, text)); continue;
            }
            var symbol = ch.ToString();
            if (position + 1 < input.Length && input.Substring(position, 2) is "==" or "!=" or "<>" or "<=" or ">=") symbol = input.Substring(position, 2);
            result.Add(new(TokenKind.Symbol, symbol)); position += symbol.Length;
        }
        result.Add(new(TokenKind.End, "")); return result;
    }
}
