namespace SqliteUnderTheHood;

internal static class SchemaParser
{
    private static readonly string[] Constraints = ["PRIMARY", "NOT", "UNIQUE", "CHECK", "DEFAULT", "COLLATE", "REFERENCES", "GENERATED", "AS", "CONSTRAINT"];
    private static readonly string[] TextTypes = ["CHAR", "CLOB", "TEXT"];
    private static readonly string[] RealTypes = ["REAL", "FLOA", "DOUB"];
    internal static List<string> Columns(string sql)
    {
        return TableDefinitions(sql)
            .Select(definition => TryReadIdentifier(definition, out var name, out _) ? name : null)
            .Where(name => name is not null)
            .Cast<string>()
            .Where(name => !IsTableConstraint(name))
            .ToList();
    }

    internal static IReadOnlyList<ColumnDefinition> Metadata(string sql)
    {
        var columns = new List<ColumnDefinition>();
        foreach (var part in TableDefinitions(sql))
        {
            var tokens = SqlLexer.Tokenize(part);
            if (tokens[0].Kind == TokenKind.End || tokens[0].Kind == TokenKind.Word && IsTableConstraint(tokens[0].Text)) continue;
            var type = string.Join(" ", tokens.Skip(1).TakeWhile(t => t.Kind != TokenKind.End && t.Text != "("
                && !Constraints.Any(t.Is)).Select(t => t.Text)).ToUpperInvariant();
            var affinity = type.Contains("INT", StringComparison.Ordinal) ? "INTEGER"
                : TextTypes.Any(v => type.Contains(v, StringComparison.Ordinal)) ? "TEXT"
                : type.Length == 0 || type.Contains("BLOB", StringComparison.Ordinal) ? "BLOB"
                : RealTypes.Any(v => type.Contains(v, StringComparison.Ordinal)) ? "REAL" : "NUMERIC";
            var collation = "BINARY";
            for (var i = 1; i < tokens.Count - 1; i++)
                if (tokens[i].Is("COLLATE")) collation = tokens[i + 1].Text;
            columns.Add(new(tokens[0].Text, affinity, collation));
        }
        return columns;
    }

    internal static string? RowIdColumn(string sql)
    {
        if (SqlLexer.Tokenize(sql).Any(t => t.Is("WITHOUT"))) return null;
        var definitions = TableDefinitions(sql).Select(SqlLexer.Tokenize).ToList();
        foreach (var tokens in definitions)
        {
            if (tokens.Count < 4 || !tokens[1].Text.Equals("INTEGER", StringComparison.OrdinalIgnoreCase) || !Constraints.Any(tokens[2].Is)) continue;
            var primary = tokens.ToList().FindIndex(t => t.Is("PRIMARY"));
            if (primary > 0 && primary + 2 < tokens.Count && tokens[primary + 1].Is("KEY") && !tokens[primary + 2].Is("DESC")) return tokens[0].Text;
        }
        foreach (var tokens in definitions)
        {
            var primary = tokens.ToList().FindIndex(t => t.Is("PRIMARY"));
            if (primary < 0 || primary + 4 >= tokens.Count || !tokens[primary + 1].Is("KEY") || tokens[primary + 2].Text != "(") continue;
            var column = tokens[primary + 3].Text;
            if (tokens[primary + 4].Text != ")") continue;
            if (definitions.Any(t => t[0].Text.Equals(column, StringComparison.OrdinalIgnoreCase) && t.Count > 2 && t[1].Is("INTEGER") && (t[2].Kind == TokenKind.End || !t[2].Is("PRIMARY")))) return column;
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
