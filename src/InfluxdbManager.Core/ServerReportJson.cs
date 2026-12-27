using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace InfluxdbManager.Core;

/// <summary>Formats only the already redacted server report. Numeric values
/// remain JSON numbers (including Int64), and repeated columns remain distinct.</summary>
public static class ServerReportJson
{
    public static string Format(QueryStreamChunk report,int start=0,int? count=null)
    {
        ArgumentNullException.ThrowIfNull(report);
        var p=report.Page;
        if(start<0||start>p.RowCount||count is <0)throw new ArgumentOutOfRangeException(nameof(start));
        int end=start+Math.Min(count??p.RowCount,p.RowCount-start);
        bool unique=p.Columns.Distinct(StringComparer.Ordinal).Count()==p.Columns.Count;
        using var buffer=new MemoryStream();
        using(var w=new Utf8JsonWriter(buffer,new JsonWriterOptions{Indented=true,Encoder=JavaScriptEncoder.UnsafeRelaxedJsonEscaping}))
        {
            w.WriteStartObject();w.WriteString("section",report.SeriesName);
            w.WriteStartObject("tags");foreach(var tag in report.Tags)w.WriteString(tag.Key,tag.Value);w.WriteEndObject();
            w.WriteNumber("rowCount",p.RowCount);w.WriteNumber("offset",start);
            if(!unique){w.WriteStartArray("columns");foreach(var c in p.Columns)w.WriteStringValue(c);w.WriteEndArray();}
            w.WriteStartArray("rows");
            for(int r=start;r<end;r++)
            {
                if(unique)w.WriteStartObject();else w.WriteStartArray();
                for(int c=0;c<p.Columns.Count;c++)
                {
                    var value=p.GetValue(r,c);
                    if(unique)
                    {
                        if(value.Kind==ResultValueKind.Missing)continue;
                        w.WritePropertyName(p.Columns[c]);
                    }
                    else
                    {
                        w.WriteStartObject();w.WriteString("name",p.Columns[c]);
                        if(value.Kind==ResultValueKind.Missing){w.WriteBoolean("missing",true);w.WriteEndObject();continue;}
                        w.WritePropertyName("value");
                    }
                    if(value.Kind==ResultValueKind.Json&&value.Value is{} json)
                    {
                        using var document=JsonDocument.Parse(json);document.RootElement.WriteTo(w);
                    }
                    else QueryChunkCodec.WriteValue(w,value);
                    if(!unique)w.WriteEndObject();
                }
                if(unique)w.WriteEndObject();else w.WriteEndArray();
            }
            w.WriteEndArray();w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.ToArray());
    }
}
