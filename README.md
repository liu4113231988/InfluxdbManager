# InfluxdbManager

基于 .NET 10 LTS 和 AwAUI 的新版 InfluxDB 1.x 桌面管理工具，目标兼容 InfluxDB 1.12.x 及 MiniInflux，首期仅支持 **Windows x64 Native AOT**。

目前已完成连接管理、多连接会话、分层元数据对象浏览、指定库测试和只读测点预览（最多 200 行）及单语句 InfluxQL 流式有界预览，包含完整磁盘分页与 CSV/JSON 流式导出，尚非完整查询/管理工具。原功能逐项对照见 [FEATURE_PARITY](docs/FEATURE_PARITY.md)。

这是独立的新工程，[InfluxDBStudio](https://github.com/liu4113231988/InfluxDBStudio) 保持原样；当前不是可替换旧应用的正式版本。

- [完整迁移计划与功能对应表](docs/MIGRATION_PLAN.md)
- [开发进度与验证记录](docs/PROGRESS.md)
- [架构及技术约束](docs/ARCHITECTURE.md)

## 构建

需要 global.json 中固定的 .NET 10 SDK（10.0.405）；Windows 原生发布还需要 Visual Studio Build Tools 的 Desktop development with C++、MSVC x64 和 Windows SDK。

```powershell
dotnet restore InfluxdbManager.slnx
dotnet build InfluxdbManager.slnx -c Release --no-restore
dotnet run --project tests/InfluxdbManager.SmokeTests -c Release --no-build
dotnet run --project src/InfluxdbManager.App -c Release --no-build
dotnet publish src/InfluxdbManager.App -p:PublishProfile=WindowsX64Aot
$p = Start-Process ./artifacts/win-x64-aot/InfluxdbManager.exe -ArgumentList "--self-test" -PassThru -Wait
if ($p.ExitCode -ne 0) { throw "Native smoke test failed: $($p.ExitCode)" }
```

CI 只验证 Windows；不自动发布正式 Release。所有代码在默认主分支进行普通提交，每项功能必须同时更新迁移清单和验证记录。
