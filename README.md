# InfluxdbManager

基于 .NET 10 LTS 和 AwAUI 的新版 InfluxDB 1.x 桌面管理工具，目标兼容 InfluxDB 1.12.x 及 MiniInflux，首期仅支持 **Windows x64 Native AOT**。

主工作台采用经典数据库管理器布局：无箭头顶部菜单、原创应用图标和上下文 SVG 图标工具栏、三类对象原生右键菜单、独立管理连接与编辑设置弹窗（主机/端口/SSL、完整 URL、Test/Ping）、左侧自动加载可收合活动连接对象、右上 InfluxQL 编辑器、右下结果集、可拖动分割线及底部状态栏。查询区只保留查询相关操作；数据库、保留策略、Series 管理、连续查询、历史回填、数据写入/LP、用户/权限（或 MiniInflux Token）、服务器诊断、服务器统计、运行查询各自通过顶部菜单、工具栏或对象树右键直达对应独立弹窗，不需要在管理弹窗内部来回切换；系统设置、关于与连接导入预览也使用独立弹窗，保持原查询工作台。弹窗统一标题栏 × 关闭，支持最大化/还原、边缘拖动缩放及正文滚动，不重复显示标题或关闭按钮。

目前已完成连接管理、多连接会话、分层元数据对象浏览、指定库测试和只读测量预览（最多 200 行）及多语句只读 InfluxQL 编辑器（语法着色/补全/快捷键/历史）、默认完整读取、按真正结果集分页（结果区可设每页 100–100000 条、跳页/跳行，虚拟列表连续滚动、查询耗时与按屏幕大小受限的可见窗口，包含显式有界快速预览）、跨批次选行、原值 CSV/JSON 流式导出、当前批排序及多种时间显示，以及数据库、保留策略、测量和明确测量全部 Series 的管理面板，以及库级/测量级 Series 虚拟列表与标签筛选删除、全库测量查找、同连接独立查询标签与数据库分支、多字段 CQ 定义管理、受支持 CQ 定义复用与历史聚合回填、用户/权限、MiniInflux 命名 Token、诊断、统计和运行查询终止、结构化点写入、Line Protocol 批量文件导入、新版连接导入导出和持久化设置。InfluxDB 1.12.3 和 MiniInflux v0.11.0 隔离实例已验证上述管理功能；仍非完整查询/管理工具。原功能逐项对照见 [FEATURE_PARITY](docs/FEATURE_PARITY.md)。

这是独立的新工程，[InfluxDBStudio](https://github.com/liu4113231988/InfluxDBStudio) 保持原样。[正式发行版本（Releases）](https://github.com/liu4113231988/InfluxdbManager/releases) 仅提供 Windows x64 Native AOT 单 EXE ZIP；已覆盖核心管理工作流，但不宣称所有旧版及服务端语法完全等价。

- [完整迁移计划与功能对应表](docs/MIGRATION_PLAN.md)
- [开发进度与验证记录](docs/PROGRESS.md)
- [架构及技术约束](docs/ARCHITECTURE.md)
- [首版候选验收与发布门槛](docs/FIRST_RELEASE_CHECKLIST.md)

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

CI 验证 Windows 原生构建、自检、实际启动/关闭、独立 GridProbe 和候选 ZIP。正式发行 ZIP 自 v1.0.2 起仅包含 InfluxdbManager.exe；适用的第三方许可作为同一 Release 的 THIRD-PARTY-NOTICES.zip 独立附件提供。CI 测试候选仍附第三方许可及 BUILD_INFO.txt（精确提交、版本、构建类型及 Actions 地址），每次 CI 从已验证候选生成并核验正式格式预览。README、开发文档与 [Windows 测试指南](docs/WINDOWS_TEST_GUIDE.md) 留在仓库，发布说明留在 Releases 页面；正式版请从 Releases 下载匹配的 SHA256SUMS.txt，候选包须使用本次构建的 SHA256SUMS.txt，不混用。仅明确以 Release v<版本> 提交且 Windows、GridProbe、发行包验证三个 job 都成功时发布对应标签及已核验 ZIP；普通推送不会发版。所有代码在默认主分支进行普通提交，每项功能必须同时更新迁移清单和验证记录。

## 真实数据库回归（Linux 隔离测试环境，非 Linux 发布）

构建 Release 后，传入已下载的官方 InfluxDB 1.12.3 Linux amd64 包及 MiniInflux v0.11.0 Linux x64 包：

```bash
bash tests/fixtures/influxdb-1.12.3.sh /path/to/influxdb-1.12.3_linux_amd64.tar.gz
bash tests/fixtures/miniinflux-0.11.0.sh /path/to/MiniInflux-v0.11.0-linux-x64.tar.gz
```

脚本校验固定 SHA256，使用新临时目录、动态回环端口和合成凭据，禁止针对现有生产实例运行破坏性测试。MiniInflux 请明确选择兼容后端；连接密码和命名 Token 使用 Windows 当前用户 DPAPI 加密保存；导出的连接归档不含密码、Token 或 HTTP 明文认证许可。支持范围及不支持的 RP/权限选项见功能对照表。

测量右键「按保留策略查询…」可在独立查询标签选择实际 RP、生成或直接执行最新数据查询。测量目录仍为库级（部分后端不能可靠按 RP 筛选元数据）；查询结果不混用默认 RP。
