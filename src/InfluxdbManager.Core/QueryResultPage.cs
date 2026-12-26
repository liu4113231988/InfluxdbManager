using System.Text.Json;

namespace InfluxdbManager.Core;

public enum ResultValueKind { Missing, Null, String, Number, Boolean, Json }

/// <summary>Preserves raw JSON numbers (including 64-bit integers and exponent notation). No reflection.</summary>
public readonly record struct ResultValue(ResultValueKind Kind, string? Value)
{
    public static ResultValue FromJson(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Null => new(ResultValueKind.Null, null),
        JsonValueKind.String => new(ResultValueKind.String, element.GetString()),
        JsonValueKind.Number => new(ResultValueKind.Number, element.GetRawText()),
        JsonValueKind.True or JsonValueKind.False => new(ResultValueKind.Boolean, element.GetRawText()),
        JsonValueKind.Object or JsonValueKind.Array => new(ResultValueKind.Json, element.GetRawText()),
        _ => new(ResultValueKind.Missing, null)
    };

    // UI preview only; original value remains untouched for copying/exporting.
    public string DisplayText(int maxChars = 256)
    {
        if (maxChars < 2) throw new ArgumentOutOfRangeException(nameof(maxChars));
        if (Kind == ResultValueKind.Missing) return "(缺失)";
        if (Kind == ResultValueKind.Null) return "NULL";
        var text = Value ?? "";
        bool truncated = text.Length > maxChars;
        int count = truncated ? maxChars - 1 : text.Length;
        if (count < text.Length && count > 0 && char.IsHighSurrogate(text[count - 1]) &&
            char.IsLowSurrogate(text[count])) count--;
        var preview = text[..count].Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ');
        return truncated ? preview + "…" : preview;
    }
}

/// <summary>One bounded, immutable UI page. Column identity is positional, so duplicate aliases are legal.</summary>
public sealed class QueryResultPage
{
    public const int MaxRows = 1_000;
    public const int MaxColumns = 256;
    public const int MaxTextChars = 4 * 1024 * 1024;
    private readonly string[] _columns;
    private readonly ResultValue[][] _rows;
    public IReadOnlyList<string> Columns { get; }
    public int RowCount => _rows.Length;
    public long TextLength { get; }

    public QueryResultPage(IEnumerable<string> columns, IEnumerable<IReadOnlyList<ResultValue>> rows)
    {
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(rows);
        _columns = columns.Take(MaxColumns + 1).ToArray();
        if (_columns.Length > MaxColumns || _columns.Any(x => x is null || x.Length > 4096))
            throw new InvalidDataException("Invalid or excessive result columns.");
        Columns = Array.AsReadOnly(_columns);
        var buffer = new List<ResultValue[]>();
        long chars = _columns.Sum(x => (long)x.Length);
        foreach (var row in rows)
        {
            if (buffer.Count >= MaxRows) throw new InvalidDataException("Result page row limit exceeded.");
            if (row is null || row.Count > _columns.Length) throw new InvalidDataException("Invalid result row width.");
            var copy = new ResultValue[_columns.Length];
            for (var i = 0; i < row.Count; i++)
            {
                var value = row[i];
                chars += value.Value?.Length ?? 0;
                if (chars > MaxTextChars) throw new InvalidDataException("Result page character limit exceeded.");
                copy[i] = value;
            }
            buffer.Add(copy);
        }
        _rows = buffer.ToArray();
        TextLength = chars;
    }

    public ResultValue GetValue(int row, int column) => _rows[row][column];
}
