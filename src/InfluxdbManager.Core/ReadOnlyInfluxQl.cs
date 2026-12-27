namespace InfluxdbManager.Core;

/// <summary>
/// Deliberately conservative single-statement validator, not a general InfluxQL parser.
/// GET is also used as server-side read-only defense in depth. For database-scoped
/// profiles, arbitrary qualified identifiers and global SHOW commands are refused.
/// Only the exact typed same-database RP preview grammar is exempt.
/// </summary>
public static class ReadOnlyInfluxQl
{
    public const int MaxQueryChars = 8192;

    public static void Validate(string query, bool databaseScoped)
    {
        if (string.IsNullOrWhiteSpace(query) || query.Length > MaxQueryChars)
            throw new ArgumentException("Query must contain 1–8192 characters.");
        if (query.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t')))
            throw Unsafe();
        // MiniInflux v0.11 scans the SELECT field portion for " INTO " without quote awareness.
        // Even a quoted alias/literal could be interpreted as a write. Fail closed across presets.
        if(query.Contains(" INTO ",StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("INTO-like syntax inside quoted text is unsafe across supported backends.");
        if(databaseScoped&&RetentionQuery.TryParse(query,out _))return;
        string? first = null;
        string previous = "";
        bool ended = false;
        for (int i = 0; i < query.Length;)
        {
            char c = query[i];
            if (char.IsWhiteSpace(c)) { i++; continue; }
            if (ended) throw Unsafe();
            if (c == ';') { ended = true; i++; continue; }
            // Comments are intentionally rejected in this first conservative version;
            // mismatched lexers must never hide a second statement.
            if (c == '-' && i + 1 < query.Length && query[i + 1] == '-' ||
                c == '/' && i + 1 < query.Length && query[i + 1] == '*' || c == '#')
                throw new ArgumentException("Comments are not supported by the current read-only validator.");
            if (c is '\'' or '"')
            {
                if (first is null) throw Unsafe();
                int quotedStart=i;
                ReadQuoted(query, ref i, c, regex: false);
                if(databaseScoped && c=='"' && query.AsSpan(quotedStart,i-quotedStart).Contains('\\'))
                    throw new ArgumentException("Escaped identifier is ambiguous for scoped MiniInflux-compatible queries.");
                previous = "VALUE";
                continue;
            }
            if (c == '/' && previous is "FROM" or "=~" or "!~" or "BY")
            {
                if (first is null) throw Unsafe();
                ReadQuoted(query, ref i, '/', regex: true);
                previous = "VALUE";
                continue;
            }
            if (char.IsAsciiDigit(c))
            {
                if (first is null) throw Unsafe();
                while (i < query.Length && char.IsAsciiDigit(query[i])) i++;
                // A numeric decimal point is not an identifier qualifier.
                if (i + 1 < query.Length && query[i] == '.' && char.IsAsciiDigit(query[i + 1]))
                {
                    i++;
                    while (i < query.Length && char.IsAsciiDigit(query[i])) i++;
                }
                previous = "VALUE";
                continue;
            }
            if (char.IsAsciiLetter(c) || c == '_')
            {
                int start = i++;
                while (i < query.Length && (char.IsAsciiLetterOrDigit(query[i]) || query[i] == '_')) i++;
                string word = query[start..i].ToUpperInvariant();
                if (first is null)
                {
                    if (word != "SELECT" && (databaseScoped || word != "SHOW")) throw Unsafe();
                    first = word;
                }
                // INTO is the modifying SELECT form, and is never permitted.
                if (word is "INTO" or "DROP" or "DELETE" or "CREATE" or "ALTER" or "GRANT" or "REVOKE" or "KILL" or "SET" ||
                    (databaseScoped && word == "ON")) throw Unsafe();
                previous = word;
                continue;
            }
            if (first is null) throw Unsafe();
            if (c == '.' && databaseScoped)
                throw new ArgumentException("Qualified measurement names are disabled for database-scoped connections.");
            if ((c == '=' || c == '!') && i + 1 < query.Length && query[i + 1] == '~')
            {
                previous = query.Substring(i, 2);
                i += 2;
                continue;
            }
            // Only known InfluxQL punctuation, otherwise fail closed.
            if (!"().,+-*/%=<>!|&^~".Contains(c, StringComparison.Ordinal)) throw Unsafe();
            previous = c.ToString();
            i++;
        }
        if (first is null) throw Unsafe();
    }

    private static void ReadQuoted(string query, ref int i, char delimiter, bool regex)
    {
        i++;
        while (i < query.Length)
        {
            char c = query[i++];
            if (c == delimiter) return;
            if (c is '\r' or '\n') throw Unsafe();
            if (c != '\\') continue;
            if (i >= query.Length) throw Unsafe();
            char escaped = query[i++];
            if (!regex && escaped != delimiter && escaped != '\\' && escaped != 'n' && escaped != 't')
                throw new ArgumentException("Unsupported quoted escape in read-only query.");
            if (escaped is '\r' or '\n') throw Unsafe();
        }
        throw new ArgumentException("Unterminated quoted identifier, string or regex.");
    }

    private static ArgumentException Unsafe() => new("Only one read-only SELECT/SHOW statement is supported; scoped connections allow unqualified SELECT only.");
}
