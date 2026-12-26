namespace InfluxdbManager.Core;

internal static class ConnectionStoreSmoke
{
    public static void Verify()
    {
        var dir = Path.Combine(Path.GetTempPath(), "influxdbmanager-smoke-" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(dir, "connections.json");
        try
        {
            var store = ConnectionStore.ForSmokeTests(path);
            if (store.Load().Items.Count != 0) throw new Exception("Empty configuration.");
            Directory.CreateDirectory(dir);
            File.WriteAllText(path,"{\"Version\":1,\"Items\":[]}");
            var legacy=store.Load();
            if(legacy.Items.Count!=0)throw new Exception("Legacy v1 connection read failed.");
            var a = new SavedConnection(Guid.NewGuid(), new ConnectionProfile("中文", "http://localhost:8086", "库", "tester"));
            var first = store.Save([a], legacy.Revision);
            var second = store.Save([a with { Profile = a.Profile with { Name = "Rename" } }], first.Revision);
            if (store.Load().Items.Single().Profile.Name != "Rename") throw new Exception("Save roundtrip.");
            if (File.ReadAllText(path).Contains("password", StringComparison.OrdinalIgnoreCase)) throw new Exception("Password persisted.");
            try { store.Save([], first.Revision); throw new Exception("Stale save accepted."); }
            catch (InvalidOperationException) { }
            try { store.Save([a, a with { Id = Guid.NewGuid() }], second.Revision); throw new Exception("Duplicate accepted."); }
            catch (InvalidDataException) { }
            var secretEntry=store.WithCredential(second.Items.Single(),"synthetic-中文-credential",true);
            var secured=store.Save([secretEntry],second.Revision);
            var reloaded=store.Load().Items.Single();
            var reader=OperatingSystem.IsWindows()?new ConnectionStore(path):store;
            if (!reader.TryReadCredential(reloaded,out var pwd)||pwd!="synthetic-中文-credential"||
                !reloaded.AllowHttpAuth||File.ReadAllText(path).Contains("synthetic-中文-credential"))
                throw new Exception("Protected credential roundtrip failed.");
            if(reader.TryReadCredential(reloaded with{Id=Guid.NewGuid()},out _)||
               reader.TryReadCredential(reloaded with{Profile=reloaded.Profile with{Address="http://another-server:8086"}},out _)||
               reader.TryReadCredential(reloaded with{AllowHttpAuth=false},out _))
                throw new Exception("Credential identity binding failed.");
            var token=store.WithCredential(new SavedConnection(Guid.NewGuid(),new ConnectionProfile("Token","https://localhost:8086",UseToken:true,MiniInflux:true)),"example-token",false);
            if(!reader.TryReadCredential(token,out var value)||value!="example-token")throw new Exception("Token roundtrip failed.");
            var archive=Path.Combine(dir,"archive.json");
            ConnectionArchive.ExportAsync(archive,[reloaded,token]).GetAwaiter().GetResult();
            if(File.ReadAllText(archive).Contains("ProtectedCredential")||File.ReadAllText(archive).Contains("AllowHttpAuth")||
               File.ReadAllText(archive).Contains("example-token")||ConnectionArchive.ReadAsync(archive).GetAwaiter().GetResult().Count!=2)
                throw new Exception("Portable archive contains private credential configuration.");
            if (store.Save([], secured.Revision).Items.Count != 0) throw new Exception("Delete failed.");
            File.WriteAllText(path, "bad json");
            try { store.Save([a], ""); throw new Exception("Bad file overwritten."); }
            catch (System.Text.Json.JsonException) { }
            if (File.ReadAllText(path) != "bad json") throw new Exception("Corrupt file not preserved.");
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }
}
