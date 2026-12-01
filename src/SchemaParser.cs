using System.Text.RegularExpressions;

namespace SqliteUnderTheHood;

internal static class SchemaParser
{
    internal static List<string> Columns(string sql)
    {
        return TableDefinitions(sql)
            .Select(definition => TryReadIdentifier(definition, out var name, out _) ? name : null)
            .Where(name => name is not null)
            .Cast<string>()
            .Where(name => !IsTableConstraint(name))
            .ToList();
    }

    internal static string? RowIdColumn(string sql)
    {
        if (sql.Contains("WITHOUT ROWID", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        foreach (var definition in TableDefinitions(sql))
        {
            if (TryReadIdentifier(definition, out var name, out var identifierLength)
                && !IsTableConstraint(name)
                && Regex.IsMatch(
                    definition[identifierLength..],
                    "^\\s+INTEGER\\s+PRIMARY\\s+KEY(?!\\s+DESC\\b)",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
                    TimeSpan.FromMilliseconds(100)))
            {
                return name;
            }
        }

        return null;
    }

    internal static List<string> TableDefinitions(string sql)
    {
        var openingParenthesis = sql.IndexOf('(');
        if (openingParenthesis < 0)
        {
            return [];
        }

        var definitions = new List<string>();
        var definitionStart = openingParenthesis + 1;
        var nestedParentheses = 0;
        var quoteEnd = '\0';
        for (var index = definitionStart; index < sql.Length; index++)
        {
            var character = sql[index];
            if (quoteEnd != '\0')
            {
                if (character == quoteEnd)
                {
                    if (index + 1 < sql.Length && sql[index + 1] == quoteEnd)
                    {
                        index++;
                    }
                    else
                    {
                        quoteEnd = '\0';
                    }
                }

                continue;
            }

            if (character is '\'' or '"' or '`')
            {
                quoteEnd = character;
            }
            else if (character == '[')
            {
                quoteEnd = ']';
            }
            else if (character == '(')
            {
                nestedParentheses++;
            }
            else if (character == ')')
            {
                if (nestedParentheses == 0)
                {
                    definitions.Add(sql[definitionStart..index]);
                    return definitions;
                }

                nestedParentheses--;
            }
            else if (character == ',' && nestedParentheses == 0)
            {
                definitions.Add(sql[definitionStart..index]);
                definitionStart = index + 1;
            }
        }

        throw new InvalidDataException("A table definition has unbalanced parentheses or quotes.");
    }

    internal static bool TryReadIdentifier(string definition, out string name, out int identifierLength)
    {
        var start = definition.Length - definition.TrimStart().Length;
        if (start == definition.Length)
        {
            name = string.Empty;
            identifierLength = 0;
            return false;
        }

        var first = definition[start];
        if (first is '"' or '`' or '[')
        {
            var endQuote = first == '[' ? ']' : first;
            var end = definition.IndexOf(endQuote, start + 1);
            while (end >= 0 && endQuote != ']' && end + 1 < definition.Length && definition[end + 1] == endQuote)
            {
                end = definition.IndexOf(endQuote, end + 2);
            }

            if (end < 0)
            {
                throw new InvalidDataException("A table definition contains an unterminated quoted column name.");
            }

            identifierLength = end + 1;
            name = SqliteDatabase.Unquote(definition[start..identifierLength]);
            return name.Length > 0;
        }

        var tokenEnd = start;
        while (tokenEnd < definition.Length && !char.IsWhiteSpace(definition[tokenEnd]))
        {
            tokenEnd++;
        }

        identifierLength = tokenEnd;
        name = SqliteDatabase.Unquote(definition[start..tokenEnd]);
        return name.Length > 0;
    }

    internal static bool IsTableConstraint(string name) =>
        name.Equals("CONSTRAINT", StringComparison.OrdinalIgnoreCase)
        || name.Equals("PRIMARY", StringComparison.OrdinalIgnoreCase)
        || name.Equals("UNIQUE", StringComparison.OrdinalIgnoreCase)
        || name.Equals("CHECK", StringComparison.OrdinalIgnoreCase)
        || name.Equals("FOREIGN", StringComparison.OrdinalIgnoreCase);

}
