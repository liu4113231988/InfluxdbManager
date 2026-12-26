namespace InfluxdbManager.Core;

public enum EditorTokenKind { Whitespace,Keyword,Identifier,QuotedIdentifier,String,Regex,Number,Operator,Punctuation,Comment,Invalid }
public readonly record struct EditorToken(int Start,int Length,EditorTokenKind Kind)
{public int End=>Start+Length;}
public sealed record EditorStatement(int Start,int End,string Query);
public sealed record EditorSuggestion(string Label,string Kind,string Insertion,int Start,int End);

/// <summary>Bounded editor lexer. Never treats an editor action as authorization to write.</summary>
public static class InfluxQlEditor
{
    public const int MaxDocumentChars=65536,MaxStatements=16;
    private static readonly HashSet<string> Keywords=new(StringComparer.OrdinalIgnoreCase)
    {"SELECT","FROM","WHERE","GROUP","BY","ORDER","ASC","DESC","LIMIT","OFFSET","SLIMIT","SOFFSET","SHOW","DATABASES","MEASUREMENTS","RETENTION","POLICIES","FIELD","KEYS","TAG","VALUES","SERIES","CARDINALITY","CONTINUOUS","QUERIES","STATS","DIAGNOSTICS","USERS","GRANTS","ON","WITH","AND","OR","AS","INTO","CREATE","DROP","DELETE","ALTER","GRANT","REVOKE","KILL","SET","BEGIN","END","RESAMPLE","EVERY","FOR"};
    private static readonly string[] Functions=["COUNT","MEAN","SUM","MIN","MAX","FIRST","LAST","MEDIAN","PERCENTILE","DISTINCT","DERIVATIVE","NON_NEGATIVE_DERIVATIVE","DIFFERENCE","SPREAD","STDDEV","NOW","FILL","TIME"];
    public static IReadOnlyList<EditorToken> Lex(string text)
    {
        if(text.Length>MaxDocumentChars)throw new ArgumentException("Editor document exceeds 64 Ki characters.");
        var list=new List<EditorToken>();string previous="";int i=0;
        while(i<text.Length)
        {
            int start=i;char c=text[i++];EditorTokenKind kind;
            if(char.IsWhiteSpace(c))
            {while(i<text.Length&&char.IsWhiteSpace(text[i]))i++;kind=EditorTokenKind.Whitespace;}
            else if(c=='-'&&i<text.Length&&text[i]=='-')
            {
                i++;while(i<text.Length&&text[i] is not ('\r' or '\n'))i++;
                // Ambiguous adjacent minus/minus is not normalized into a comment.
                kind=start==0||char.IsWhiteSpace(text[start-1])?EditorTokenKind.Comment:EditorTokenKind.Invalid;
            }
            else if(c=='/'&&i<text.Length&&text[i]=='*')
            {
                i++;int end=text.IndexOf("*/",i,StringComparison.Ordinal);
                bool nested=end>=0&&text.IndexOf("/*",i,end-i,StringComparison.Ordinal)>=0;
                i=end<0?text.Length:end+2;kind=end<0||nested?EditorTokenKind.Invalid:EditorTokenKind.Comment;
            }
            else if(c is '\'' or '"' || c=='/'&&previous is "FROM" or "=~" or "!~" or "BY")
            {
                bool closed=false,invalid=false;
                while(i<text.Length)
                {
                    char ch=text[i++];
                    if(ch==c){closed=true;break;}
                    if(ch is '\r' or '\n'){invalid=true;break;}
                    if(ch=='\\'){if(i>=text.Length){invalid=true;break;}if(text[i] is '\r' or '\n')invalid=true;i++;}
                }
                kind=!closed||invalid?EditorTokenKind.Invalid:c=='\''?EditorTokenKind.String:c=='"'?EditorTokenKind.QuotedIdentifier:EditorTokenKind.Regex;
            }
            else if(char.IsAsciiDigit(c))
            {
                while(i<text.Length&&(char.IsAsciiLetterOrDigit(text[i])||text[i] is '.' or 'µ'))i++;
                kind=EditorTokenKind.Number;
            }
            else if(char.IsLetter(c)||c=='_')
            {
                while(i<text.Length&&(char.IsLetterOrDigit(text[i])||text[i]=='_'))i++;
                kind=Keywords.Contains(text[start..i])?EditorTokenKind.Keyword:EditorTokenKind.Identifier;
            }
            else if(c is '(' or ')' or ',' or '.' or ';')kind=EditorTokenKind.Punctuation;
            else if("+-*/%=<>!|&^~".Contains(c))
            {
                if(i<text.Length&&(c is '=' or '!' or '<' or '>')&&(text[i] is '=' or '~' or '>'))i++;
                kind=EditorTokenKind.Operator;
            }
            else kind=EditorTokenKind.Invalid;
            list.Add(new(start,i-start,kind));
            if(kind is not (EditorTokenKind.Whitespace or EditorTokenKind.Comment))previous=kind is EditorTokenKind.Keyword?text[start..i].ToUpperInvariant():kind is EditorTokenKind.Operator or EditorTokenKind.Punctuation?text[start..i]:"VALUE";
        }
        return list;
    }

