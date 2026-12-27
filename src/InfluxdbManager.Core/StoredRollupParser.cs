using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace InfluxdbManager.Core;

/// <summary>
/// Recognizes only our safe aggregate CQ subset (including server-normalized
/// definitions). No stored SQL is sent for execution; always regenerate the
/// typed historical query and require a fresh preview.
/// </summary>
public static class StoredRollupParser
{
    public static bool TryParse(ContinuousQueryInfo info,[NotNullWhen(true)] out RollupDefinition? rollup)
    {
        rollup=null;
        if(info is null||string.IsNullOrWhiteSpace(info.Query)||info.Query.Length>8192)return false;
        try
        {
            var p=new Parser(info.Query);
            if(p.Take("CREATE"))
            {
                p.Expect("CONTINUOUS");p.Expect("QUERY");
                if(p.Identifier()!=info.Name)throw Bad();
                p.Expect("ON");if(p.Identifier()!=info.Database)throw Bad();
                if(p.Take("RESAMPLE")){p.Expect("EVERY");_ = p.Seconds();p.Expect("FOR");_ = p.Seconds();}
                p.Expect("BEGIN");
            }
            else p.BodyOnly=true;
            p.Expect("SELECT");
            var fields=new List<RollupField>();
            do
            {
                if(fields.Count>=RollupDefinition.MaxFields)throw Bad();
                var function=p.Function();
                if(!Enum.TryParse<RollupAggregate>(function,true,out var agg)||!Enum.IsDefined(agg)||
                    !function.Equals(agg.ToString(),StringComparison.OrdinalIgnoreCase))throw Bad();
                p.Expect("(");var sourceField=p.Identifier();p.Expect(")");p.Expect("AS");
                fields.Add(new(sourceField,p.Identifier(),agg));
            }while(p.Take(","));
            p.Expect("INTO");var target=p.Qualified(info.Database);
            p.Expect("FROM");var source=p.Qualified(info.Database);
            p.Expect("GROUP");p.Expect("BY");p.Expect("time");p.Expect("(");int bucket=p.Seconds();p.Expect(")");
            p.Expect(",");p.Expect("*");p.Expect("fill");p.Expect("(");p.Expect("none");p.Expect(")");
            if(!p.BodyOnly)p.Expect("END");
            p.Take(";");if(!p.Done)throw Bad();
            rollup=new(info.Database,source.Policy,source.Measurement,target.Policy,target.Measurement,bucket,fields);
            return true;
        }
        catch(Exception ex) when(ex is ArgumentException or OverflowException){return false;}
    }

    private static ArgumentException Bad()=>new("CQ definition is outside the supported typed subset.");

    private sealed class Parser(string text)
    {
        private int _at;
        public bool BodyOnly {get;set;}
        private void Space(){while(_at<text.Length&&char.IsWhiteSpace(text[_at]))_at++;}
        public bool Done{get{Space();return _at==text.Length;}}
        private (string Word,bool Quoted) Next()
        {
            Space();if(_at>=text.Length)throw Bad();
            int start=_at;char c=text[_at++];
            if(c=='"')
            {
                start=_at;
                while(_at<text.Length&&text[_at]!='"')_at++;
                if(_at==text.Length)throw Bad();
                string quoted=text[start.._at++];
                SeriesTagEquals.SafeAtom(quoted);
                return(quoted,true);
            }
            if(c is '(' or ')' or '.' or ',' or '*' or ';')return(c.ToString(),false);
            if(!char.IsAsciiLetterOrDigit(c)&&c!='_')throw Bad();
            while(_at<text.Length&&(char.IsAsciiLetterOrDigit(text[_at])||text[_at]=='_'))_at++;
            return(text[start.._at],false);
        }
        public bool Take(string expected)
        {
            int before=_at;
            if(Done){_at=before;return false;}
            var t=Next();
            if(!t.Quoted&&t.Word.Equals(expected,StringComparison.OrdinalIgnoreCase))return true;
            _at=before;return false;
        }
        public void Expect(string expected){if(!Take(expected))throw Bad();}
        public string Function(){var t=Next();if(t.Quoted)throw Bad();return t.Word;}
        public string Identifier()
        {
            var t=Next();
            if(!t.Quoted&&!(char.IsAsciiLetter(t.Word[0])||t.Word[0]=='_'))throw Bad();
            SeriesTagEquals.SafeAtom(t.Word);
            return t.Word;
        }
        public (string Policy,string Measurement) Qualified(string db)
        {
            var a=Identifier();Expect(".");var b=Identifier();
            if(!Take("."))return(a,b);
            if(a!=db)throw Bad();
            return(b,Identifier());
        }
        public int Seconds()
        {
            var t=Next();if(t.Quoted)throw Bad();
            string word=t.Word;int at=0;long total=0;
            while(at<word.Length)
            {
                int begin=at;while(at<word.Length&&char.IsAsciiDigit(word[at]))at++;
                if(begin==at||at>=word.Length||!long.TryParse(word.AsSpan(begin,at-begin),NumberStyles.None,CultureInfo.InvariantCulture,out long n)||n<=0)throw Bad();
                int factor=word[at++] switch{'s'=>1,'m'=>60,'h'=>3600,'d'=>86400,'w'=>604800,_=>throw Bad()};
                total=checked(total+checked(n*factor));if(total>31L*86400)throw Bad();
            }
            if(total==0)throw Bad();
            return checked((int)total);
        }
    }
}
