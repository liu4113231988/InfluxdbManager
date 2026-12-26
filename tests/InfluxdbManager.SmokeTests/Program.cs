using InfluxdbManager.Core;
FoundationSmoke.Verify();
Console.WriteLine("PASS: profile JSON, profile file CRUD/revisions, endpoint validation, HTTP metadata, read-only policy, streamed multi-series, disk paging and atomic exports, errors, cancellation and redaction.");
if (args.Length == 2 && args[0] == "--influx-fixture" && int.TryParse(args[1], out int port))
{
    await RealInfluxFixture.VerifyAsync(port);
    await RealManagementFixture.VerifyAsync(port,false);
    await RealServerFixture.VerifyAsync(port,false);
    await RealWriteFixture.VerifyAsync(port,false);
    await RealEditorFixture.VerifyAsync(port,false);
    await RealMetadataFixture.VerifyAsync(port,false);
}
else if (args.Length == 2 && args[0] == "--mini-fixture" && int.TryParse(args[1], out int miniPort))
{
    await RealManagementFixture.VerifyAsync(miniPort,true,Environment.GetEnvironmentVariable("FIXTURE_READ_TOKEN"));
    await RealServerFixture.VerifyAsync(miniPort,true,Environment.GetEnvironmentVariable("FIXTURE_READ_TOKEN"));
    await RealWriteFixture.VerifyAsync(miniPort,true,Environment.GetEnvironmentVariable("FIXTURE_READ_TOKEN"));
    await RealEditorFixture.VerifyAsync(miniPort,true);
    await RealMetadataFixture.VerifyAsync(miniPort,true);
}
else if (args.Length != 0)
    throw new ArgumentException("Expected --influx-fixture <loopback-port>.");