    /// <summary>Prevalidate every sanitized statement before any network call. Comments are replaced by spaces, not concatenated.</summary>
    public static IReadOnlyList<EditorStatement> Prepare(string document,bool scoped)
    {
        var tokens=Lex(document);
        if(tokens.Any(t=>t.Kind==EditorTokenKind.Invalid)||document.Any(c=>char.IsControl(c)&&c is not ('\r' or '\n' or '\t')))
            throw new ArgumentException("存在无法安全解析的字符、引号、正则或注释。");
        var result=new List<EditorStatement>();int start=0;
        var builder=new System.Text.StringBuilder();bool separator=false;
        void Add(int end)
        {
            string sql=builder.ToString().Trim();builder.Clear();separator=false;
            if(sql.Length==0)return;
            if(result.Count>=MaxStatements)throw new ArgumentException("每次最多执行 16 条只读语句。");
            ReadOnlyInfluxQl.Validate(sql,scoped);
            result.Add(new(start,end,sql));
        }
        foreach(var t in tokens)
        {
            if(t.Kind==EditorTokenKind.Punctuation&&document[t.Start]==';'){Add(t.Start);start=t.End;continue;}
            if(t.Kind is EditorTokenKind.Whitespace or EditorTokenKind.Comment){separator=true;continue;}
            if(separator&&builder.Length>0)builder.Append(' ');
            separator=false;builder.Append(document,t.Start,t.Length);
        }
        Add(document.Length);
        if(result.Count==0)throw new ArgumentException("没有可执行的只读语句。");
        return result.AsReadOnly();
    }
    public static IReadOnlyList<EditorStatement> PrepareCurrent(string text,int start,int end,bool scoped)
    {
        start=Math.Clamp(start,0,text.Length);end=Math.Clamp(end,start,text.Length);
        if(end>start)return Prepare(text[start..end],scoped);
        // Validate only selected/current segment, but lex the entire text to disambiguate semicolons.
        var tokens=Lex(text);
        if(tokens.Any(t=>t.Kind==EditorTokenKind.Invalid))throw new ArgumentException("文档含未闭合/歧义语法，请选中明确语句后执行。");
        int a=0,b=text.Length;
        foreach(var t in tokens)
        if(t.Kind==EditorTokenKind.Punctuation&&text[t.Start]==';')
        {if(t.End<=start)a=t.End;else{b=t.Start;break;}}
        if(string.IsNullOrWhiteSpace(text[a..b])&&a>0)
        {
            b=a-1;a=0;foreach(var t in tokens)if(t.Kind==EditorTokenKind.Punctuation&&text[t.Start]==';'&&t.Start<b)a=t.End;
        }
        return Prepare(text[a..b],scoped);
    }

