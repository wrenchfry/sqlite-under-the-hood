using System.Globalization;

namespace SqliteUnderTheHood;

/// <summary>A bounded SELECT grammar. Unsupported syntax fails before any pages are scanned.</summary>
public sealed record SelectQuery(IReadOnlyList<string> Columns, string Table, WhereFilter? Filter, bool IsCount = false, bool IsWildcard = false)
{
    public static SelectQuery Parse(string input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.Length > 4096) throw new ArgumentException("Queries must be 4,096 characters or shorter.", nameof(input));
        return new SelectParser(SqlLexer.Tokenize(input)).Parse();
    }
}

internal sealed class SelectParser(IReadOnlyList<SqlToken> tokens)
{
    private int position;
    private SqlToken Current => tokens[position];
    private bool Take(string value)
    {
        if (Current.Kind is TokenKind.Text or TokenKind.Identifier or TokenKind.End || !Current.Text.Equals(value, StringComparison.OrdinalIgnoreCase)) return false;
        position++; return true;
    }
    private void Require(string value) { if (!Take(value)) throw new ArgumentException($"Expected '{value}' near '{Current.Text}'."); }
    private string Identifier()
    {
        if (Current.Kind is not (TokenKind.Word or TokenKind.Identifier)) throw new ArgumentException("Expected a column or table identifier.");
        return tokens[position++].Text;
    }
    public SelectQuery Parse()
    {
        Require("SELECT");
        var columns = new List<string>();
        var wildcard = Take("*");
        var count = false;
        if (wildcard) columns.Add("*");
        else if (Current.Is("count") && tokens[position + 1].Text == "(")
        { position++; Require("("); Require("*"); Require(")"); columns.Add("count(*)"); count = true; }
        else { do { columns.Add(Identifier()); } while (Take(",")); }
        Require("FROM");
        var table = Identifier();
        WhereFilter? filter = null;
        if (Take("WHERE")) filter = Filter();
        Take(";");
        if (Current.Kind != TokenKind.End) throw new ArgumentException($"Unsupported SQL near '{Current.Text}'. Only one SELECT and one comparison are supported.");
        return new(columns, table, filter, count, wildcard);
    }
    private WhereFilter Filter()
    {
        var column = Identifier();
        if (Take("IS"))
        {
            var negate = Take("NOT"); Require("NULL");
            return new(column, null, negate ? "IS NOT" : "IS");
        }
        var op = Current.Text;
        if (Current.Kind != TokenKind.Symbol || op is not ("=" or "==" or "!=" or "<>")) throw new ArgumentException("WHERE supports =, !=, IS NULL and IS NOT NULL.");
        position++;
        object? value;
        if (Take("NULL")) value = null;
        else if (Current.Kind == TokenKind.Text) value = tokens[position++].Text;
        else if (Current.Is("X") && tokens[position + 1].Kind == TokenKind.Text)
        {
            position++;
            try { value = Convert.FromHexString(tokens[position++].Text); }
            catch (FormatException) { throw new ArgumentException("Invalid blob literal."); }
        }
        else
        {
            var sign = Take("-") ? "-" : Take("+") ? "+" : "";
            if (Current.Kind != TokenKind.Number) throw new ArgumentException("Expected quoted text, a number, a blob or NULL.");
            var literal = sign + tokens[position++].Text;
            value = long.TryParse(literal, NumberStyles.Integer, CultureInfo.InvariantCulture, out var integer)
                ? integer : (object)double.Parse(literal, CultureInfo.InvariantCulture);
        }
        return new(column, value, op);
    }
}

public sealed record WhereFilter(string Column, object? Expected, string Operator = "=")
{
    public static WhereFilter Parse(string input) => SelectQuery.Parse($"SELECT * FROM t WHERE {input}").Filter!;

    public bool Matches(SqliteRow row, IReadOnlyList<string> columns, ColumnDefinition? definition = null)
    {
        var actual = row.Raw(Column, columns);
        if (Operator is "IS" or "IS NOT") return (actual is null) == (Operator == "IS");
        if (actual is null || Expected is null) return false;
        var expected = Expected;
        if (definition?.Affinity is "INTEGER" or "NUMERIC" or "REAL") expected = Numeric(expected);
        else if (definition?.Affinity == "TEXT" && expected is long or double) expected = NumericText(expected);
        var equal = (actual, expected) switch
        {
            (long left, long right) => left == right,
            (double left, double right) => left == right,
            (long left, double right) => IntegerRealEqual(left, right),
            (double left, long right) => IntegerRealEqual(right, left),
            (byte[] left, byte[] right) => left.AsSpan().SequenceEqual(right),
            (string left, string right) => TextEqual(left, right, definition?.Collation ?? "BINARY"),
            _ => false
        };
        return Operator is "!=" or "<>" ? !equal : equal;
    }

    private static bool IntegerRealEqual(long integer, double real) => real >= long.MinValue && real < 9223372036854775808d && real == Math.Truncate(real) && integer == (long)real;
    private static object Numeric(object value)
    {
        if (value is not string text) return value;
        if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var integer)) return integer;
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var real) ? real : value;
    }
    private static string NumericText(object value)
    {
        if (value is long integer) return integer.ToString(CultureInfo.InvariantCulture);
        var text = ((double)value).ToString("R", CultureInfo.InvariantCulture).ToLowerInvariant();
        var exponent = text.IndexOf('e');
        if (!text.Contains('.', StringComparison.Ordinal)) text = exponent < 0 ? text + ".0" : text.Insert(exponent, ".0");
        return text;
    }
    private static bool TextEqual(string left, string right, string collation) => collation.ToUpperInvariant() switch
    {
        "BINARY" => left == right,
        "RTRIM" => left.TrimEnd(' ') == right.TrimEnd(' '),
        "NOCASE" => FoldAscii(left) == FoldAscii(right),
        _ => throw new NotSupportedException($"Custom collation '{collation}' is not supported.")
    };
    private static string FoldAscii(string value) => string.Concat(value.TakeWhile(ch => ch != '\0').Select(ch => ch is >= 'A' and <= 'Z' ? (char)(ch + 32) : ch));
}
