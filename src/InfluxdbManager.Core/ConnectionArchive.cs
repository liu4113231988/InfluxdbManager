using System.Text.Json;
using System.Text.Json.Serialization;

namespace InfluxdbManager.Core;

internal sealed record ArchiveDocument(string Format,ConnectionProfile[] Profiles);
[JsonSerializable(typeof(ArchiveDocument))]
internal partial class ArchiveContext:JsonSerializerContext{}
public sealed record ConnectionMergePlan(string BaseRevision,IReadOnlyList<SavedConnection> Items,IReadOnlyList<string> Added,int Skipped,int Renamed);

public static class ConnectionArchive
{
    private const string Format="InfluxdbManager.connections.v1";
    private const int Limit=1024*1024;
    public static async Task ExportAsync(string path,IReadOnlyList<SavedConnection> items,CancellationToken token=default)
    {
        if(!Path.IsPathFullyQualified(path))throw new ArgumentException("Local path required.");
        ConnectionStore.Validate(items.ToArray());
        byte[] data=JsonSerializer.SerializeToUtf8Bytes(new ArchiveDocument(Format,items.Select(x=>x.Profile).ToArray()),ArchiveContext.Default.ArchiveDocument);
        if(data.Length>Limit)throw new InvalidDataException("Archive too large.");
        string dest=Path.GetFullPath(path);
        if(File.Exists(dest)||Directory.Exists(dest))throw new IOException("Choose a new export file.");
        string temp=Path.Combine(Path.GetDirectoryName(dest)!,".influx-connections-"+Guid.NewGuid().ToString("N")+".tmp");
        try
        {
            await using(var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,FileOptions.Asynchronous))
            {await file.WriteAsync(data,token).ConfigureAwait(false);await file.FlushAsync(token).ConfigureAwait(false);file.Flush(true);}
            token.ThrowIfCancellationRequested();File.Move(temp,dest,false);
        }
        finally{if(File.Exists(temp))File.Delete(temp);}
    }
    public static async Task<IReadOnlyList<ConnectionProfile>> ReadAsync(string path,CancellationToken token=default)
    {
        if(!Path.IsPathFullyQualified(path))throw new ArgumentException("Local path required.");
        await using var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,8192,FileOptions.Asynchronous);
        if(input.Length>Limit)throw new InvalidDataException("Connection archive too large.");
        using var memory=new MemoryStream();var buffer=new byte[8192];
        while(true){int n=await input.ReadAsync(buffer,token).ConfigureAwait(false);if(n==0)break;if(memory.Length+n>Limit)throw new InvalidDataException("Archive too large.");memory.Write(buffer,0,n);}
        var data=memory.ToArray();using var json=JsonDocument.Parse(data);
        CheckProperties(json.RootElement,["Format","Profiles"]);
        if(!json.RootElement.TryGetProperty("Profiles",out var profiles)||profiles.ValueKind!=JsonValueKind.Array||profiles.GetArrayLength()>500)throw new InvalidDataException("Invalid profiles.");
        foreach(var item in profiles.EnumerateArray())CheckProperties(item,["Name","Address","Database","UserName","UseToken","MiniInflux"]);
        var doc=JsonSerializer.Deserialize(data,ArchiveContext.Default.ArchiveDocument);
        if(doc is null||doc.Format!=Format||doc.Profiles is null)throw new InvalidDataException("Only the new manager connection archive is supported.");
        ConnectionStore.Validate(doc.Profiles.Select(x=>new SavedConnection(Guid.NewGuid(),x)).ToArray());
        return Array.AsReadOnly(doc.Profiles);
    }
    private static void CheckProperties(JsonElement element,IReadOnlyList<string> allowed)
    {
        if(element.ValueKind!=JsonValueKind.Object)throw new InvalidDataException("Invalid archive object.");
        var seen=new HashSet<string>(StringComparer.Ordinal);
        foreach(var property in element.EnumerateObject())
            if(!allowed.Contains(property.Name,StringComparer.Ordinal)||!seen.Add(property.Name))
                throw new InvalidDataException("Unknown or duplicate archive property.");
    }
    public static ConnectionMergePlan Plan(ConnectionSnapshot current,IReadOnlyList<ConnectionProfile> imported)
    {
        ConnectionStore.Validate(current.Items.ToArray());
        ConnectionStore.Validate(imported.Select(x=>new SavedConnection(Guid.NewGuid(),x)).ToArray());
        var entries=current.Items.ToList();var names=entries.Select(x=>x.Profile.Name.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var added=new List<string>();int skipped=0,renamed=0;
        foreach(var profile in imported)
        {
            if(entries.Any(x=>x.Profile.Name.Trim().Equals(profile.Name.Trim(),StringComparison.OrdinalIgnoreCase)&&
                (x.Profile with{Name=profile.Name})==profile)){skipped++;continue;}
            var next=profile;
            if(names.Contains(profile.Name.Trim()))
            {
                int index=2;bool duplicate=false;
                while(true)
                {
                    string suffix=" (导入"+index++ +")";string name=profile.Name.Trim();
                    int cut=Math.Min(name.Length,128-suffix.Length);
                    if(cut<name.Length&&cut>0&&char.IsHighSurrogate(name[cut-1]))cut--;
                    string candidate=name[..cut]+suffix;
                    next=profile with{Name=candidate};
                    if(!names.Contains(candidate))break;
                    if(entries.Any(x=>x.Profile==next)){duplicate=true;break;}
                }
                if(duplicate){skipped++;continue;}
                renamed++;
            }
            names.Add(next.Name.Trim());entries.Add(new(Guid.NewGuid(),next));added.Add(next.Name);
            if(entries.Count>500)throw new InvalidDataException("Merged connection count exceeds 500.");
        }
        var array=entries.ToArray();ConnectionStore.Validate(array);
        return new(current.Revision,Array.AsReadOnly(array),added.AsReadOnly(),skipped,renamed);
    }
}
