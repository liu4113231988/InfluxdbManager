# 开发进度与验证记录

本文件是每轮开发的可追溯记录。任务范围、验收门槛及旧功能对应见 [MIGRATION_PLAN](MIGRATION_PLAN.md)。

## 2026-12-26 · 初始化（P0）

- 建立独立 .NET 10 solution、AwAUI 0.3.24 桌面基础窗口、AOT 兼容 Core、无反射 JSON profile smoke、Windows x64 Native AOT profile 与 Windows CI；原 InfluxDBStudio 未改动。
- 确定完整迁移计划：P0–P5，覆盖旧版连接、元数据、查询/导出、管理功能、设置、诊断、权限、AOT 和性能验收。
- 当前工程只有初始化基础 UI 和少量核心模型，不具备数据库连接、查询或管理能力。没有发布正式版本。
- 验证（云端 .NET SDK 10.0.405，非 Windows 发布环境）：
  - `dotnet restore InfluxdbManager.slnx --locked-mode` 通过。
  - Release solution build 通过，0 warning / 0 error。
  - SmokeTests 与桌面程序 `--self-test` 退出码 0，覆盖源生成 profile JSON、中文往返、拒绝非 HTTP(S) / URL 内嵌凭据、查询串与 fragment。JSON 反射默认关闭。
  - 将相同源码复制到隔离目录执行 Linux x64 Native AOT 编译（只作为云端技术验证，不发布 Linux）：原生 ELF 12,402,256 bytes，0 IL2026 / IL3050，执行 `--self-test` 退出码 0；使用本地 MSBuild task-host 兼容处理，仅在隔离测试目录生效。未运行真实桌面窗口，未接入 DataGrid，不代表第三方控件 AOT 已验收。
  - Windows x64 CI、Native AOT EXE、实际窗口、实际 InfluxDB/MiniInflux 尚未验证；P0-03/04/05 保持未完成。
- 下一步：先完成 P0-03/04/05 的 Windows Native AOT 与控件风险门槛，然后推进 P1-01/02 连接和 HTTP 客户端。
