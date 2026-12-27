# InfluxdbManager

InfluxdbManager 是基于 .NET 10 LTS 和 AwAUI 的时序数据库桌面管理工具，支持 InfluxDB 1.x（已验证 1.12.3）与 MiniInflux（已验证 0.11.0）。提供 Windows x64 Native AOT 单文件程序，无需安装 .NET 运行时。

## 下载与启动

从 [GitHub Releases](https://github.com/liu4113231988/InfluxdbManager/releases) 下载 Windows x64 ZIP，使用同发行页的 SHA256SUMS.txt 校验，解压并启动 `InfluxdbManager.exe`。程序包只包含 EXE，第三方许可另附于发行页。

## 主要功能

- **连接管理**：新增、编辑、复制、排序、删除连接；支持主机/端口/SSL 或完整 URL、Ping/连接测试、Basic 认证和 MiniInflux Token；连接凭据通过当前 Windows 用户 DPAPI 加密保存。支持不含凭据的连接归档导入导出。
- **工作台**：菜单、上下文工具栏、连接/数据库/Measurement 对象树、独立查询标签页、可拖动的编辑器和结果区分隔条；独立可缩放管理弹窗，支持浅色、深色和系统主题。
- **对象浏览**：数据库、保留策略、测量、字段、标签键/值、Series；支持全库测量查找、标签筛选、测量元数据虚拟目录和指定保留策略数据查询。
- **InfluxQL 编辑器**：语法高亮、智能补全、注释、格式化、查找替换、撤销重做及会话历史；执行当前、选中或全部只读语句。
- **查询结果**：支持多结果集、查询耗时、每页 1000–100000 条（默认 1000）、跳页/跳行、双向虚拟滚动、单元格复制、选行、当前加载区排序和时间格式切换；以有界磁盘缓存完整读取并支持 CSV/JSON 流式导出。
- **数据库管理**：创建/删除数据库，保留策略创建/修改/删除，测量删除，指定测量 Series 浏览及精确标签筛选删除。
- **连续查询与回填**：受支持的多字段聚合、显式源/目标保留策略、时间桶、CQ 创建/查看/删除与历史数据回填。
- **服务器运维**：InfluxDB 用户与库级权限、MiniInflux 命名 Token、服务器诊断/统计（属性或 JSON）、运行查询与终止。
- **数据写入**：结构化数据点写入、Line Protocol 文件批量导入，预览、目标确认、批次进度及异常反馈。
- **系统设置**：主题、时间列显示、查询和写入超时、导入批次；关于窗口展示版本与运行平台信息。

## 使用说明

1. 在连接管理中建立连接，按需选择数据库并测试连接。
2. 双击连接或从对象树选择数据库与测量。对象右键提供可用管理操作。
3. 编辑 InfluxQL，使用 Ctrl+Enter 执行当前/选中的语句，Ctrl+Shift+Enter 执行全部。结果支持拖动滚动条查看，列较多时可水平滚动。
4. 写入、删除、权限等变更通过对应管理入口执行。确认目标，生产操作前先备份并在临时库验证。

完整功能与能力边界见 [功能说明](docs/FEATURE_PARITY.md)，技术架构见 [ARCHITECTURE](docs/ARCHITECTURE.md)，实机验收见 [WINDOWS_TEST_GUIDE](docs/WINDOWS_TEST_GUIDE.md)。

## 构建与测试

需要 global.json 中固定的 .NET SDK。Windows Native AOT 发布需要 Visual Studio Build Tools（Desktop development with C++、MSVC x64、Windows SDK）。

```powershell
dotnet restore InfluxdbManager.slnx --locked-mode
dotnet build InfluxdbManager.slnx -c Release --no-restore
dotnet run --project tests/InfluxdbManager.SmokeTests -c Release --no-build
dotnet run --project src/InfluxdbManager.App -c Release --no-build -- --self-test
dotnet publish src/InfluxdbManager.App -p:PublishProfile=WindowsX64Aot
```

CI 验证 Windows 原生构建、应用自检、窗口启动及关闭、GridProbe 和发行包。真实数据库回归使用隔离实例，不针对生产数据库运行：

```bash
bash tests/fixtures/influxdb-1.12.3.sh /path/to/influxdb-1.12.3_linux_amd64.tar.gz
bash tests/fixtures/miniinflux-0.11.0.sh /path/to/MiniInflux-v0.11.0-linux-x64.tar.gz
```

SQL 编辑器执行只读 SELECT/SHOW；写入和管理通过明确目标的独立入口。后端支持范围、权限、兼容性及查询限制详见功能说明。
