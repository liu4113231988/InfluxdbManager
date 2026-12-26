namespace InfluxdbManager.Core;

internal static class ConnectionStoreSmoke
{
    public static void Verify()
    {
        var dir = Path.Combine(Path.GetTempPath(), "influxdbmanager-smoke-" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(dir, "connections.json");
        try
        {
            var store = new ConnectionStore(path);
            if (store.Load().Items.Count != 0) throw new Exception("Empty configuration.");
            var a = new SavedConnection(Guid.NewGuid(), new ConnectionProfile("中文", "http://localhost:8086", "库", "tester"));
            var first = store.Save([a], "");
            var second = store.Save([a with { Profile = a.Profile with { Name = "Rename" } }], first.Revision);
            if (store.Load().Items.Single().Profile.Name != "Rename") throw new Exception("Save roundtrip.");
            if (File.ReadAllText(path).Contains("password", StringComparison.OrdinalIgnoreCase)) throw new Exception("Password persisted.");
            try { store.Save([], first.Revision); throw new Exception("Stale save accepted."); }
            catch (InvalidOperationException) { }
            try { store.Save([a, a with { Id = Guid.NewGuid() }], second.Revision); throw new Exception("Duplicate accepted."); }
            catch (InvalidDataException) { }
            if (store.Save([], second.Revision).Items.Count != 0) throw new Exception("Delete failed.");
            File.WriteAllText(path, "bad json");
            try { store.Save([a], ""); throw new Exception("Bad file overwritten."); }
            catch (System.Text.Json.JsonException) { }
            if (File.ReadAllText(path) != "bad json") throw new Exception("Corrupt file not preserved.");
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }
}
