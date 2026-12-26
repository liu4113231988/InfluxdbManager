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

## 2026-12-26 · 远程初始化及首轮 HTTP 核心（P0-03 / P1-02a）

- GitHub 空仓库已建立：[InfluxdbManager/main](https://github.com/liu4113231988/InfluxdbManager)，初始化提交 `1faf6b2aaa44cc704bfaef124eb77e8d7ad43194`，远端 tree 与本地初始化 tree 完全一致。使用默认主分支普通提交，未发布版本。
- 首次 Windows x64 CI [#51901186907](https://github.com/liu4113231988/InfluxdbManager/actions/runs/51901186907) 2026-12-26 全部成功：锁定 restore、Release build、managed smoke、win-x64 Native AOT publish、执行原生 EXE --self-test。P0-03 已完成。未验证真实桌面窗口和 DataGrid。
- 新增 `InfluxHttpClient`：连接专属可复用 HttpClient、严格默认 TLS、Basic 认证仅 HTTPS（明文 HTTP 须显式启用）、拒绝自动重定向、保留代理路径、Ping 版本/耗时、仅非限定库的 SHOW DATABASES、Unicode 和重复项处理、HTTP/JSON 错误分类和脱敏、2 MiB 元数据上限、整体超时和调用方取消。凭据未持久化。P1-02a 完成，P1-01/P1-02b 保持未完成。
- 验证：.NET 10 Release build 0 warning / 0 error；managed smoke 和应用 --self-test 通过。模拟覆盖 401/302、HTTP 200 内错误、格式异常、空列表、Unicode、超限、超时/取消、凭据脱敏、限定库阻止枚举。专用 IPv4 回环 TCP fixture 真实发起 HTTP Basic、反向代理路径、Ping、数据库查询及禁止重定向，未访问生产库。新增代码提交 `ffa5060bdc207f6d65278cf7f42c0ddc625617ad` 的 [Windows CI #51901519380](https://github.com/liu4113231988/InfluxdbManager/actions/runs/51901519380) 全部成功：锁定 restore、Release、managed smoke、win-x64 Native AOT 编译及原生 EXE 自检通过；日志中未出现 IL2026/IL3050。
- CI checkout/setup-dotnet 更新为 v5，修复 v4 Node.js 20 弃用提示；新版 Actions CI 通过，未出现此前 Node.js 20 弃用警告。未来不同时发布 Linux/macOS。
- 下一步：继续 P0-04/05（真实 Windows 与数据表格 AOT），并在 P1 完成受限数据库验证与连接管理 UI；真实 InfluxDB/MiniInflux 兼容性尚未验证。