    // Formatting preserves the token sequence, literal spelling, comments and punctuation.
    // Only recognized keyword casing and whitespace between clauses are changed.
    public static string Format(string text)
    {
        var tokens=Lex(text);if(tokens.Any(t=>t.Kind==EditorTokenKind.Invalid))throw new ArgumentException("格式化前请修正未闭合/歧义语法。");
        var result=new System.Text.StringBuilder(text.Length+128);int depth=0;bool firstWord=true;
        for(int i=0;i<tokens.Count;i++)
        {
            var t=tokens[i];string value=text.Substring(t.Start,t.Length);
            if(t.Kind==EditorTokenKind.Whitespace&&depth==0&&i+1<tokens.Count&&tokens[i+1].Kind==EditorTokenKind.Keyword&&i>0&&tokens[i-1].Kind!=EditorTokenKind.Comment)
            {
                var next=text.Substring(tokens[i+1].Start,tokens[i+1].Length).ToUpperInvariant();
                if(next is "FROM" or "WHERE" or "GROUP" or "ORDER" or "LIMIT" or "OFFSET" or "SLIMIT" or "SOFFSET")value="\n";
                else if(!value.Contains('\n')&&!value.Contains('\r'))value=" ";
            }
            else if(t.Kind==EditorTokenKind.Keyword&&firstWord)value=value.ToUpperInvariant();
            if(t.Kind is not(EditorTokenKind.Comment or EditorTokenKind.Whitespace))firstWord=t.Kind==EditorTokenKind.Punctuation&&value==";";
            if(t.Kind==EditorTokenKind.Punctuation){if(value=="(")depth++;else if(value==")")depth=Math.Max(0,depth-1);}
            result.Append(value);
        }
        string formatted=result.ToString();
        if(formatted.Length>MaxDocumentChars)throw new ArgumentException("格式化后文档过长。");
        return formatted;
    }

    public static (string Text,int Start,int End) ToggleComment(string text,int start,int end)
    {
        start=Math.Clamp(start,0,text.Length);end=Math.Clamp(end,start,text.Length);
        int a=start;while(a>0&&text[a-1]!='\n')a--;
        int b=end;if(b>a&&b>0&&text[b-1]=='\n')b--;while(b<text.Length&&text[b]!='\n')b++;
        var selected=text[a..b];var lines=selected.Split('\n');
        bool uncomment=lines.Where(l=>!string.IsNullOrWhiteSpace(l)).All(l=>l.TrimStart().StartsWith("--",StringComparison.Ordinal));
        var mapped=lines.Select(line=>
        {
            if(string.IsNullOrWhiteSpace(line))return line;
            int p=0;while(p<line.Length&&line[p] is ' ' or '\t')p++;
            if(uncomment){int count=2;if(p+2<line.Length&&line[p+2]==' ')count++;return line.Remove(p,count);}
            if(line.AsSpan(p).StartsWith("--",StringComparison.Ordinal))return line;
            return line.Insert(p,"-- ");
        });
        string replacement=string.Join("\n",mapped),output=text[..a]+replacement+text[b..];
        if(output.Length>MaxDocumentChars)throw new ArgumentException("注释后文档过长。");
        return (output,a,a+replacement.Length);
    }

