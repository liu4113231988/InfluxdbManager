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

## 2026-12-26 · 连接管理与真实 InfluxDB 验证（P1-01a / P1-02b1）

- AwAUI 主窗口由占位页面改为左侧连接清单、右侧编辑表单和数据库预览。支持新建/编辑/复制/上移下移/删除二次确认、URL 校验、Ping 版本与耗时、异步测试/取消、错误提示。切换/取消后迟到请求不得覆盖结果；数据库预览最多展示 200 项并注明总量，避免大列表卡住界面。
- 新配置采用 LocalApplicationData 独立版本化 JSON、1 MiB/500 条限制、名称去重、原子保存及修订号防止旧窗口覆盖；异常/损坏文件保留，不允许继续写。密码仅当前内存编辑会话，改变地址或用户名时清空，HTTP 认证必须显式允许，不持久化密码或明文认证许可。
- 指定数据库使用带独立 db 参数的只读 SHOW MEASUREMENTS LIMIT 1；不枚举其他数据库。无指定库时 SHOW DATABASES。连接测试仅证明对应元数据请求成功，不等同完整 CRUD 权限。
- Release build 0 warning/0 error，Core smoke 和应用 --self-test 通过。AwAUI UIRoot 实际挂载控件与输入/点击事件验证中文名称、密码遮盖、CRUD、复制清密、排序、删除确认、重新加载、改变地址清密、真实回环 Ping/SHOW DATABASES、切换后不保留旧结果。未创建 Windows OS 窗口或验证布局、IME/RDP。
- 从 [InfluxDB 1.12.3 官方发布](https://github.com/influxdata/influxdb/releases/tag/v1.12.3) 获取 Linux AMD64 测试包并核验 SHA256（5649b7d4b6c4ececd98d3438719300dbf9692c3139e201df1f32fe4b03466cd7）；独立临时目录、仅回环、启用认证，验证管理员列表、受限 reader 对 allowed_db 的真实测点元数据、forbidden_db 拒绝和错误密码拒绝。测试结束停止服务器，不访问真实生产数据。可在 Release 构建后用 `bash tests/fixtures/influxdb-1.12.3.sh <官方tar.gz>` 复现。Linux 仅测试数据库，不发布桌面 Linux 版本。
- Windows CI [#51905087684](https://github.com/liu4113231988/InfluxdbManager/actions/runs/51905087684)（代码提交 `2d9b850558fa5d7bcc93edf2835066c73b2c8131`）全部成功：锁定 restore、Release、Core smoke、managed AwAUI 控件事件 smoke、win-x64 Native AOT 编译与原生 EXE self-test 通过，日志无 IL2026/IL3050。P1-01a/P1-02b1 代码和上述测试通过，其余多会话、旧配置迁移/安全持久化、MiniInflux、DataGrid AOT 与 Windows 真机仍未完成。下一步为 P0-05 数据网格风险门槛、P1-01b/P2 元数据对象树及查询工作区。

## 2026-12-26 · 动态网格风险门槛和只读查询预览（P0-05a / P3-05a）

- 新增独立 `tests/InfluxdbManager.GridProbe`，仅此测试项目引用 AwAUI.Controls.DataGrid 0.3.24，正式 App 不引入存在可选反射路径的包。默认关闭自动列生成（不调用带 RequiresUnreferencedCode 的 setter），通过显式 ValueGetter 按索引取值。隔离 CI job 对应 Windows AOT 编译/运行，不屏蔽第三方警告。
- 实测云端合成字体 RenderPipeline（真实元素树、布局和绘制指令录制，不是 OS 窗口或 GPU 性能）20 列 10 万行：managed 首次挂载 42.5ms/跳到末尾 32.2ms/20 行 200 单元格，Linux x64 Native AOT 16.4ms/3.6ms/20 行 200 单元格。100 万行原始表存在上游逻辑高度上限，maxY=9,999,500，只能访问第 399,999 行（AOT、managed 一致，AOT 90.6ms 挂载，3.3ms 跳转，约 38.98 MB 额外托管内存，非完整数据的存储成本）。百万行最后一个有界 1000 行窗口可以访问真实逻辑第 1,000,000 行；禁止将全量直接绑定 DataGrid。结果仅为一次合成试验，并非旧 WinForms 与新应用的真实性能比较。
- 隔离 Linux Native AOT 探针执行成功（仅技术验证、不发布 Linux）：上游 DataGrid 报 IL2104 汇总裁剪警告，无 IL3050；不用自动列/字符串属性反射。此前源码审查确认该包 IsAotCompatible=false。正式 App 使用自身的有界只读网格，直到上游问题处置完成。Windows 隔离探针已展开警告并验证：8 条 IL2026 均来自上游 DataGrid 自动列、字符串属性绑定（取值/设值/解析/排序）及 AdoptProps 路径，无 IL3050；正式 App 不含 DataGrid，无 IL2026/IL3050。
- 新增 `QueryResultPage`：最多 1000 行、256 列、4 Mi UTF-16 字符，按位置保留重名列，数字原始 JSON 字面量（含 Int64 和指数）、NULL 与缺失区分、复制隔离、显示预览换行/长字符串不改原值。正式界面每次渲染 25 行×6 列，可切行组/列组、选择单元格、请求平台剪贴板复制原值。Windows 剪贴板实际写入及完整编辑器仍待真机；暂未支持通用查询、服务端流式、多 series。
- 查询预览工作区：连接界面进入，只读 SHOW MEASUREMENTS LIMIT 200 和固定转义测点 SELECT * ORDER BY time DESC LIMIT 200（GET、独立 db 参数，8 MiB 响应限制、固定作用域、拒绝跨库、异常脱敏、取消及迟到结果拦截）。无指定库时由用户填写目标库，指定库禁止切换其他库。不是任意 SQL 执行；不会写入数据库。服务器不返回列结构时明确为空，不伪造列。
- Release 构建 0 warning/0 error；AwAUI 实际组件输入/点击回环测试完成新查询面板、测点加载、30 行×7 列结果翻页、精确 Int64、选择与旧连接清理；真实 InfluxDB 1.12.3 fixture 管理员/受限 reader、测点列表及实际预览值、无权数据库和错误密码均通过。Windows [CI #51905995450](https://github.com/liu4113231988/InfluxdbManager/actions/runs/51905995450)（`59e63b8c231b5b8453227a7554295ac1e7834929`）两条 job 均成功。App 锁定恢复、构建、Core/实际 AwAUI 事件、自身 Win-x64 AOT EXE 自检均通过。独立 GridProbe Windows AOT：10 万行挂载 12.0ms、跳转 6.5ms、可见 20×10 单元格，100 万行挂载 66.2ms、跳转 3.8ms、只到 399,999 行；最后一个 1000 行窗口能访问逻辑第 100 万行。单次合成离屏试验，非真实 GUI 或生产数据性能。P0-05b 完成，P0-05c 仍待验收。
- 下一步：多连接共享会话及对象树分层加载、通用只读/显式变更查询和分批响应、多结果 series 与完整流式导出；编辑器交互、真实 Windows DPI/IME、MiniInflux 仍待验收。未发布正式版本。

## 2026-12-26 · 多连接会话与分层数据库对象（P1-01b1 / P1-02b2a / P2-02a）

- 新增显式打开/切换/关闭查询会话，最多 8 个，每个会话独立捕获连接配置与内存认证头、复用 HttpClient，密码仍不写入配置文件。会话切换保存当前数据库/测点、元数据、筛选、结果、行列窗口及选中单元格；作废并取消未完成请求，双重世代与会话身份判断阻止迟到响应覆盖。返回连接管理不关闭会话；修改保存的连接目标、删除连接或关闭程序时释放关联会话。新建会话清空编辑框的密码与明文 HTTP 许可，但已打开会话保持自身显式授权。
- 左侧分层对象浏览：当前会话数据库、选库保留策略、按库测点列表（LIMIT 200 OFFSET，支持上一页/下一页），选测点加载 Field Key/Type、Tag Key、Tag Value、Series；当前列表本地筛选，按需请求，选库/测点变更清除从属缓存，刷新不误清其他会话。数据库指定作用域由界面与 Core 双重约束，受限连接只显示指定库。RP 目前只读列表，测点是数据库级列表，查询预览仍使用默认 RP；并非 RP 专属测点树或完整对象树。
- Release 构建 0 warning / 0 error；真实 AwAUI 控件事件测试两个独立回环地址及不同 Basic 凭据，校验每次请求地址/库/认证头，切换恢复第一会话的 30×7 预览结果以及末端行列/选择，第二会话不同数据，取消迟到响应、关闭单个会话保留另一个、8 个会话上限、修改保存的地址与删除连接后释放旧会话；树筛选、RP/字段/标签/序列、标签值刷新通过。
- 官方 InfluxDB 1.12.3 临时隔离实例（同前 SHA256）实测数据库列表、受限 reader 的 RP、测点 LIMIT/OFFSET、字段类型 integer、标签键 site/值 alpha、Series key、真实预览数据及禁止跨库、无权库/错误密码全部通过。仅已有专用 fixture，未访问生产库。Windows [CI #51907559446](https://github.com/liu4113231988/InfluxdbManager/actions/runs/51907559446)（`962d925af1e202cf24481f9feffb23700d47518e`）两条 job 全部成功，正式 App 锁定恢复、Release、Core、managed UI、Windows x64 Native AOT EXE self-test 通过，无 IL2026/IL3050；隔离 DataGrid 探针继续保留预期 8 条上游 IL2026，实际原生验证通过。
- 下一步：完整流式查询、结果分批存储和查询编辑器；继续实现 RP 特定查询、多库可展开与分页搜索、迁移旧配置并安全保存凭据，MiniInflux/Windows 真机仍待验收。未发布正式版本。

## 2026-12-26 · 通用只读 InfluxQL 与分批多 Series（P3-01a / P3-04a / P3-05b）

- 每个查询会话新增多行 InfluxQL 输入、生成 SELECT、执行/取消、耗时与分批结果选择；切换保留 SQL 文本、批次及当前行列状态。单语句只读执行：限定库只允许不带库/RP 限定符的 SELECT；未限定连接可 SELECT / SHOW。使用 GET（服务器只读语义）+ 保守词法检查（引号/转义、常见正则位置及小数识别，拒绝 INTO、多语句、变更命令、注释、歧义字符、超长查询）；非完整 InfluxQL 语法解析，不宣称完整编辑器或任意语句可用。
- 核心 `ExecuteReadOnlyAsync` 使用 ResponseHeadersRead、chunked=true/chunk_size=200、8 KiB 网络读取、字符串/反斜线感知 JSON 对象边界，单 envelope ≤8 MiB、JSON 深度 ≤64；逐对象/Series/Tag/200 行 page 产出，保持重复列名、Int64、NULL/缺失。异常或最后 partial/截断明确失败，已产出批次可保留。全请求有限超时/取消，枚举结束或提前退出释放 HTTP 响应（不承诺服务器 KILL）。
- UI 首批先于 EOF 展示，分 Series/Tag/批次切换并复用原有 25×6 行列窗口。内存预览最多 16 批、64,000 单元格、2 Mi UTF-16 字符（先到为准，最多 3,200 行），超限立刻停止并明确标记“未读取完整结果”，不默默覆盖或丢弃已收集数据。完整结果磁盘分页、导出、多 statement、写操作仍待开发。
- Release build 0 warning/0 error，Core smoke 覆盖危险/跨库词法、分片 JSON、转义字符串、两个 Series/Tag、重复列/64 位整数、1000 连续 JSON 对象、超大 envelope、截断/partial、错误脱敏、预取消和中途取消/响应释放。实际 AwAUI 控件与双本地回环 HTTP 测试：非法 SQL 禁止发送、首批已显示时服务器仍未发送末批、两个 Series 可切换且标签保真、切换会话恢复 SQL 和批次、16 批上限提示。
- 真实 InfluxDB 1.12.3 专用 fixture（官方包校验 SHA256 同前）新增 stream_measurement 含两个 site 标签组共 450 个不同值；服务器真实 chunked GET 返回至少 4 批且 450 个值无重复/遗漏，受限库用户的跨库 SQL 客户端拒绝。已有 RP、分页与字段/Tag/Series 权限回归仍通过。
- Windows [CI #51908581184](https://github.com/liu4113231988/InfluxdbManager/actions/runs/51908581184)（`acc5122cce5d3666f73e65fac68f340efa98dc44`）两条 job 均成功，锁定 restore、Release、Core、managed UI、Win-x64 原生 AOT EXE 自检均通过；正式 App 无 IL2026/IL3050，独立 DataGrid 探针保持已归因的 8 条上游 IL2026、无 IL3050。下一步：完整流式 CSV/JSON 导出及磁盘分页、通用编辑器快捷键/格式化/补全、多语句与显式写入许可、可调超时和真实 Windows/ MiniInflux。未发布版本。

## 2026-12-26 · 完整结果磁盘分页/流式导出及原功能对照（P3-04b1 / P3-05c / P3-06a）

- 用户明确要求尽量实现原系统全部功能并优化、增强。补充 [FEATURE_PARITY](FEATURE_PARITY.md) 逐一核对旧源码 36 个抽象 API（WriteAsync 三重载）和界面功能，纠正已迁移项的旧状态，清楚列出未达到完整功能对齐的管理功能。每轮维护此表，旧功能不得被增强功能替代。
- 只读完整读取可选临时磁盘分页：两个 delete-on-close 文件（数据+16 字节固定长度索引）不保存与页数等量的内存索引；每结果 512 MiB / 10 万批、进程活动缓存 1 GiB，逐批有界序列化、随机访问指定批次。有界预览仍保留；完整缓存只有正常读到 EOF 并封存后才替换旧结果，取消/失败保留旧结果。会话切换保留缓存索引与批次，改查询/关闭释放缓存；Windows 临时缓存目录为当前用户 LocalApplicationData，结果未加密，文件句柄正常关闭自动清理。非正式磁盘存储，不用于跨启动恢复。
- 三种文件导出从完整缓存或明确重新执行当前只读 SQL：结构化 JSON（Series/Tags/列/行/缺失索引）；UTF-8 BOM 长表 CSV（schema 与 cell 记录，JSON 字面值保真、重名列和异构 Series）；同结构宽表 CSV（逐数据行，标准 CSV 引号/逗号/CRLF 转义，危险公式文本加前缀；不同列结构明确拒绝并保留旧文件，精确保真推荐 JSON/长表）。无缓存时不以预览冒充完整导出。保存使用 Windows 文件选择器，已有文件由原生覆盖提示后才允许，写入同目录临时文件，源失败/取消/目标变更不替换原文件；完整查询总时限暂 10 分钟，超时显式失败。
- Release build 0 warning/0 error；Core 回归验证百万行合成数据（5000 批）磁盘随机读取中间与最后一页，重复列/NULL/空串/缺失/Int64、UTF-8 中文和 CSV 引号/换行/公式、异构列拒绝宽表、取消/源中断/无授权覆盖保留原文件、成功覆盖及临时文件释放。实际 AwAUI 控件回环验证 20 批完整磁盘缓存（超出原 16 批预览）、跳至末页、切换恢复、取消第二次缓存保留原结果、缓存 JSON 不重查、修改 SQL 释放旧缓存后直接完整 CSV 重查。文件选择器注入测试，Windows 原生保存对话框真机未验证。
- 真实 InfluxDB 1.12.3 隔离 fixture：两 Tag 分组 450 行，多批缓存、末批读取、完整缓存 JSON/长表 CSV 与直接流式宽表 CSV 全部通过，JSON 值集合完全一致、宽表 451 行含表头。未操作用户生产数据。Windows [CI #51910161309](https://github.com/liu4113231988/InfluxdbManager/actions/runs/51910161309)（`650e76feb01e2c0152eae2ab1f58b7c64597bd9d`）两条 job 全绿；锁定 restore、Release、Core 百万行磁盘分页及原子导出、AwAUI managed 事件回归、win-x64 Native AOT EXE self-test 全部成功。正式 App 无 IL2026/IL3050；独立 DataGrid 探针保持预期的 8 条第三方 IL2026、无 IL3050。
- 下一步：补齐旧功能对照表（尤其数据库/RP/Measurement/Series/CQ/Backfill/Users/Privileges/Diagnostics/Stats/Running Queries 管理）、完整编辑器、超时与 KILL、真实 MiniInflux 和 Windows 真机。未发布版本。

## 2026-12-26 · 数据库、RP、测点与 Series 管理及 MiniInflux 兼容（P4-01 / P4-02a / P4-03 / P1-02b2c）

- 工作区新增独立数据库对象管理面板：创建/删除数据库、刷新有界完整库名列表（树只绘制最多 200 个匹配项，可筛选定位剩余库）、创建/修改/删除保留策略及设置默认项、删除选中测点或该测点全部 Series。默认查询编辑器仍为只读，禁止从任意 SQL 入口写入。
- 管理操作只通过工厂型单语句、明确库/对象、独立 POST form 参数发送；限定库不可创建/删除数据库或跨库，禁止无目标 DROP SERIES、歧义目标名及注入语法、非法或溢出的 duration 与副本数。RP 创建先读元数据校验现有库与重复策略，防止 MiniInflux 隐式建库。确认页显示连接、库、对象及完整 DDL；删除、ALTER 需再次输入完整目标名。切换库/会话/修改表单/取消会作废待确认命令，执行期间不允许切换连接或重复执行；HTTP 200 内部 error 也必须失败。不自动重试，传输失败/超时提示结果可能未知；成功后刷新元数据并清除旧查询结果/缓存。
- 新增明确 MiniInflux 后端选择及命名 Bearer Token 输入（只存认证方式，不保存秘密，沿用 HTTPS 默认、HTTP 明确许可）。实际发现 MiniInflux v0.11.0 对 RP 的 SHARD DURATION/replication 参数会忽略，CREATE RP 中 SHARD DURATION 还可能导致 DEFAULT 未应用。MiniInflux 预设禁用高级参数；其他连接请求高级参数前检查只读 RP 列结构，不能验证则拒绝，杜绝静默降级。InfluxDB 1.12.3 支持分片组时长设置，单机副本=1 实测；多节点副本能力未验收。用户 CRUD/按库授权与 MiniInflux 命名 token 权限模型不同，后续独立处理。
- 两个真实可重复隔离 fixture：官方 InfluxDB 1.12.3（SHA256 同前）、MiniInflux v0.11.0 原生 Linux x64 包（固定 SHA256，脚本 `tests/fixtures/miniinflux-0.11.0.sh`）。只使用动态 loopback 端口、全新临时数据目录、合成凭据和测试库。实际验证管理员创建/删除数据库、RP 创建/修改/设置默认/删除、缺失库创建 RP 拒绝、重复 RP 拒绝、跨 RP DROP SERIES、测点删除且其余数据完好、InfluxDB reader / MiniInflux read Token 拒绝 DDL，原有 sentinel 数据不变；两后端真实有界预览与 chunked query 保留纳秒时间戳及大于 2^53 的 Int64。此前 InfluxDB 多 Series 450 行/完整导出回归仍通过。
- 本地 Release/核心及实际 AwAUI 控件回环验证：目标名不匹配、切库作废确认、取消无请求、执行中阻止切换、HTTP 200 statement error、正确 Bearer 头且 token 不写配置、确认后 POST 和成功刷新。Windows [CI #51920264287](https://github.com/liu4113231988/InfluxdbManager/actions/runs/51920264287)（代码提交 `079f13e735525330a4c9162258755eb3580d77c9`）两条 job 均通过，锁定 restore、Release、Core、AwAUI managed 事件、Windows x64 Native AOT 自检通过；正式 App 日志无 IL2026/IL3050，独立 DataGrid 探针为已知 8 条上游 IL2026、无实际 IL3050。另验证 203 库名单筛选能定位前 200 项以外的库。真机 DPI/IME/菜单交互仍待验收。未发布正式版本。
- 下一步继续 P4-02b（精确 Series 条件、分页和浏览）及 P4-04（CQ 列表/创建/删除、Backfill），再推进权限、诊断/运行查询及完整编辑器；更新 FEATURE_PARITY、MIGRATION_PLAN、PROGRESS。

## 2026-12-26 · Series 条件管理、CQ 与历史聚合回填（P4-02b / P4-04a）

- 管理面板新增 Series/CQ/回填入口。Series 库级（只读）和指定测点支持 LIMIT/OFFSET 每页 200，指定测点可以填写两个字面 Tag 等号 AND 条件（Core 最多 8 个）。过滤结果显示匹配项，必须预览后才允许删除；删除确认明确整个过滤条件、跨 RP、非仅当前页，需输入完整测点名。Core 再核对实际 Tag Key 和至少一项匹配，拒绝空条件、歧义字符、重复键、非标签条件和跨库/无目标命令。服务器目录实时变化，不承诺快照；复杂转义和严格单 Series 完整 key 匹配保留后续。
- CQ：非限定连接服务端读取 SHOW CONTINUOUS QUERIES，分别解析 InfluxDB 每库 series 与 MiniInflux database 列，只显示选择库；搜索、有界列表、显示及复制服务器定义。类型化 CREATE/DROP CQ，明确同库源/目标 RP、测点、Field、输出名、时间桶、聚合和可选 RESAMPLE EVERY/FOR，保留所有 Tags；禁止同 RP 同测点回写循环，前置策略存在/数据库/CQ 重名检查。持续写入或删除调度均明确确认，不把任意 SQL 放开。限定连接不枚举跨库 CQ。
- Backfill：复用安全聚合定义，严格 UTC 整桶半开时间窗（开始含、结束不含；历史范围 ≤31 天、≤10000 桶），只读聚合样本预览最多 10 Series × 20 行，修改目标/条件立即作废预览；显示具体 INTO 命令并完整目标名确认。写入可能覆盖目标相同时间/Tag/Field；服务端返回 written 时显示实际计数。请求最多等待 10 分钟，传输失败/超时不能推断未写入且不重试。非事务性批量写入。仅通用单 Field 聚合路径，任意旧 CQ 定义复用、多字段、偏移/时区等待补。
- 实际隔离 InfluxDB 1.12.3 / MiniInflux v0.11.0：205 Series 分页（含库级列表）、两标签 AND 筛选预览及跨 RP DROP 验证，仅匹配 Series 删除、其他保留；两后端 reader/Token DDL 和回填拒绝、sentinel 不变。CQ 真实创建/读取/重复名拒绝、1 秒 MEAN 连续查询由服务器调度生成值 17、删除后目录不再列出。真实回填两个 Tag 分组，预览只读，目标 written=2，实际值 3/8，截止时间点的数据不进入结果。仍保留原始 450 行流式查询、磁盘缓存、导出、纳秒/Int64 和库/RP 管理的回归。未操作生产数据。
- 本地 Release 0 warning/0 error，Core 非法条件/时间窗/重名及类型化 SQL 回归；AwAUI 实际组件回环：库级浏览禁止删除、条件变化旧预览失效、错误确认无 POST、跨库 CQ 不展示、取消 CQ 不创建、回填改目标作废预览、再次预览确认后 POST 精确目标及显示 written。Windows [CI #51924927240](https://github.com/liu4113231988/InfluxdbManager/actions/runs/51924927240)（代码提交 `5e1894ab2b28c59a3b47f4fd57a5ecf07f78ecb9`）两条 job 全部成功，锁定 restore、Release、Core、实际 AwAUI managed 事件及 Windows x64 Native AOT EXE 自检通过。正式 App 无 IL2026/IL3050；独立 DataGrid 探针仍为预期的 8 条上游 IL2026、无实际 IL3050。尚未进行真实 Windows 桌面布局/剪贴板验收，未发布版本。
- 下一步优先用户与权限管理（InfluxDB runtime user/grant 与 MiniInflux token 区分能力）、诊断/统计/运行查询及 KILL，然后继续旧配置导入、编辑器和复杂查询增强。同步维护功能对照、迁移计划与验证记录。

## 2026-12-26 · 用户、权限、Token 与服务器运维（P4-05 / P4-06）

- 新增服务器运维面板，明确 InfluxDB 与 MiniInflux 后端选择。InfluxDB 用户列表/创建/删除/改密、管理员授予撤销、数据库 READ/WRITE/ALL 授权撤销及当前权限查询；MiniInflux v0.11.0 使用原生命名 Token（read/write/all）创建、列表、撤销，不伪造运行时用户、改密、按库授权。限定库连接禁止服务器全局管理/枚举，服务端鉴权为准。
- 权限变更按类型生成明确 POST 命令而非任意 SQL；预检用户/目标库、同名/存在性，删除/撤销保护当前用户和最后管理员、当前使用的 Token。所有写操作显示连接、动作、目标，并需输入完整目标名或查询 ID；密码两次 masked 输入、SQL 中转义，仅实际发送时使用，不写入配置或命令描述/错误。Token 创建仅当次返回，默认隐藏、可揭示/复制/清除，切换会话清除状态；不承诺安全擦除内存/剪贴板。操作期间不允许切换、失败/超时可能结果未知，不自动重试。
- 诊断与统计：规范化 InfluxDB 无名/空诊断分组和两后端统计结构，保留 tags 与高精度值；疑似密码、secret、token、授权信息等隐藏，结果批次/行/列分页，并支持按模块缩小统计范围。运行查询显示 qid、库、主机、运行时长、状态与脱敏文本，可筛选；KILL 同客户端、30 秒快照，发送前再次 SHOW QUERIES 对比 ID、查询指纹、数据库、主机和时长，ID 重用/身份变化或查询消失拒绝。不是服务端原子 compare-and-kill，外部并发仍需注意。
- 真实 InfluxDB 1.12.3：用户创建/Unicode 转义密码（含引号和反斜杠）、旧密码失效/新密码登录、READ/WRITE/ALL 授权撤销、全局管理员升降权、reader 拒绝、当前管理员保护；诊断 16 个分组（含合法空 cq）、统计 24 个分组（随当前临时库而变）、runtime 模块，实际流式查询 KILL 后消失。MiniInflux v0.11.0：明确拒绝原生用户管理，read/write/all Token 创建/使用/列表/撤销、读写边界、撤销后失效、当前 Token 自撤销被阻止；诊断/统计、runtime/测点模块与真实流式查询终止。两个 fixture 使用本地回环、临时目录/库与合成凭据。原库/RP/Series/CQ/Backfill、读查询和精度等完整旧回归仍通过。
- Release 构建 0 warning/0 error。Core 回归密码不进入描述与错误、已确认目标 SQL、限定库拒绝、同 ID 不同查询与跨会话拒绝 KILL、诊断/查询敏感文本隐藏与时间解析；实际 AwAUI 组件验证密码不匹配阻止 POST、取消密码操作不保留输入、按库权限显示、运行查询 ID 重用拒绝且新快照可确认发送、MiniInflux 不显示用户管理、Token 默认隐藏/主动展示/清除/撤销。Windows [CI #51927162286](https://github.com/liu4113231988/InfluxdbManager/actions/runs/51927162286)（代码提交 `4fc369b6d61696d4a3912a686d2031e0a3826149`）两条 job 全部成功：锁定恢复、Release、Core、AwAUI managed 事件、Windows x64 Native AOT EXE 自检通过。正式 App 无 IL2026/IL3050；独立 DataGrid 探针仍为预期 8 条上游 IL2026、无实际 IL3050。真机布局/原生剪贴板验收、任意名称转义等仍待完善，未发布版本。
- 下一步 P4-07 点写入与 Line Protocol 批量导入、P4-08 设置/主题/关于及旧连接配置安全导入；继续完善 SQL 编辑器、结果选择复制与更多复杂场景。

## 2026-12-26 · 新版配置导入导出、设置、点写入及首版候选（P1-03 / P4-07a / P4-08a）

- 用户明确取消旧 InfluxDBStudio 配置迁移。新版连接单独导出 format=InfluxdbManager.connections.v1 的 JSON，不包含密码、Token 或 HTTP 明文认证许可；新文件不覆盖原文件。导入严格检查版本、合法字段、1 MiB/500 连接上限，先预览再合并、重复跳过/同名不同配置重命名、重复导入幂等，不改变已有连接 ID；修订号拒绝其他进程覆盖。异常不替换原配置。
- 系统设置：System/Light/Dark、普通查询及元数据超时 5–120 秒（新会话生效）、完整查询/导出 1–30 分钟、每组结果 10–100 行、写入每批 1–5000 点及请求 5–120 秒、恢复默认/关于；本地独立版本化原子文件、修订号及损坏保护。密码/Token 依旧仅当前会话，旧版本不迁移。
- 明确目标库/RP 的结构化单点输入（Int64/浮点/布尔/字符串、Tag、epoch）及 UTF-8 Line Protocol 粘贴/文件导入，严格词法验证全部行再准备临时磁盘固定快照（256 MiB/200 万点，每行 64 Ki 字符），可取消验证；明确预览前 5 行及总点/字节数，需输入完整库/RP 确认。POST 前检查 RP 实际存在，不能通过写入隐式建库；每批最多配置点数或 4 MiB，只有 HTTP 204 算已确认，失败批次状态未知/可能部分成功，其余未发送，取消停止后续批次，无自动重试。相同时间/Tag/Field 可覆盖、无时间戳由服务器赋值；计数不是新增唯一数据行数。
- 真实测试发现 MiniInflux v0.11.0 的 UnescapeString/UnescapeKey 会错误丢失字面反斜杠，现显式 MiniInflux 预览拒绝，客户端也在 POST 前结合 RP 元数据保护错误后端预设，不重写原始数据、不默默降级；InfluxDB 正常保真。两后端已验证 UTF-8 BOM/CRLF、批量上传、Unicode/转义逗号/引号、Int64 >2^53、ns 原始时间与 us、缺失 RP/读权限拒绝。原有全部双后端真实回归仍通过。
- Release 0 warning/0 error；Core 验证非法 LP 零写入、源文件变化不能更改固定快照、2 批模拟部分失败计数、归档只读合并/重复导入/不覆盖、设置修订冲突。实际 AwAUI 控件验证新版导出/导入预览、主题和批次数持久、自动确认点写入与错误目标阻断、固定文件第二批失败后停止。官方 nuget.org 当前的 App 直接/传递依赖漏洞扫描无已知漏洞。
- 新增首版发布候选验收清单和自动化 Windows 原生桌面启动/关闭、AOT 警告门禁及候选 ZIP/SHA256（仅 CI artifact，不建 Release/Tag）；Windows [CI #51928977484](https://github.com/liu4113231988/InfluxdbManager/actions/runs/51928977484)（代码提交 `057b94a067cfcde88d1c1992e7d89708c28c1508`）两条 job 全绿，App 无 IL2026/IL3050，独立 GridProbe 上游 8 条 IL2026，0 IL3050；实际 Native AOT EXE 自检、Windows 主窗口出现/响应/正常关闭通过。已下载并独立验证 [候选 artifact](https://github.com/liu4113231988/InfluxdbManager/actions/runs/51928977484/artifacts/17904207896)：外层 SHA 与 GitHub digest 一致，内层 ZIP 19,468,445 字节 SHA256 `71a4518ed5e505cce31b90ca3888e3785c4bb9aded8ad888b1390ea5aa7e071e` 与清单一致，ZIP 完整；PE x64 EXE 16,717,824 字节，直接导入 Windows 系统 DLL，没有 hostfxr/coreclr；包含 .NET、AwAUI、旧项目授权声明与验收清单、调试符号。未在独立无 .NET 环境执行。建议功能预览版，不等同正式稳定版；真实 Windows 客户桌面 DPI/IME/文件对话框/剪贴板、无 .NET 运行时环境、许可和完整性能验收仍需完成。具体见 FIRST_RELEASE_CHECKLIST。

## 2026-12-26 · 真机候选前 SQL 编辑器与结果增强（P3-01b1 / P3-02 / P3-03 / P3-04 / P3-05d）

- 原生多行 TextArea.HighlightSpans 进行真正内联着色，关键词/字符串/正则/注释/数字，缓存同文本高亮、有界 64 Ki 文档。支持 Ctrl+Enter 当前/所选、Ctrl+Shift+Enter 全篇、Ctrl+Space 补全、Ctrl+/ 注释/取消、Ctrl+Shift+F 安全格式化、Ctrl+F/F3 搜索与替换、Ctrl+Z/Y、行列状态、本会话 30 条有界进内存历史，不写用户 SQL 到配置/磁盘；IMЕ 组合期间不处理快捷键。上下文候选仅当前库测点、匹配测点的 Field/Tag、所选 Tag 值及关键词/函数，未缓存元数据显式按需读取且丢弃迟到响应；复杂语法、同步滚动行号栏、持久化历史后续。
- 文档最多 16 条只读语句，每条 ≤8192 字符。统一外部空白，词法确认注释后移除、保留字符串/正则及分隔语义；全部先验证再单条 GET 依次执行（不依赖 MiniInflux 多语句解析），声明级编号贯穿预览/缓存/导出，全批次共用超时；失败时不冒充完整结果。防御 MiniInflux 0.11 对引号不敏感的 INTO 解析及限定库转义标识符歧义，拒绝有风险的 SQL；真正写操作仍只走独立管理/写入页面。
- 结果行号选择、本批全选/清除、跨批次/会话保持选择（新查询清除）、原始 JSON/CSV 剪贴板及文件导出，选中上限 10000 行，剪贴板超限转为文件；异构结构推荐 JSON/长表 CSV。当前批点击表头稳定排序（精确比较 JSON 数字包括 >2^53 的相邻值），不改变存储行身份或导出顺序；列宽按字段名估算，长值只读查看；Time 列原始/UTC/本地/Epoch ns/ms 显示含纳秒，原始复制、查询与导出不受改变。
- 实际 AwAUI 控件事件回归：内联高亮、真实 Ctrl 快捷键、格式化、注释/取消、撤销重做、补全插入、选中执行及文档两语句、跨批次所选 JSON 导出且未重查、时间戳原始导出与 ns 显示、历史恢复、搜索替换清除旧选择。Core 验证歧义语法拒绝/无部分执行、字符串/正则保真、当前语句、过期元数据提示不泄漏、精确数值排序、负 epoch、跨批次选中行原始 JSON/缺失位置。
- 两独立真实后端 InfluxDB 1.12.3 / MiniInflux v0.11.0 原完整回归通过，新增 450 个实际不同值（两 Tag 分组）、第二只读语句/注释归一、451 行完整磁盘/JSON/长表 CSV、跨磁盘批次选择导出；完成 MiniInflux 完整结果导出实库回归。真实 Windows DPI/IME、原生剪贴板、原生文件选择器、无 .NET 的物理环境仍由用户验收。Windows [CI #51931397540](https://github.com/liu4113231988/InfluxdbManager/actions/runs/51931397540)（e716bd1）两条 job 通过；正式 App 无 IL2026/IL3050，实际 Native AOT 自检与托管 Windows 窗口启动/关闭通过。已下载独立核验 [候选 artifact](https://github.com/liu4113231988/InfluxdbManager/actions/runs/51931397540/artifacts/17905562379)，内层 ZIP 7,597,508 字节，SHA256 `c263369375cf724f8706affb03de49730f90806a9262b8b8aa1f5083d3dc5b30`，无 PDB，作为历史候选，不再推荐旧布局。
- 新候选包从原生应用发布目录复制到单独 staging，发行候选剔除调试 PDB（保留第三方许可证与 .NET notice、验收清单和 SHA256），仍不发布 GitHub Release/Tag。

## 2026-12-26 · 传统数据库管理器工作台布局重构（P2-01a / P3-05e）

- 根据 Windows 真机反馈，取消全页面表单堆叠/整体滚动。真正的文件、编辑、查询、数据库、工具、帮助下拉菜单，连接导入/导出、设置、管理和执行归类；常用操作保留紧凑工具栏，非必要动作折叠进菜单。已有危险确认、限定库、安全查询、取消和会话状态不变。
- 左侧固定工作区为已保存连接及活动连接层级导航，同一活动会话下数据库→RP/测点→Field/Series/Tag/值；活动连接、选库、选测点支持点击展开收起，保留各自状态，按需加载/筛选/刷新。其他会话单独激活，不混用元数据；尚不等同全库多分支同时加载或无界虚拟树。
- 右上 InfluxQL 原生编辑器随可用高度伸展，右下结果集及分页/导出/选中/时间显示独立区域。左右/上下使用 AwAUI GridSplitter 受控比例，默认左侧 22%、右侧上方 43%，支持拖拽调整；窄窗工具栏换行，窗口建议最小 920×660 DIP。独立状态栏显示执行状态，结果网格正常字重、交替行、明确选择、紧凑表头；列宽结合标题与当前批有限样本，时间列至少 256 DIP，避免长标题/时间默认截断，不改变原始值。
- 本地 Release 0 warning/0 error；全部原有 AwAUI 回归及新 `VerifyWorkbenchLayout` 通过：真实组件树、实际软件布局、1280×800 / 920×660 / 1600×900、明暗主题、两原生分隔条实际指针拖动、连接/库/测点分支收合、真实菜单路由及结果/编辑器状态不丢。另用 AwAUI 软件渲染 + Noto CJK 字体 + 本地合成 HTTP 25 行数据，人工查看浅色/深色正常布局及窄窗截图；不是用户 Windows 真机或生产库性能实测。
- 上次功能候选已验证，本轮新工作台 [CI #51933149543](https://github.com/liu4113231988/InfluxdbManager/actions/runs/51933149543)（35ee7d0）两条 job 全部通过：锁定恢复、Release、Core、实际 AwAUI 工作台控件/布局/拖拽、自有 App Native AOT 无 IL2026/IL3050、原生 EXE 自检及托管 Windows 窗口启动/正常关闭。已下载独立验证 [新版候选 artifact](https://github.com/liu4113231988/InfluxdbManager/actions/runs/51933149543/artifacts/17905973249)；内层 ZIP 7,713,711 字节，SHA256 `a60b60f046ced8b3bcce4eed02af0d9420f5cb884c20f301e49f13a95e8025d4`，PE x64 EXE 17,420,288 字节，包含实际测试指南与许可声明，无 PDB；真机验证前不发布正式版本。仍待独立多查询标签、对象右键、复杂大目录与完整 RP 级树、同机性能和 Windows DPI/IME 实际反馈。

## 2026-12-26 · 对照旧 InfluxDBStudio 实际截图优化连接工作流（P1-01c / P2-01c）

- 主窗口初始不再展示连接设置表单。文件/连接/编辑/查询/数据库/设置/帮助菜单与紧凑矢量图标工具栏；独立连接管理模态列表，名称/地址/库三列，支持新建、编辑、复制、删除确认、排序、双击/按钮连接及新版归档导入导出；关闭返回此前会话，未保存修改和密码/Token 不持久化。
- 连接设置模态窗口使用对齐的主机和端口字段、SSL（HTTPS）选项及完整 URL（兼容 IPv6、反向代理路径），保留限定库、用户名、密码/Token、MiniInflux、显式 HTTP 认证授权。端口 1–65535、非法主机/URL 保存失败；切换地址/用户/认证方式清除可能过期的秘密；测试和 Ping 独立，Ping 不发送认证数据，仅检查服务可达性。
- 连接创建后按当前实际目标自动发起只读元数据加载：非限定库列数据库、限定库直接加载测点，不枚举其他库。普通查询工作台选择数据库时加载该库测点；管理面板选库仍不隐式加载测点。请求有界并可取消，权限失败明确显示，不执行写入。左侧仅展示已打开连接，不重复显示保存的配置；数据库、测点层级图标与精简刷新/有需要才出现的测点分页，更接近旧版树，保留 RP/Field/Tag/Series 明确加载入口。上下/左右独立分隔、SQL 与结果集保留。
- 本地 Release 0 warning/0 error；全套 UI/核心回归以及新增连接弹窗专项测试通过：主机/端口/IPv6/SSL、反向代理路径防丢失、非法端口拒绝、取消不保存、密码遮蔽、Ping 无 Authorization 及 Test 有正确授权并获取元数据；两个真实布局尺寸 1280×800/920×660 的弹窗可见范围、菜单去回及原有分隔条/选择/查询结果/导出回归。实际 AwAUI 软件渲染用合成 HTTP 数据核查浅/深色连接列表、编辑及查询工作台；非用户现场环境。
- 本轮 [Windows CI #51945210516](https://github.com/liu4113231988/InfluxdbManager/actions/runs/51945210516)（02414ce）两条 job 全部通过，正式 App 无 IL2026/IL3050；实际 Native AOT EXE 自检和托管 Windows 主窗口启动/响应/关闭通过。已下载独立核验 [新版候选 artifact](https://github.com/liu4113231988/InfluxdbManager/actions/runs/51945210516/artifacts/17911321562)，内层 ZIP 7,752,226 字节，SHA256 `bcd8f5573690aedf0a64daed1b2b125e1aa4622d88403bebe78d2b3ac06ebb0a`，x64 PE EXE 17,523,712 字节，包含许可证及测试清单、无 PDB；实际 Windows DPI/IME、网络、剪贴板和长期运行继续由用户验收。暂不发布正式 Release。

## 2026-12-26 · 对照旧版三类对象右键菜单与工具栏（P2-04a / P2-01d）

- 使用 AwAUI 原生 ContextMenu / MenuItem（实际鼠标右键及 Shift+F10、Esc 验证），连接、数据库、Measurement 分级菜单。左侧树仅对象与加载状态；原 RP、刷新测点、Field/Tag/Series 操作移至相应节点右键；测点分页也归入数据库菜单。右键打开只改变对象高亮/工具栏上下文，不自动切换查询库、覆盖 SQL、读取或执行变更。
- 连接菜单：刷新、创建库、按库保留策略、InfluxDB 用户/MiniInflux Token、运行查询、统计、诊断、断开；数据库菜单：刷新/分页、新建查询、RP、CQ、回填、LP 写入、删除库；测点菜单：新建查询、Tag Key/Value、Field Key、Series、删除测点/该测点全部 Series。CQ/回填直接进入对应现有管理界面；回填仍须填参数、只读预览及确认。新建查询复用当前会话编辑器（旧文本可撤销），还不是独立多标签。
- 元数据查看使用右下独立只读结果视图、有限列/行分页、标签键下拉、刷新、返回原查询结果及复制原始单元格，查询缓存与原始数据不混用。刷新/切换仍使用原异步有界和代次保护；删除只准备现有 SQL/连接/对象确认，不自动写入；按用户反馈改为独立二次模态弹窗，显示完整连接、库、对象、命令及风险，明确点击确认后仍经过已有服务端预检。数据库/RP/测点/Series/CQ、用户、Token 撤销、本地连接统一弹窗；不再要求输入删除对象名。ALTER、回填、创建 CQ、权限变更及终止查询等原高风险确认不放宽。限定库禁用全局用户/库创建删除/CQ；上下文实际已加载对象及连接再次校验。断开非活动连接不切换或丢弃当前工作台。
- 顶栏为固定分组的 SVG 图标按钮，悬停说明和辅助名称，依所选节点启用，不适用灰显；危险操作仅在右键与现有管理确认。对象高亮与查询目标独立，当前工具栏执行在对象与编辑器目标不一致时禁用；原编辑器执行仍明确对应其自身库。旧查询执行、配置、管理菜单继续可用。
- 本地 Release 0 warning/0 error；原全部 UI/核心回归及真实组件三层右键、鼠标/键盘、删除准备、限定库禁用、非活动连接断开、跨连接状态、服务器直接菜单路由、独立元数据查看及返回结果、正常/窄窗口分隔和工具栏验证。另以实际 AwAUI 软件渲染及合成 HTTP 数据查看三种原生菜单和元数据结果。新增删除弹窗专项回归：本地配置二次确认、数据库/测点/Series/用户/Token 的确认目标显示、取消不发请求、过滤 Series 与 Token 撤销确认后实际回环命令、非删除高风险输入保留。实际浅/深色弹窗实绘，无名称输入框。[Windows CI #51948658954](https://github.com/liu4113231988/InfluxdbManager/actions/runs/51948658954)（c7a1e93）两条 job 全部通过，正式 App 无 IL2026/IL3050；Windows Native AOT EXE 自检及托管 Windows 真实主窗口启动/响应/关闭通过。已下载独立核验 [新版候选 artifact](https://github.com/liu4113231988/InfluxdbManager/actions/runs/51948658954/artifacts/17912985094)，内层 ZIP 7,799,631 字节，SHA256 `05dbed52a9bd0e96bc4f3922f04651054f03f2557cb151bae6fdd92001797a35`，x64 PE EXE 17,641,472 字节，包含许可/测试清单、无 PDB。用户真机仍需验收，未正式发布。


### 2026-12-26 用户实测反馈：菜单对齐、连接认证持久化

- 主菜单下拉项统一左对齐内容容器，保留快捷键、可用状态和原生菜单交互；新增实际 Headless UIHost 布局回归。
- 连接配置 v2 兼容读取 v1。保存使用 Windows DPAPI CurrentUser 加密密码/Token，原子写入配置；HTTP 认证仅保留用户对该身份和服务地址的明确许可；归档不含密钥或许可，复制不复制密钥，更换地址/用户名/认证方式清除旧输入。编辑遮蔽，取消恢复旧密码；无法解密需重新输入，不静默覆盖。密码变化关闭旧会话；重启回归使用合成凭据与回环 HTTP。
- Windows 真机/真实库待用户复测；不正式发版。云端 .NET 10 锁定 restore、Release（0 warning / 0 error）、Core 全量 smoke、应用 --self-test 已通过：七组真实下拉菜单文字位置对齐、保存/取消/更新密码、重启后新密码直接认证、Token/身份绑定/旧 v1 兼容及无密钥导出。非 Windows 使用测试专用 AES-GCM 凭据 fixture，实际 Windows DPAPI 及 Native AOT 已由 [CI #51951003565](https://github.com/liu4113231988/InfluxdbManager/actions/runs/51951003565) 的 windows-x64 job 完整通过；独立 grid-probe job 因新依赖传递 lockfile 未更新报 NU1004，下一轮已重新生成该项目锁文件。


### 2026-12-26 用户实测反馈：Measurement 术语及 20000 行结果展示

- 查询上下文使用 Measurement，其他菜单、树、状态、管理及补全统一使用“测量”，不将 measurement 误称为单个测点。
- 普通执行、全部执行和 Ctrl+Enter/Ctrl+Shift+Enter 默认完整流式读取到临时磁盘缓存，显式快速预览仍有上限。以语句编号、Measurement、完整无序 Tag 集合、有序列名（重复列别名按位置保留）为逻辑结果集，传输分块不再各自生成标签；最多 10 万页 / 512 MiB 单结果 / 1 GiB 进程缓存，身份元数据另限 16 Mi 字符。显示结果集总行数，按逻辑组页码跳转、行号连续，跨页行窗口导航不重复查询；缓存导出保持全量原值，选中行按内部物理页及行定位。超限、失败或取消保留旧完整缓存，不宣称部分结果完整。
- .NET 10 Release 应用构建、Core+UI --self-test 通过，回环服务正常执行 LIMIT 20000，实际读取 100 个 200 行分块，仅呈现 1 个逻辑结果集；第 100 页包含全局第 19801–20000 行，跨页前后翻阅不重查 SQL；多语句/不同 Tag/不同列序身份隔离和跨页选择导出仍通过。锁定 restore（包括独立 GridProbe）与 Release solution 构建 0 warning/0 error，Core smoke、应用 --self-test、独立 GridProbe 百万行有界分页均通过。[Windows CI #51951719183](https://github.com/liu4113231988/InfluxdbManager/actions/runs/51951719183) 对代码 336c32c 两条 job 全通过，实际 Windows DPAPI、managed 和 Native AOT 自检（含 20000 行）、主窗口启动/响应/关闭及独立 GridProbe 全通过；正式 App 无 IL2026/IL3050。已独立下载 [新候选](https://github.com/liu4113231988/InfluxdbManager/actions/runs/51951719183/artifacts/17913228287) 核对外层 SHA256、内层 ZIP 校验及 CRC，内层 7,843,097 B、SHA256 `9fa94a62dc871f4d1b524c3964a0c8b1a1843411e417c17d10a8729dd1022ad8`，AMD64 PE 17,737,728 B，含许可与测试指引、无 PDB。用户真机和实际数据库性能验收待补，未正式发布。

### 2026-12-26 用户反馈：应用图标、精简界面及十万行逻辑分页

- 原创数据库 + 时序波形图标，SVG 源、16/24/32/48/64/128/256 ICO 与 256px PNG；EXE ApplicationIcon 和 AwAUI WindowOptions.Icon 共用设计，嵌入资源，无额外运行时依赖。
- 主菜单仅隐藏顶层下拉箭头，右键及普通下拉菜单功能保留；清理对象树“右键操作”、重复提示、连接列表/编辑器冗余文案，保留真实状态、错误、认证安全与数据风险说明。
- 设置移除“查询结果每组行数”，旧 v1 配置字段兼容读取但不再控制界面。每页记录数改至查询结果区，默认 200，可选 100–100000。逻辑页独立于 200 行 HTTP 传输块；二分查询实际组内偏移，跳页或直接跳行只读相应磁盘缓存。UI 始终最多 25 行×6 列，按需读取；本页全选按逻辑范围且 10000 行上限，排序限定已加载块和逻辑页交集，不越界。保留跨页选择、完整导出、分页连续编号、失败保留原缓存及不重查。
- 云电脑合成回环 SELECT LIMIT 100000，3 列、500 个传输分块，实际 HeadlessPlatform/SoftwareRenderBackend UIHost（含渲染帧）：两次完整读取约 595.7 / 664.3 ms，10 次随机跳行中位 56.7 / 37.0 ms、最大 107.6 / 53.3 ms，GC 后托管内存增量约 1.19 / 1.15 MB，磁盘缓存约 5.35 MB；始终最多 25 可见行、仅 1 次 SQL。用户真实库宽列/长值、数据库执行、网络、磁盘、Windows DPI/硬件等可能影响速度；不承诺十万行所有场景无卡顿。最窄 920×660 布局通过。Release 构建 0 warning / 0 error 与全量 App --self-test 通过；锁定 restore（含独立 GridProbe）、Release solution 0 warning/0 error、Core smoke、App --self-test、独立 GridProbe 百万行有界页回归均已通过；[Windows CI #51960214953](https://github.com/liu4113231988/InfluxdbManager/actions/runs/51960214953) 的代码 812bdf9 两条 job 全通过；独立下载 artifact 核对 SHA256 和 PE 资源，AMD64 EXE 含 7 个 RT_ICON（16 至 256）和 RT_GROUP_ICON。未交付该中间包，下一轮合并虚拟列表、耗时与焦点修复后交用户。

### 2026-12-26 用户追加：查询耗时、真正虚拟列表、柔和文本框焦点

- 查询结果标题旁显示完整查询耗时（从发起到获取/缓存结果可用），绑定该结果/会话；滚动、翻页、切回连接保留，取消/失败的完整读取不覆盖旧缓存的耗时。
- 原真实滚动仅局限当前行窗口，现采用整个逻辑页虚拟垂直滚动范围、固定列头、真实 AwAUI ScrollController 与按需读磁盘相邻分块。普通屏幕保持最多 25 行 × 6 列；随大屏视口微量扩展，硬限 128 行，解码相邻块限制 8 Mi 字符/15 万单元（单块受 Core 原上限），连续滚轮、原生滚动条定位、快速拖动合并最后目标、跨块选择及原始值复制均不重查 SQL。完整页仍可选 100000 条，不创建 100000 行 UI 控件。
- 输入框去掉 Fluent 2px 高亮蓝色外轮廓，使用主题中性底边聚焦；浅色和深色的真实聚焦回归检查，无效输入保留错误色，按钮/菜单等键盘焦点保持。
- 合成回环 100000 行、3 列、500 HTTP 块：实际 SoftwareRenderBackend UIHost，真实滚轮事件和 ScrollController 拖到末尾、快速连续目标、跨 200 行边界同时显示正确行，表头固定，窄窗保持结果区。最近两次：虚拟滚动范围约 2,799,800 px，跨块 42.4 / 39.5 ms、末尾 41.2 / 39.1 ms，完整读取至界面 508.3 / 535.1 ms（标题显示 451 / 483 ms），10 次随机行跳转中位 45.0 / 48.2 ms、最大 68.6 / 75.6 ms，GC 后托管内存增量约 1.28 / 1.14 MB，磁盘缓存 5.35 MB；可见行数 ≤25、只查询一次。合成软件渲染与真实服务器/Windows 显卡/DPI 场景不同，未把测试结论宣传为绝对无卡顿。锁定还原、Release solution 0 warning/0 error、Core smoke、全量 App --self-test、独立 GridProbe 100 万行有界页均通过；[Windows CI #51961734716](https://github.com/liu4113231988/InfluxdbManager/actions/runs/51961734716) 对代码 1153836 两条 job 全通过，managed Windows 实测：100000 行 3 列/500 分块，完整读取至界面 441.7 ms（结果标题耗时 402 ms），跨块 39.7 ms、滚动条末端 36.1 ms、随机跳行中位 42.9 ms/最大 62.7 ms、GC 后托管内存增量 1,163,400 B、缓存 5,353,896 B、最多 25 可见行、SQL 一次。Native AOT 自检及真实托管 Windows 主窗口启动/响应/关闭通过，无 IL2026/IL3050；独立 GridProbe 通过。已下载 [最终新候选](https://github.com/liu4113231988/InfluxdbManager/actions/runs/51961734716/artifacts/17917112184) 核对外层 artifact digest、内层 ZIP SHA256 `10f686e4eecd79af699aa3deb1e45176f3033d0177d22b791b625b765f983d70` 和 CRC（内层 7,949,237 B；EXE 17,872,896 B，无 PDB、附测试及许可文档）；PE AMD64 RT_GROUP_ICON=1, RT_ICON=7，16/24/32/48/64/128/256 尺寸齐全。非正式发布，待用户真实 Windows/真实库验收。

### 2026-12-26 v1.0.0 发布前完整检查

- 审核连接/凭据/配置、只读查询标识符与权限、传输及取消、结果索引/虚拟滚动、缓存导出、数据库/保留策略/Series/CQ、服务器用户/Token/运行查询、LP 文件验证与错误边界、依赖及分发许可。发现并修复：有界当前语句预览默认导出原先会重查编辑器全部语句，可能导出与预览不同的结果；现在默认导出已捕获预览，完整重查单列明确命令，避免无关 SQL 重查。宽 CSV 新增语句 ID，处理不可见前缀及控制字符公式风险。修复文件选择器/其他忙碌期间滚动恢复可能触发重复 after-layout 跳转的问题；回归涵盖取消导出、仅当前语句预览导出和原值导出。
- 官方 InfluxDB 1.12.3 和 MiniInflux v0.11.0 测试包按固定 SHA256 核验，在独立临时目录及回环端口运行完整 fixture，连接认证/reader 拒绝/管理/权限/系列/CQ/回填/诊断/查询终止/写入/精度/多语句/导出均通过。未访问生产库。NuGet 官方源直接/传递漏洞扫描无已知漏洞；NuGetAuditMode=all + NU1903/NU1904 严格锁定还原通过。
- 许可库存核对 AwAUI 0.3.24 锁定源（fe7fdf9），原 MIT 已齐，补齐 AwAUI.Unicode Unicode License v3 和 ProtectedData 10.0.16 原包第三方声明；.NET SDK/runtime 许可及声明随包复制，DataGrid 探针及其他平台/数据库测试服务不分发。
- 版本元数据、关于窗口统一 v1.0.0。用户授权正式发布，首版仍明确只读编辑器及功能兼容边界；真实 Windows/生产真实库的 DPI/IME/网络与极大行数据性能仍需现场验收。正式发布 workflow 仅显式 Release v<版本> 提交触发，Windows managed/Native AOT、独立 GridProbe 和候选完整性验证后发布该提交标签与包。

- 修复后重新以锁定还原、Release 0 warning/0 error、全量 Core/App 自检、Windows 风格软件渲染与 100000 行虚拟滚动回归，以及 InfluxDB 1.12.3 / MiniInflux v0.11.0 两套实际隔离 fixture 与独立 GridProbe 并行复验，全部成功（退出码 0）。正式 Release 构建门禁已就绪。

- **正式发布完成（北京时间 2026-12-26 22:47:19）**：[v1.0.0](https://github.com/liu4113231988/InfluxdbManager/releases/tag/v1.0.0) 标签准确指向 main 代码 `0617ffb3047cb0d9bd1c952e25cb1e5146990496`，非草稿、非预发行。[CI #51963135063](https://github.com/liu4113231988/InfluxdbManager/actions/runs/51963135063) 三个 job 全绿（含 Windows managed/Native AOT、真实托管窗口、独立 GridProbe 及发布校验）；日志确认 EXE FileVersion 1.0.0.0，100000 行三列模拟读取到界面 395.5 ms、跨块 33.3 ms、末尾 40.2 ms、随机跳行中位 38.6 ms/最大 57.8 ms、≤25 可见行、仅一条 SQL。正式资产 `InfluxdbManager-v1.0.0-win-x64.zip` 7,972,203 B，SHA256 `9a2339246899226e653f27391eefee395831b834c731319bd693f8490675d733`；从正式 Release 独立下载 ZIP 与 SHA256SUMS，核对 GitHub digest、内层 CRC、12 个文件、17,885,696 B AMD64 PE 和 7 种图标资源尺寸，许可/发布说明齐全，无 PDB，仅 Windows x64 Native AOT。未对用户生产库做破坏性操作，真实现场验收仍需继续。

### v1.0.0 用户反馈：数据库与账户管理入口（2026-12-26）
- 已有后端 CREATE DATABASE/SHOW USERS 等命令及双后端验证，但工具栏把服务器级命令错误绑定到选中的子节点；选中库或测量时创建数据库、用户、统计等按钮变为不可用。数据库菜单原来仅有笼统管理入口，进入用户页不会自动查询，长管理面板也有压缩控件的风险。
- 服务器级工具栏命令改为绑定所选节点所属连接；数据库菜单直接提供创建数据库、查看用户/权限（MiniInflux 为命名 Token）、保留策略管理、运行查询、统计和诊断。创建使用精简独立页面，确认后刷新对象树并返回查询；取消不执行。用户/Token 进入即读取，显示类型、数量和独立滚动列表，管理表单保留密码/授权保护。
- 限定数据库仍是访问范围而非默认选库，继续阻止跨库/服务器级请求；编辑连接明确提示留空才允许服务器管理，由服务器鉴权最终决定。
- 新增 UI 回归：数据库/测量选中时工具栏及菜单直接进入、取消创建无 POST、实际创建及刷新、用户列表自动读取、920×660 软件实绘控件可见；现有删除/权限与 MiniInflux Token 回归保留。Windows 真机验收仍需用户测试。

### v1.0.0 后续：补齐元数据分页与导出（2026-12-26）
- 按旧版 FieldKeys/TagKeys/TagValues/SeriesControl 逐项核对，先前只取 200 条且界面不能读取后续，旧版元数据 CSV 导出也未接通。新增四类数据页前后翻页，Tag 键与值独立分页，切换测量和标签时清除旧状态。
- 实库探测发现 MiniInflux 0.11.0 的 SHOW FIELD KEYS 会忽略 LIMIT/OFFSET；选定 MiniInflux 后端改用 8 MiB 有界单响应本地取页，其余三类及 InfluxDB 1.12.3 使用服务端分页。两后端各创建 205 个不同字段/Series/值、206 个标签键，分页并集精确、空尾页、限定库禁止跨库均通过。
- 元数据支持当前数据页 CSV（不重查）、全部 CSV/JSON（重新从第一页读取，40,000 行/8 Mi 字符边界，非快照），网络、重复页、列结构和容量异常不覆盖原文件。新增实际 UI 点击、页号、Tag 值独立切换、换测量后重置、CSV 完整性与重复页保护回归。
- 验证：Release 编译、应用 --self-test、两套校验固定发行包的隔离 fixture。Windows Native AOT CI 及真机后续核验；本轮不发布新正式版本。

### 用户反馈：查询区对象管理移除及独立管理弹窗（2026-12-26）
- 删除查询工具条中突兀的“对象管理”按钮，管理入口集中于顶部数据库菜单、主工具栏和树节点右键。数据库创建/RP/Series/CQ/回填、用户/Token、统计/诊断/运行查询、数据写入/LP 共用独立原生管理弹窗，标题随功能切换。
- 弹窗不卸载底层查询工作台，绑定打开前所选对象，关闭保留原查询/结果（成功变更仍按原逻辑刷新并失效受影响旧结果）；背景输入/执行及连接切换禁用，长表单独立滚动且底部关闭按钮固定。删除二次确认单独显示，取消恢复管理页面；变更执行中不可关闭，读取可取消。
- 新增/更新实际入口回归：920×660 用户列表和新建表单可见、滚轮滚动长表单时关闭按钮不移动，1600×900 原查询及结果仍存在，后台执行禁用，执行中 Escape 不关闭，删除取消与实际请求目标正确；Release 编译零警告，应用完整 self-test 通过。Windows Native AOT CI 待核验。
- 前序 6ff3085 的元数据分页及导出已通过 Windows Native AOT CI（#51968065350）；本次只更新候选，不发布正式版。

### 第 20 轮：独立查询标签
- 补齐旧 QueryControl 多页功能：右侧紧凑标签栏，查询菜单/工具栏/树右键新建；共用连接但每页独立 SQL、历史、目标、分页、选中行、排序和磁盘结果，切换无额外查询。关闭标签释放本页资源，断开连接释放全部；管理弹窗与执行期间禁止切换。管理/写入结束后保守清除同连接其他页的旧快照和结果、保留草稿，防止误用失效对象。
- 云端 Release 构建 0 警告 0 错误，App 自检（同连接两个 SQL 及结果、选区/原始时间/每页行数恢复、缓存文件释放、跨库右键、管理失效与小窗口实绘）、Core smoke 及真实 InfluxDB 1.12.3/MiniInflux 0.11.0 隔离回归通过。Windows Native AOT CI 随本提交验证，真机待验收；不发布新版本。

### 第 21 轮：同连接多数据库分支
- 对象树引入独立箭头、分支分页/刷新及有界缓存，同一连接的多数据库可同时展开，不改变查询标签的 SQL、目标和结果；右键新建查询按实际库/测量绑定新标签。相同测量名隔离、分支缓存跨标签共享；数据库名单刷新、管理和写入后清理过期分支。
- Release 构建、App UI 自检、Core smoke、真实 InfluxDB 1.12.3 和 MiniInflux 0.11.0 隔离回归通过；新增真实回环 HTTP UI 测试覆盖独立分页（200+1）、重复名称、缓存复用、四展开限制、只读刷新、工作台小窗口。Windows Native AOT CI 随本次提交验证，未发正式版。

### 第 22 轮：多字段 CQ 与历史回填
- 新增 1–8 个字段的结构化聚合定义、唯一目标别名检查、增删字段表单、与 CQ 共用的回填预览及单一明确目标的 POST。存储 CQ 可安全解析为表单，兼容 InfluxDB 规范化完整 DDL 和 MiniInflux SELECT INTO 正文，保留明确 RP、聚合、别名和桶；清空日期后需重新预览，不执行原 SQL。拒绝任意表达式、跨库、复杂条件和未验证语义。
- 两真实后端：实际 MEAN+SUM CQ 调度、列表原文回读、MEAN/SUM/COUNT 三字段两 Tag 序列的预览及实际写入、截止边界和写入点数验证通过；旧单字段回填保留并回归。Core 测试拒绝重复别名、非法字段、复杂或跨库存储 CQ，App 实际控件验证新增字段、拒绝缺投影、修改废弃预览、CQ 复用清空时间与取消不写。Windows Native AOT CI 随提交验证，未发正式版本。

### 第 23 轮：显式保留策略查询
- 隔离探测发现 InfluxDB 1.12.3 的 inmem 索引拒绝 SHOW MEASUREMENTS ON db.rp，MiniInflux 0.11.0 忽略 RP 后仍返回全库；SHOW SERIES/SHOW TAG VALUES 也不能作为可靠的 RP 目录。因此保留库级树，不伪造 RP 专属测量列表，不逐测量扫描。
- 测量节点右键「按保留策略查询…」打开独立查询标签（保留原 SQL/结果），读取实际库策略列表，选择一行后可生成或执行 `SELECT * FROM "rp"."measurement" ORDER BY time DESC LIMIT 200`；使用同一查询结果/磁盘缓存及导出路径。限定库只新增固定二段名、简单安全标识符、合法 LIMIT 1–100000 的整句语法，不放开任意限定名、跨库、额外表达式或写命令。执行固定语句前重新核实 RP 存在（MiniInflux 对不存在 RP 可能返回空），无默认 RP 回退。
- 实库回归覆盖同名测量在两个 RP 的不同值和 Tag、另一个 RP 无数据、缺失 RP 明确提示、真实只读账户/Token、限定库跨库拒绝；UI 回归选择策略前不执行、实际请求及原标签保留。Windows Native AOT CI 随提交验证，真机待验收；未发正式版本。

### 第 24 轮：独立管理功能弹窗（用户截图反馈）
- 原服务器运维弹窗混合用户、诊断、统计和运行查询，存在多层「返回对象管理」及功能切换。改为四个独立入口：用户/权限（MiniInflux 为 Token）、服务器诊断、服务器统计（仅此窗口有按模块读取）、运行查询（仅此窗口有筛选/终止）。打开时自动读取对应数据，刷新、权限检查、错误提示及确认逻辑保留，删除/撤销仍为二次确认。
- 同步拆分数据库管理、保留策略管理、Series 浏览/删除、CQ、历史回填、数据写入/LP 入口，不在弹窗内堆放无关功能或设置返回上级按钮。CQ 定义复用只传安全类型化参数到独立回填视图，清除旧日期及预览；关闭返回原查询工作台，管理期间仍禁用后台执行及连接切换。
- 测试从数据库菜单/工具栏/节点右键打开对应功能，覆盖各窗口互斥控件、自动读取、保留查询与结果、920×660 软件实绘及固定关闭按钮、用户密码遮罩/取消、诊断脱敏、KILL ID 复核和 MiniInflux Token。双后端隔离回归与 Windows Native AOT CI 随本提交验证，实际 Windows 桌面待验收；不发布正式版。

### 第 25 轮：弹窗内容溢出、滚动条和尺寸调整（用户 RP 截图反馈）
- 保留策略原先将全部属性拼成一个居中的超长按钮，造成左右内容被裁切并出现无意义横向滚动。改用可点击的多行策略卡，名称单独显示、属性分项自动换行；所有管理弹窗正文限制在实际可用宽度，长文本可换行，只有正文垂直滚动，底部操作保持可见。
- 原 AwAUI DialogHost 固定宽度，且隔离软件实绘真实鼠标拖原生滚动条未能改变偏移。使用同一 AwAUI Dialog 原语实现共享 ResizableDialog：无平移变换的显式视口坐标、右边/下边/右下角拖动、右上最大化/还原、键盘调整、跟随主窗口可用尺寸/DPI 重新约束；仍保持模态焦点锁定、Esc/关闭权限和变更中禁止关闭。连接列表/编辑、全部管理模块和删除确认共用。
- 使用明确可命中的共享垂直滚动轨道，保留原 ScrollController 的滚轮及度量，鼠标直接捕获拖动滑块，点击轨道和键盘翻页可用。管理正文、连接表单/列表、删除正文与相关有界子列表均接入；无横向滚动条覆盖底栏。
- 回归使用 790×766 的 RP 场景和 12 条策略，验证卡片宽度/每项几何、滚轮、真实指针滚动条拖动、右下/右边/下边拖动、最大化/还原、小窗口及 125% 缩放，连接列表/编辑与删除确认缩放后保留输入、关闭返回原 SQL/结果且无多余写请求。Windows Native AOT CI 随提交验证，实际用户 Windows 测试待确认；未发布正式版本。

### 第 26 轮：统一关闭入口和 Series 管理虚拟列表
- 右上「最大化/还原」以明确文字区分，新增统一 × 关闭。移除连接列表、连接编辑和常规管理弹窗底部重复关闭/取消，删除二次确认的 × 执行取消（底部只保留确认），Esc 同义；变更执行时关闭禁用，读取仍可取消。原窗体右/下/角缩放保留。
- Series 原筛选依赖左树当前已载入测量，库级进入会禁用输入。新增显式可编辑测量名称，测量节点进入预填、数据库节点进入不沿用旧测量；Tag 键/值始终可编辑（读取中除外），两对条件并排。改变测量或标签立即清除旧结果/删除授权；库级浏览只读。
- Series 管理不再 200 条/页：以至多 5000 条的有界后端请求逐批读取，单窗口最多 100000 个 key / 16 Mi 字符，响应过大自动减小批量，2 分钟总时限，可取消读取；只显示实际已载入数量，达到上限提示继续下一段。虚拟滚动高度覆盖全部载入数据，固定 28 DIP 行高，只构建视口附近（20–80）行，滚轮/拖滑块无需重读。目录变更可能导致 OFFSET 非快照；检测重复 key 并拒绝异常结果，删除仍重新核对明确测量、标签条件，非基于列表行。
- 云端 Release 编译、软件实绘 100000 条故障模拟（实际拖滑块到末行、限定渲染节点、库级禁止删除）、数据库节点输入与测量节点预填、修改筛选失效、关闭及删除取消回归；真实 InfluxDB 1.12.3/MiniInflux 0.11.0 各 6000 Series 跨批读取验证。Windows Native AOT CI 随本提交验证，真实 Windows 桌面由用户验收；不发布正式版本。

### 第 27 轮：去除重复弹窗标题、全库测量查找
- 所有共享原生弹窗仅保留标题栏标题。删除创建数据库、写入/LP、Series、CQ、回填正文重复标题，区分真正的子分区（例如聚合定义、回填时间范围、写入预览）；管理/服务器命令确认切换标题栏并滚动到顶部，正文只保留连接、目标、命令、风险与确认控件。删除确认保留明确风险描述；连接列表/编辑与所有关闭、缩放行为不变。
- 修复对象树筛选只能匹配已加载页的问题：保留轻量本地筛选，标识「筛选已显示对象」；新增左侧查找按钮、数据库菜单及库节点右键「查找测量…」，对所选库发送只读 SHOW MEASUREMENTS WITH MEASUREMENT =~ /字面值/ LIMIT/OFFSET，支持大小写不敏感、点号及斜杠等字面值，200 个真实匹配/页，可翻页而非扫描所有库。拒绝不支持的字符/原始 SQL、越权库、异常非匹配返回；不把服务器返回伪装为当前树缓存。选择结果后另建独立查询标签，不执行 SELECT、不改变原 SQL/结果，不开放未经树确认的危险删除。
- 云端 Release 构建及 App --self-test：覆盖标题去重、确认/缩放、数据库 B 中第一树页以外匹配、跨库查询标签原文保留、编辑关键词清除旧结果、空结果和非法输入、菜单/树数据不变。隔离真实 InfluxDB 1.12.3 与 MiniInflux v0.11.0 各验证 206 个匹配跨页、字面点号/斜杠、无匹配、真实只读凭据及库权限；双后端完整回归。Windows Native AOT CI 随提交验证，真机待验收；未发布正式版。

### v1.0.1 发布准备（2026-12-27）
- 用户明确要求正式发版；以 main 6fb5eee 为功能基线，包含第 18–27 轮后续修复（详见逐轮记录）及版本升级。发行仍仅 Windows x64 Native AOT，保留既有 v1.0.0 资产、不发布其他桌面平台。
- 修正测试指南、历史候选下载描述和 README；包内 BUILD_INFO.txt 标记语义版本、完整提交、Actions URL、构建类型及平台；正式发布检查其与当前 checkout 完全一致，普通候选不携带旧 Release notes。
- 延续锁定依赖/Release/自检、双隔离后端回归，发布门禁由 Windows Native AOT、实际托管窗口、独立 GridProbe 和正式资产完整性检查共同执行。实际用户桌面验收仍为现场工作。

- **v1.0.1 正式发布完成（北京时间 2026-12-27 16:03:04）**：[v1.0.1](https://github.com/liu4113231988/InfluxdbManager/releases/tag/v1.0.1)，标签及 main 发版提交 `daaf26e468854e48dbe1cf3b5e4b8dee9c8af82e`；[CI #52078464899](https://github.com/liu4113231988/InfluxdbManager/actions/runs/52078464899) 三个 job 成功，双后端真实隔离回归、本地自检、正式 ZIP CRC/PE x64/BUILD_INFO/资产 SHA256 独立验证通过。ZIP 8,277,446 B，SHA256 `b622f1b1a4de718c11af8697fbbb892d0908d2c3e8b8ebcfd60a1e615fa33297`。

### 后续发行包精简（2026-12-27）
- 根据用户要求，测试候选及后续正式发布 ZIP 均只包含应用 EXE、必要第三方许可和构建标识 BUILD_INFO.txt；README、迁移/验收文档和发布说明不再打包，继续在仓库及 Releases 页面维护。保留独立 SHA256SUMS.txt 和原生验证，候选及正式发布两处均校验文件库存、拒绝文档和调试符号；不更改已发布的 v1.0.0/v1.0.1，也不触发新正式版本。

### 第 28 轮：窗口图标和测量元数据全量查看
- 共享弹窗最大化/还原改为 SVG 单方框/双方框图标，与 × 同宽，悬停与辅助名称保持准确；原缩放、恢复、焦点和关闭逻辑不变。
- 根据用户反馈，测量节点右键查看 Series、标签键、标签值移除旧 200 条手工翻页；后端自动分批、重复检查、语句/列验证与作用域限制，单目录 30 万项/32 Mi 字符/2 分钟安全约束（超上限明确非完整）。标签值双虚拟列表，选键后读取该键值，刷新/复制与原值导出保留。不改变字段分页、管理窗口及当前 SQL。
- 前一轮打包新增清单检查发现 THIRD-PARTY/README.md 是第三方归属声明而非应用文档；保留必要归属内容为 NOTICE.txt，发布 ZIP 不含 Markdown 说明，重新验证候选。
- 本地 Release 编译 0 warning/0 error、完整自检、真实 InfluxDB 1.12.3/MiniInflux 0.11.0 隔离回归通过。实际软件渲染拖动 Series 十万行、205 标签键和值的滑块到最后一行，测量右键不重查原 SQL；真机 Windows 验收待用户验证。

### 第 29 轮：弹窗列表随剩余高度自适应
- 修复用户截图中 Series 管理放大后列表固定 300 px、下方大片留白：共享嵌套滚动容器改为最小高度+弹性增长，内层取消固定最大高度；适用于 Series、测量查找、用户/Token、CQ、连接测试库预览。小窗保留滚动区域，正文其余控件照常外层滚动。保留虚拟行上限、原滚动控制器与删除确认。
- Release 构建 0 warning/0 error、Core smoke 及 App 全量自检通过。1200×900 软件实绘，Series 默认列表 140 DIP、最大化 405 DIP，底部间隙仅 23 DIP（边距）；还原恢复原尺寸、拖动底边增加列表高度，520×400 保持可滚动列表，100000 项末行可达。测量查找列表 345→581 DIP，底部操作仍可见；既有账户长表单、RP、连接及确认窗口、十万行查询与元数据虚拟列表回归通过。

### 服务器诊断/统计属性与 JSON 展示（2026-12-27）
- 将原本每行多属性拼成一串文本的诊断/统计改为独立属性名和值，长值自动换行、分组与所有列可读；行组按属性数受限，移除列翻页，报告区跟随弹窗尺寸。支持格式化 JSON 切换和复制本批完整脱敏 JSON，保留精确整数/数字/布尔/空值、重复列身份及标签；预览超大明确提示。
- 既有敏感字段脱敏后再显示/复制，并增加嵌套 JSON 对象敏感键递归脱敏。复制不会重新发送查询或使用未经清理的原始响应。
- 本地 Core smoke/Release 0 warning、0 error、App 软件实绘通过：build 四属性逐行、JSON 多行、切换批次、敏感字段/嵌套 JSON 脱敏、Int64 原值；双后端完整真实隔离回归通过（InfluxDB 16 诊断/24 统计分组，MiniInflux 各 1 分组），真实用户桌面仍待复测。

### 正式发行包仅含 EXE（2026-12-27）
- 用户要求后续正式发布不再将 THIRD-PARTY 和 BUILD_INFO 放入程序 ZIP。测试候选维持此前清单，CI 验证精确提交及许可证后重新压缩同一个 Native AOT EXE 至单文件 ZIP；第三方许可原文独立打包为 THIRD-PARTY-NOTICES.zip，SHA256SUMS.txt 同时记录两包校验值。
- 新增普通 CI 也执行的发行格式预览门禁，核对程序 ZIP 仅有 EXE、二进制与已测试候选完全相同、第三方许可原文一致。真正发布仍仅显式 Release 版本提交触发；发布前再次验证两包摘要、EXE 摘要、版本及精确提交，再发布对应新标签。保留既有正式版本及其资产，不触发本次新版本发布。

### Series 管理分段按钮精简（2026-12-27）
- 用户截图的库级浏览 2953 条均已载入，旧「返回首段」「加载后续记录」灰色属正常条件，但不应占据常用操作栏。仅后续段显示返回首段；仅确定有后续且偏移允许时显示继续读取。普通完整结果隐藏两个按钮，偏移 0 不重复显示，达到偏移上限时明确未确认完整。
- 原先正好 100000 条也把 HasMore 标记为 true，可能引导到空尾段。到达条数上限仅额外读取 1 个 Series 探测，确有记录才标记后续且下次从该位置正常读取；字节、时间及偏移约束保留。导航执行时重新校验实际页与目标，库级只读、过滤修改撤销删除授权和导航。
- Release 0 warning/0 error、Core/App 全量自检通过，软件实绘覆盖 2953 项及正好 100000 项无导航、100001 项可继续读取最后 1 项、返回首段及修改筛选清除导航；原虚拟滚动和弹窗自适应测试仍通过，未发送变更命令。

### 第 30 轮：界面收尾及 v1.0.2 发布验收（2026-12-27）
- 统一浅/深色主题的工作台层次：侧栏与结果标题、独立查询标签的活动标识、工具栏背景及执行/停止图标、全局弹窗标题栏和图标按钮。保留原固定虚拟行高与查询布局。
- 审核发现帮助菜单的关于直接打开可编辑系统设置、设置及连接归档预览会暂时卸载查询工作台。改为共用可缩放模态窗口，关于仅显示版本/平台/框架，设置分区与成对字段，保存与恢复默认值固定于底栏，直接关闭不提交；导入预览仍需确认合并、取消不改配置，后台查询结果及 SQL 始终保留。文件操作关闭会取消请求并使旧回调失效。设置保存反馈与查询状态分离。
- 本地 .NET 10 Release 构建 0 warning/0 error，Core smoke、全套 App 实际软件渲染自检通过；新增关于/设置真实菜单入口、草稿取消、弹窗最大化固定保存按钮、连接导入取消及工作台 SQL/结果保留测试。留存 920×660 至 1600×900 浅/深色工作台、10 万行虚拟滚动、Series 分段与元数据、连接、全部管理入口及危险确认回归。
- 真实隔离 InfluxDB 1.12.3、MiniInflux 0.11.0 完整回归通过，覆盖权限、查询/导出、元数据、CQ/回填、运维、写入和导入。用户明确要求无阻断问题则发布新版本；升级 1.0.2，由 Windows x64 Native AOT、GridProbe 和发行包验证门禁通过后生成正式 Release。正式程序 ZIP 仅包含 EXE，第三方许可及校验作为同页独立资产，原 v1.0.0/v1.0.1 不覆盖。现场 Windows DPI、中文 IME 和真实生产大数据仍需用户验收。

### 查询工作台双向虚拟滚动、分区尺寸与当前功能文档（2026-12-27）
- 查询结果移除手动行/列切换，保留逻辑结果集分页、跳页/跳行；列宽按结果组和时间模式缓存，使用水平虚拟列占位维持完整宽度，双轴滚动条支持真实拖动、键盘与滚轮，选区仍使用原始行列身份。宽列时显示水平滚动条，窄列自动隐藏。
- 分隔条最小区间降至 145 DIP，编辑器输入框最小高度降至 48 DIP，结果区可进一步扩大；移除状态栏右侧技术提示。README、功能说明、架构和验收指南聚焦现有系统功能和明确限制，不再按旧应用逐项对照；历史迁移/进度记录留存。
- Release 编译 0 warning/0 error，Core smoke 及完整 UI 自检通过。实际软件渲染验证 256 列、100 行双轴真实滑块拖至最后一列/最后一行、表头与单元格位置一致、原值选择、窄结果隐藏水平滚动条，1280×800 下拖动结果区增至 517 DIP。10 万行结果仍有界渲染（25 行）、末行可达且不重新查询。Windows Native AOT CI 随本提交进行验证，未要求正式发布新版本。

### v1.0.3 发布审核与修复（2026-12-27）
- 使用 GPT-6.2-Astra 独立审查 main a79f102。实际主程序 10 万行回归复现同宽窗口增高至 1280×1800 时结果区新增高度未触发可见行重新挂载（可见 28 行但仅挂载 25 行）；改为布局完成时按真实视口高度更新有界行窗口，回缩仍回收。快速反向滚动、末尾定位、横向宽表和跨块读行经复测未发现其他已确认的发布阻断。
- 入库连接归档预览由原仅显示前 200 项改为完整待合并新增清单（整体 500 个上限），无新增项隐藏列表及合并按钮；每次重新打开回到列表首部。测试 205 项可看到末项、取消无保存、重复导入无新增操作。
- 查询逻辑分页默认及最小值统一为 1000，提供 1000/2000/5000/10000/20000/50000/100000；物理传输与虚拟渲染窗口不变。标签之间页大小独立。测试 10 万行默认 100 页、末页/上一页、2000 项逻辑页选中、单页 10 万与连续滚动。
- 本地 Release 构建、Core/UI 自检，真实 InfluxDB 1.12.3/MiniInflux v0.11.0 隔离实例全回归通过；锁定直接及传递依赖漏洞扫描未发现已知漏洞。用户明确要求完成审核后正式发版，版本 1.0.3 进入 Windows Native AOT、GridProbe、发行包验证和正式发布门禁。实际 Windows DPI/IME 及生产数据性能仍需真实现场验收。

### v1.0.4 验收与修复（2026-12-28）
- 本轮独立 GPT-6.2-Astra 验收确认最新 main 与正式 v1.0.3 标签均指向 9184ecd，无未发行提交；转入现行版本实测复审。在 10 万行实际软件渲染场景，原版从第 25001 行拖至第 80001 行并立即回拖至第 25001 行，异步读页会覆盖最新位置。原测试复现失败；修复为即使最新目标等于当前可见行也记录该目标，旧读页完成时直接保留原解码窗口。回归通过，跨块定位、末行、宽表最后一列与同宽增高仍通过，整个查询仅执行一次。
- Core 独立测试复现合法最早 RFC3339 纳秒时间（1677-09-21T00:12:43.145224194Z）中间乘法溢出而显示失败；使用 Int128 中间值，最后执行有界 Int64 转换。上下边界、显式时区及超出范围保留原文测试通过，原始值和导出不改变。
- 合并 Release 版本 1.0.4，锁定依赖扫描无已知漏洞，真实隔离 InfluxDB 1.12.3 和 MiniInflux v0.11.0 全回归通过，Core/UI 自检与 Windows AOT/发行验证作为发布门槛；正式包只含 EXE，许可和校验独立提供。实际 Windows DPI、中文输入法及生产环境性能仍需现场验收。

### 第 31 轮：管理工具复审与单条 Series 精确删除（2026-12-29）
- 复审数据库、保留策略、Series、CQ/回填、用户与命名 Token、诊断/统计、运行查询和写入管理入口。修复：管理命令成功后若元数据刷新失败，原实现会把数据库/用户/Token/运行查询列表整体清空，现保留最近一次已确认列表并继续提示手动刷新（删除数据库时仅移除已确认删除的目标）；数据库创建在名称已存在时不做提示，现禁用创建并说明服务器不会产生新库；RP 创建允许空名称提交，现禁用；新建默认保留策略会改变后续未指定 RP 的写入目标，现纳入高风险确认并要求输入策略名；删除默认保留策略时显示专用风险提示（未指定 RP 的写入/查询可能失败）。
- 新增管理能力（P4-02c1）：Series 管理筛选结果可选单行，按完整 Series key 解析为类型化标签等号条件后精确删除，最多 8 个标签。无标签键、含转义/空格/引号等歧义字符、标签值超出安全字面值、库级只读浏览及解析后测量与筛选目标不一致时一律拒绝并显示原因；删除仍生成 `ManagementCommand.DropFilteredSeries`，经二次确认、服务器标签键/Series 存在性预检后单次 POST，不开放任意 SQL。
- 自动化：Core 增加 Series key 解析正反用例（含中文测量、转义、重复键、超过 8 标签、控制字符）与默认 RP 风险标记断言；App 自检增加单条 Series 选择删除的确认/POST 精确断言、库级只读行不可选择、重复数据库创建禁用、默认 RP 删除警告；刷新失败保留列表为防御性修复，本轮未做网络故障注入。.NET 10.0.405 Release 构建 0 warning/0 error，Core smoke 与 App 全量软件渲染自检通过；代码提交 69adc69 的 Windows Native AOT 构建、托管窗口启动及 GridProbe CI [#52479275580](https://github.com/liu4113231988/InfluxdbManager/actions/runs/52479275580) 全部通过。本轮未运行隔离 InfluxDB/MiniInflux 真实后端回归（本机无 fixture 包），Windows 真机与实际数据库验收待完成。

### 第 32 轮：界面配色与操作反馈优化（2026-12-29）
- 状态栏原为单一灰色圆点加同色文本，失败与成功无法区分。现改为语义色：就绪绿、处理中强调色、失败红，状态消息与连接/管理弹窗内的状态区同步标红。新增统一状态写入封装与 Fail 入口，普通状态赋值会自动清除上一次的失败色，避免成功提示后残留红色。
- 覆盖范围：连接配置读取/保存/凭据、连接测试、元数据、快速预览、磁盘查询、导出、管理命令、剪贴板复制及“UI 调度器不可用”等失败路径；用户主动取消仍按中性状态处理。数据库满 8 会话上限等被阻止的操作标记为失败色。
- 视觉与操作细节：文本框与编辑器焦点改为强调色边框（仍不显示原 2px 亮色描边，既有断言保留）；对象树选中行悬停不再被通用悬停样式覆盖、左边框不再跳动；删除连接、数据库、保留策略、Series、CQ、用户的按钮统一红色文本与悬停红色边框；工具栏执行/停止图标增加按下反馈，执行图标悬停为强调色底；空工作台补充“管理连接/新建连接”的操作说明；状态消息超长改为省略号。
- 验证：.NET 10.0.405 Release 构建 0 warning / 0 error；Core smoke 与应用全量软件渲染自检通过。自检新增：初始状态栏为就绪色、8 会话上限后被阻止的操作显示失败色、随后中性状态清除失败色、删除按钮具备危险样式、空工作台说明存在。本轮未运行 Windows 真机与隔离真实数据库回归，配色实际观感与 DPI 表现仍需用户在 Windows 验收。
- 代码提交 `6e65eee` 的 Windows CI（build/Native AOT、托管窗口启动、GridProbe 与发行包预览验证）[#52482038706](https://github.com/liu4113231988/InfluxdbManager/actions/runs/52482038706) 全部通过，未出现 IL2026/IL3050；本轮未触发正式发布。

### v1.0.5 发布前验收（2026-12-29）
- 以 v1.0.4（43cc9b1）为基线复查 main 2ee2ee3 的 4 个提交、17 个文件。发现单条 Series 删除将完整 key 转为标签等号后可能同时匹配包含额外标签的其他 Series：保留原始 key，通过 SHOW SERIES LIMIT 2 重新验证唯一且完全相同的键，歧义、目标变化或格式异常拒绝 POST；切换/重载列表清除选中键。真正的批量筛选删除仍按明确条件执行。服务端无原子完整键删除接口，本功能明确要求执行前停止该测量写入。
- 对数据库创建/删除追加服务器目录预检，修复过期列表重复创建或目标消失时的虚假成功；数据库、用户及 Token 管理确认成功但刷新失败时保留非目标列表，删除目标从缓存移除；失败时不把旧授权当作新授权。同步查询标签目录与失败状态，保留手动目录刷新失败时的最近已知数据；红色状态覆盖服务器管理、写入、预览和弹窗实际错误及部分刷新失败。
- 真实隔离 InfluxDB 1.12.3 和 MiniInflux 0.11.0 新增子集/超集标签、仅剩其他匹配键和所选键删除验证，重复建库拒绝并回归数据库/RP、CQ、授权、查询、导出、写入和元数据。新增 UI 模拟后端故障注入（数据库删除后刷新失败、撤销 Token 后刷新失败、Series 多匹配无 POST）及错误/取消反馈断言。Windows 真机 DPI、IME 和生产数据规模性能仍待现场验收；发布包仅含 EXE，许可证单独提供。
- 本地锁定依赖还原（NuGetAuditMode=all）、.NET 10.0.405 Release 构建 0 warning/0 error、Core 与全部 App 自检、两套真实隔离后端完整回归均通过，含实际 UI 软件渲染 10 万行及宽表、单键误删保护和故障注入。版本升至 1.0.5，提交后以 Windows Native AOT、GridProbe、托管 Windows 原生窗口启动和发行包验证为正式发布门槛。
