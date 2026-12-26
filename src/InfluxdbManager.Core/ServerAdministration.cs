using System.Globalization;

namespace InfluxdbManager.Core;

public sealed record InfluxUser(string Name,bool Administrator);
public sealed record InfluxGrant(string Database,string Privilege);
public enum UserOperation { Create,Drop,SetPassword,GrantAdministrator,RevokeAdministrator,Grant,Revoke }
public enum DatabasePrivilege { Read,Write,All }
public sealed class UserChange
{
    public UserOperation Operation { get; }
    public string User { get; }
    public string? Database { get; }
    public DatabasePrivilege Privilege { get; }
    public bool Administrator { get; }
    public bool NeedsPassword => Operation is UserOperation.Create or UserOperation.SetPassword;
    public UserChange(UserOperation operation,string user,string? database=null,DatabasePrivilege privilege=DatabasePrivilege.Read,bool administrator=false)
    {
        SeriesTagEquals.SafeAtom(user);
        if(user.Contains(':')||!Enum.IsDefined(operation)||!Enum.IsDefined(privilege))throw new ArgumentException("Invalid user or privilege.");
        if(operation is UserOperation.Grant or UserOperation.Revoke)
        {ArgumentNullException.ThrowIfNull(database);SeriesTagEquals.SafeAtom(database);}
        else if(database is not null)throw new ArgumentException("Database is only valid for a database grant.");
        Operation=operation;User=user;Database=database;Privilege=privilege;Administrator=administrator;
    }
    // This description contains no password or executable untrusted statement.
    public string Description => Operation switch
    {
        UserOperation.Create=>$"创建用户 {User}"+(Administrator?"（管理员）":""),
        UserOperation.Drop=>$"删除用户 {User}",
        UserOperation.SetPassword=>$"修改用户 {User} 的密码",
        UserOperation.GrantAdministrator=>$"授予 {User} 全局管理员权限",
        UserOperation.RevokeAdministrator=>$"撤销 {User} 全局管理员权限",
        UserOperation.Grant=>$"授予 {User} 数据库 {Database} 的 {Privilege} 权限",
        UserOperation.Revoke=>$"撤销 {User} 数据库 {Database} 的 {Privilege} 权限",
        _=>throw new ArgumentException("Invalid operation.")
    };
    internal string Sql(string? password)
    {
        string u=InfluxHttpClient.QuoteIdentifier(User);
        if(NeedsPassword)
        {
            if(string.IsNullOrEmpty(password)||password.Length>512||password.Any(char.IsControl))
                throw new ArgumentException("Invalid password.");
        }
        else if(password is not null)throw new ArgumentException("Unexpected password.");
        string Secret()=>"'"+password!.Replace("\\","\\\\").Replace("'","\\'")+"'";
        return Operation switch
        {
            UserOperation.Create=>"CREATE USER "+u+" WITH PASSWORD "+Secret()+(Administrator?" WITH ALL PRIVILEGES":""),
            UserOperation.Drop=>"DROP USER "+u,
            UserOperation.SetPassword=>"SET PASSWORD FOR "+u+" = "+Secret(),
            UserOperation.GrantAdministrator=>"GRANT ALL PRIVILEGES TO "+u,
            UserOperation.RevokeAdministrator=>"REVOKE ALL PRIVILEGES FROM "+u,
            UserOperation.Grant=>"GRANT "+Privilege.ToString().ToUpperInvariant()+" ON "+InfluxHttpClient.QuoteIdentifier(Database!)+" TO "+u,
            UserOperation.Revoke=>"REVOKE "+Privilege.ToString().ToUpperInvariant()+" ON "+InfluxHttpClient.QuoteIdentifier(Database!)+" FROM "+u,
            _=>throw new ArgumentException("Invalid operation.")
        };
    }
}
public enum MiniTokenPermission { Read,Write,All }
public sealed record MiniTokenInfo(string Id,string Name,string Prefix,string Permissions,string? CreatedAt);
public sealed class CreatedMiniToken
{
    internal CreatedMiniToken(MiniTokenInfo info,string secret){Info=info;Secret=secret;}
    public MiniTokenInfo Info { get; }
    public string Secret { get; }
    public override string ToString()=>"Created token "+Info.Name+" (secret omitted)";
}
public enum ServerReportKind { Diagnostics,Statistics }
public sealed class RunningQueryInfo
{
    internal RunningQueryInfo(Guid owner,long id,string query,string database,string host,string duration,string status,double? milliseconds,string fingerprint,DateTimeOffset observed)
    {Owner=owner;Id=id;Query=query;Database=database;Host=host;Duration=duration;Status=status;Milliseconds=milliseconds;Fingerprint=fingerprint;Observed=observed;}
    internal Guid Owner {get;}
    internal double? Milliseconds {get;}
    internal string Fingerprint {get;}
    internal DateTimeOffset Observed {get;}
    public long Id {get;}
    public string Query {get;}
    public string Database {get;}
    public string Host {get;}
    public string Duration {get;}
    public string Status {get;}
    public bool CanKill=>Id>0&&Milliseconds.HasValue&&!Query.TrimStart().StartsWith("SHOW QUERIES",StringComparison.OrdinalIgnoreCase);
}