    public static IReadOnlyList<EditorSuggestion> Suggest(string text,int caret,IEnumerable<string> measurements,
        IEnumerable<string> fields,IEnumerable<string> tags,string? selectedMeasurement,string? tagKey=null,IEnumerable<string>? tagValues=null,bool force=false)
    {
        if(text.Length>MaxDocumentChars)return [];
        caret=Math.Clamp(caret,0,text.Length);
        var tokens=Lex(text);
        if(tokens.Any(t=>t.Start<caret&&(caret<t.End||t.Kind==EditorTokenKind.Invalid&&caret==t.End)&&t.Kind is EditorTokenKind.String or EditorTokenKind.QuotedIdentifier or EditorTokenKind.Regex or EditorTokenKind.Comment or EditorTokenKind.Invalid))
            return [];
        int a=caret,b=caret;
        while(a>0&&(char.IsLetterOrDigit(text[a-1])||text[a-1]=='_'))a--;
        while(b<text.Length&&(char.IsLetterOrDigit(text[b])||text[b]=='_'))b++;
        string prefix=text[a..caret];
        var active=tokens.Where(t=>t.End<=a&&t.Kind is not(EditorTokenKind.Whitespace or EditorTokenKind.Comment)).ToArray();
        int lastSemi=Array.FindLastIndex(active,t=>t.Kind==EditorTokenKind.Punctuation&&text[t.Start]==';');
        active=active.Skip(lastSemi+1).ToArray();
        string Word(EditorToken t)=>text.Substring(t.Start,t.Length);
        string previous=active.Length>0?Word(active[^1]).ToUpperInvariant():"";
        var candidates=new List<(string Label,string Kind,string Insertion)>();
        void Add(IEnumerable<string> names,string kind,Func<string,string> insert)
        {
            foreach(var n in names.Take(500))
            {if(string.IsNullOrEmpty(n)||n.Length>256||n.Any(char.IsControl))continue;candidates.Add((n,kind,insert(n)));}
        }
        if(previous=="FROM") Add(measurements,"测量",n=>InfluxHttpClient.QuoteIdentifier(n));
        else
        {
            int statementStart=lastSemi>=0?tokens.Where(t=>t.End<=a&&t.Kind==EditorTokenKind.Punctuation&&text[t.Start]==';').Last().End:0;
            int statementEnd=tokens.FirstOrDefault(t=>t.Start>=caret&&t.Kind==EditorTokenKind.Punctuation&&text[t.Start]==';').Start;
            if(statementEnd==0)statementEnd=text.Length;
            var local=tokens.Where(t=>t.Start>=statementStart&&t.End<=statementEnd&&t.Kind is not(EditorTokenKind.Whitespace or EditorTokenKind.Comment)).ToArray();
            int from=Array.FindIndex(local,t=>t.Kind==EditorTokenKind.Keyword&&Word(t).Equals("FROM",StringComparison.OrdinalIgnoreCase));
            bool matching=from<0||from+1<local.Length&&Word(local[from+1]).Trim('"').Equals(selectedMeasurement,StringComparison.Ordinal);
            if(matching)
            {
                Add(fields,"字段",n=>InfluxHttpClient.QuoteIdentifier(n));
                Add(tags,"Tag",n=>InfluxHttpClient.QuoteIdentifier(n));
                if(active.Length>=2&&previous=="="&&Word(active[^2]).Trim('"')==tagKey)
                    Add((tagValues??[]).Where(v=>v.All(c=>char.IsLetterOrDigit(c)||c is '_' or '-' or '.' or ':')),"Tag 值",n=>"'"+n+"'");
            }
            Add(Functions,"函数",n=>n.ToLowerInvariant()+"()");
            Add(Keywords.Where(n=>n is not ("INTO" or "CREATE" or "DROP" or "DELETE" or "ALTER" or "GRANT" or "REVOKE" or "KILL" or "SET" or "BEGIN" or "END" or "RESAMPLE")),"关键字",n=>n);
        }
        if(prefix.Length==0&&!force&&previous!="FROM")return [];
        return candidates.Where(c=>c.Label.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))
            .DistinctBy(c=>c.Insertion,StringComparer.Ordinal).OrderBy(c=>c.Kind=="关键字"?1:0).ThenBy(c=>c.Label,StringComparer.OrdinalIgnoreCase)
            .Take(15).Select(c=>new EditorSuggestion(c.Label,c.Kind,c.Insertion,a,b)).ToArray();
    }
}
