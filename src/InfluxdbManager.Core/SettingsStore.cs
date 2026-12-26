using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace InfluxdbManager.Core;

public enum UiTheme { System,Light,Dark }
public sealed record ManagerSettings(UiTheme Theme=UiTheme.System,int MetadataTimeoutSeconds=15,int FullQueryMinutes=10,
    /* Legacy v1 field: ignored by the query UI. */ int ResultRows=25,int WriteBatchPoints=1000,int WriteTimeoutSeconds=60,ResultTimeMode TimeMode=ResultTimeMode.Raw)
{
    public void Validate()
    {
        if(!Enum.IsDefined(Theme)||!Enum.IsDefined(TimeMode)||MetadataTimeoutSeconds is<5 or>120||FullQueryMinutes is<1 or>30||
            ResultRows is<10 or>100||WriteBatchPoints is<1 or>5000||WriteTimeoutSeconds is<5 or>120)
            throw new ArgumentException("Invalid settings range.");
    }
}
internal sealed record SettingsDocument(int Version,ManagerSettings Settings);
[JsonSerializable(typeof(SettingsDocument))]
internal partial class SettingsContext:JsonSerializerContext{}
public sealed record SettingsSnapshot(ManagerSettings Settings,string Revision);
public sealed class SettingsStore
{
    private readonly string _path;
    public SettingsStore(string path)=>_path=Path.GetFullPath(path);
    public SettingsSnapshot Load()
    {
        try
        {
            using var file=new FileStream(_path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
            if(file.Length>65536)throw new InvalidDataException("Settings too large.");
            var data=new byte[(int)file.Length];file.ReadExactly(data);if(file.ReadByte()!=-1)throw new InvalidDataException("Settings changed.");
            var document=JsonSerializer.Deserialize(data,SettingsContext.Default.SettingsDocument);
            if(document is null||document.Version!=1||document.Settings is null)throw new InvalidDataException("Invalid settings version.");
            document.Settings.Validate();return new(document.Settings,Convert.ToHexString(SHA256.HashData(data)));
        }
        catch(FileNotFoundException){return new(new(),"");}
        catch(DirectoryNotFoundException){return new(new(),"");}
    }
    public SettingsSnapshot Save(ManagerSettings settings,string expectedRevision)
    {
        settings.Validate();Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        using var fileLock=new FileStream(_path+".lock",FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        if(Load().Revision!=expectedRevision)throw new InvalidOperationException("Settings changed.");
        byte[] data=JsonSerializer.SerializeToUtf8Bytes(new SettingsDocument(1,settings),SettingsContext.Default.SettingsDocument);
        string temp=_path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            using(var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){file.Write(data);file.Flush(true);}
            File.Move(temp,_path,true);
        }
        finally{if(File.Exists(temp))File.Delete(temp);}
        return new(settings,Convert.ToHexString(SHA256.HashData(data)));
    }
}
