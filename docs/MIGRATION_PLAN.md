# InfluxdbManager 完整迁移计划

基线：旧 [InfluxDBStudio master bb31cee](https://github.com/liu4113231988/InfluxDBStudio/tree/bb31cee5462372f9cb944a7342c8363766881624)（.NET 8/WinForms），保留源码和已有发布。新程序独立新建，不直接迁移旧 UI / InfluxData.Net / Newtonsoft / ScintillaNET。目标为旧程序全部实际功能尽量实现，并优化不足、增加实用功能。完整逐项 API/界面对照见 [FEATURE_PARITY](FEATURE_PARITY.md)，每轮同步状态。

## 管理方式

状态：未开始 `[ ]`、开发中（标注）、代码已验证（勾选且注明验证范围）、待真实环境验收（不得称为完全完成）。每个任务有稳定 ID；修改同一提交内必须更新本文件、[FEATURE_PARITY](FEATURE_PARITY.md) 和 [PROGRESS](PROGRESS.md)，包括日期、改动、测试命令/结果、待验证范围、下一步。仅开发分支 main；不另建分支、不绕过保护、不强推。正式版本仅用户要求时发布。

## P0 基础与风险验证

- [x] P0-01 独立 .NET 10 solution、Core/App/SmokeTests、AwAUI 纯 C# 基础窗口、Windows AOT profile；基础代码构建验证见进度。
- [x] P0-02 制定本计划、功能对应表、架构与进度规则。
- [x] P0-03 Windows CI（锁定依赖、Release、测试、win-x64 Native AOT，执行原生 smoke）；首轮 [#51901186907](https://github.com/liu4113231988/InfluxdbManager/actions/runs/51901186907) 全部通过。
- [ ] P0-04 Windows 真机：首屏/关闭、DPI 100/125/150/200%、RDP、中文 IME、键盘、光暗主题、GPU 与软件回退；验证 AOT 警告归因。
- [ ] P0-05 动态列 DataGrid AOT 检查：显式委托、空表、水平/垂直滚动、选择、复制、分页、异构行、10万/100万行、内存上限；编辑器路线技术门槛。
  - [x] P0-05a：隔离 AwAUI DataGrid 显式取值委托、10 万行虚拟化/选择、百万行滚动上限诊断、分段到达第 100 万行。发现单表逻辑高度约 1,000 万 DIP 上限；不直接将百万行交给控件。
  - [x] P0-05b：Windows Native AOT 隔离探针验收及上游可选反射警告归因，[CI #51905995450](https://github.com/liu4113231988/InfluxdbManager/actions/runs/51905995450) 通过；正式 App 无 IL2026/IL3050，探针 8 条 IL2026 来自 DataGrid 上游，不引入 App。
  - [ ] P0-05c：编辑器技术门槛、真机剪贴板、GPU/DPI 与 UI 性能仍待验收。

## P1 连接与 HTTP 核心
- [ ] P1-01 连接配置 CRUD、复制、排序、测试/ping/版本/延迟、多连接同时打开、默认库、基础 URL 校验；首次启动空状态。
  - [x] P1-01a 连接管理界面、配置 CRUD/复制/排序、删除二次确认、密码框、测试/取消、数据库预览、空状态；AwAUI 实际组件事件和临时配置文件测试通过。
  - [x] P1-01b1 多连接查询会话（最多 8 个）：每会话独立 HttpClient、凭据与查询/元数据状态，切换取消旧请求、返回恢复结果，关闭/编辑已保存配置/删除/退出释放相关会话；实际 AwAUI 控件通过两服务两凭据回环验证。
  - [x] P1-01b2a Windows 当前用户 DPAPI 加密持久化连接密码/Token；新版归档不含凭据；自动化验证记录见 PROGRESS。
  - [ ] P1-01b2b 用户 Windows 真机布局与输入法、真实连接重启验证。
  - [x] P1-01c 旧版风格模态连接列表与编辑设置；主机/端口/SSL、完整 URL、独立 Ping/Test、保存/编辑/复制/删除/排序/连接、取消与认证保护，实际组件回归。连接后自动加载有界目标对象。
- [ ] P1-02 HTTP 客户端、认证、连接池、单连接 TLS、超时/取消、错误脱敏、响应协议测试（含 401/403/429/5xx/200 内部错误）。开发中：
  - [x] P1-02a 只读 Ping/SHOW DATABASES 最小客户端；实际回环 HTTP 与模拟协议异常已验证（非真实数据库）；Basic 认证默认仅 HTTPS、HTTP 明确 opt-in、禁止重定向、连接隔离、2 MiB 元数据上限和请求超时/取消。
  - [x] P1-02b1 指定库只读 SHOW MEASUREMENTS LIMIT 1 验证、禁止跨库枚举；真实 InfluxDB 1.12.3 临时库管理员/受限 reader/错误密码通过。
  - [x] P1-02b2a 固定只读 SHOW DATABASES、RP、MEASUREMENT 分页、FIELD KEY/TYPE、TAG KEY/VALUE、SERIES 请求，分库限定、转义、响应有界；真实 InfluxDB 1.12.3 验证通过。
  - [ ] P1-02b2b 通用查询/POST、状态码细分、受控错误文本、真实 TLS 和 MiniInflux 实例测试。已完成有界只读 GET、chunked 及工厂型管理 POST；通用写 SQL 仍未开放。
  - [x] P1-02b2c 显式 MiniInflux 后端/Bearer Token 配置（当前 Windows 用户加密保存连接密钥，默认 HTTPS）、双后端管理协议及权限拒绝真实回归。
- [x] P1-03 新版连接导入/导出：用户明确取消旧版迁移；严格版本化 JSON、非秘密连接信息导出、预览合并、重复跳过/冲突重命名、修订防止覆盖、损坏保留且不覆盖现有文件。
- [ ] P1-04 目标库限定、权限不足友好显示、并发与迟到响应处理；InfluxDB 1.12.3 和 MiniInflux 实例验证。

## P2 主工作区与元数据
- [ ] P2-01 主窗口设计：左树、中央可关闭/切换查询标签、右/下结果和日志、可拖分割、窗口状态、状态栏；中文 UI，布局适配小屏。
  - [x] P2-01a 经典工作台：原生顶部菜单、紧凑工具栏、左侧活动连接/数据库/测量可收合分层对象、右侧上方查询编辑器/下方独立结果集、原生双向拖动分割、底部状态栏；框架实际布局/拖拽/菜单/会话回归通过，Windows 真机待复验。
  - [ ] P2-01b 独立多查询标签、日志面板、窗口布局持久化和实际 DPI/IME 验收。
  - [x] P2-01e 原创多分辨率 Windows 应用 ICO、窗口 PNG、主菜单无箭头（非主菜单下拉保留）、删除重复静态提示。实际框架布局及 Windows 包图标验证见 PROGRESS。
  - [x] P2-01d 经典紧凑 SVG 图标分组工具栏、选中对象关联可用性及悬停说明；旧版三类对象右键、实际软件布局与操作测试，[Windows CI #51948658954](https://github.com/liu4113231988/InfluxdbManager/actions/runs/51948658954) 全绿。
  - [x] P2-01c 对照旧版截图：独立连接弹窗、原生 SVG 图标工具栏，左树仅活动连接，自动加载目标数据库/测量、紧凑刷新/分页，保留独立编辑器/结果。实际组件与软件渲染验证，[Windows CI #51945210516](https://github.com/liu4113231988/InfluxdbManager/actions/runs/51945210516) 全部通过。
- [ ] P2-02 数据库/RP/Measurement/Tag/Field/Series 按需加载、刷新、搜索、缓存失效、虚拟化；权限有限的库不加载其他库。
  - [x] P2-02a 当前会话/选库/选测量的分层对象浏览，RP、测量分页 LIMIT/OFFSET（200/页）、Field 类型、Tag 键/值、Series 按需加载与刷新；当前列表本地筛选，选库/测量后清除从属旧数据。指定库不枚举其他库。
  - [ ] P2-02b 完整多数据库展开树、RP 特定测量/预览、服务器端搜索、其余元数据分页与大目录虚拟化。
- [ ] P2-03 查询多个工作区独立保持连接/数据库/RP 和历史；断开和切换时取消请求，不能跨作用域执行。已实现会话独立保持当前库/测量、对象缓存、结果位置和选中单元格；切换/关闭作废旧请求。RP 特定查询、历史及多查询标签待完成。
- [ ] P2-04 表/Series 属性、右键菜单与工具栏一致，错误/无数据状态清晰；数据目录加载与 UI 响应验证。
  - [x] P2-04a 连接/数据库/测量原生右键、直接路由现有权限及安全确认，独立只读元数据表格及返回查询结果；Shift+F10/Esc 与跨连接验证。
  - [ ] P2-04b Windows 真机右键/DPI/系统输入和大目录性能验收。

## P3 InfluxQL 与结果（核心纵向闭环）
- [ ] P3-01 InfluxQL 查询执行（全篇/选中/当前语句）、取消、耗时、历史、命令日志；保留真实服务器错误、部分成功、多 statement/series。
  - [x] P3-01a 固定只读测量最新 200 行预览与单语句自由输入 SELECT（不限库连接支持只读 SHOW），GET + 严格词法校验阻止 INTO、变更关键字和多语句；限定库只允许无库/RP 限定符的 SELECT。支持取消、显示耗时、部分错误保留已收到数据。
  - [x] P3-01b1 有界多条只读语句、选中/当前语句、全部先校验再逐条独立 GET、按 statement_id 区分结果及本会话历史；双后端真实测试。
  - [ ] P3-01b2 任意写 SQL 与完整语法、持久化可选历史、服务器受控错误文本与命令日志；写入/管理仍独立入口。
- [ ] P3-02 高亮、行号、搜索替换、撤销重做、复制、快捷键（Ctrl+Enter/Ctrl+Space/Ctrl+/）、格式化；保留引号、正则、注释语义，验证中文 IME。已实现原生 TextAreaHighlightSpans 内联颜色、行列位置、搜索替换、格式化、注释/取消、独立有界撤销/重做和快捷键；复杂语法、同步滚动行号栏及实际 Windows IME 仍待用户验收。
- [ ] P3-03 上下文补全：数据库/RP/Measurement/Tag/Field、关键字、时间范围、WHERE、GROUP BY、函数；有界异步元数据、避免跨环境提示。已实现 Ctrl+Space 的关键字/函数、当前库测量、匹配测量字段/Tag、已选 Tag 值；未缓存元数据按需读取；更复杂的限定符/子查询/函数签名后续增强。
- [ ] P3-04 流式查询：ResponseHeadersRead、chunked，多 JSON 对象解析、类型保真、有界批次、服务器取消能力探测，建立假 HTTP 服务测试。
  - [x] P3-04a 核心异步流枚举与逐 JSON 对象解析（8 MiB 单 envelope、最多 200 行/页、有界深度/字符；跨网络片段、多 series/标签、部分标志、异常/截断和取消）；真实 InfluxDB 1.12.3 两个 Tag 分组共 450 行无重复/遗漏。
  - [x] P3-04b1 完整流式导出及磁盘分页：双文件固定长度索引、随机访问、有界空间（每结果 512 MiB / 10 万页、进程总 1 GiB）、会话关闭释放，完成后切换结果；取消失败保留旧结果。默认完整读取，显式有界快速预览仍保留；直接流式导出也可用。
  - [ ] P3-04b2 可配置请求超时、服务器取消能力探测和多语句结果。已支持可配置总预算和多只读 statement 结果，服务器 KILL 专用入口已验证；通用查询任务与服务器查询 ID 的自动映射待补。
- [ ] P3-05 结果网格默认只读、动态列/空结果保留字段、类型/NULL/时区显示、复制选中行或单元格、排序、分页/虚拟化、完整长文本查看。
  - [x] P3-05a 有界结果页、按列位置存储（重名列保真），整数/指数形式/NULL/缺失与原始字符串，25 行×6 列窗口化展示及选择；不将上游反射 DataGrid 作为正式 App 依赖。
  - [x] P3-05b 多批次/Series/Tag 选择，首批先于 HTTP EOF 显示，会话间保留 SQL 和所选批次；有界结果不静默截断。
  - [x] P3-05c 完整磁盘缓存上一批/下一批/指定批次随机访问，百万行合成数据及真实查询测试通过。
  - [x] P3-05e 独立伸展结果区域、紧凑工具栏、表头及有限样本自适应列宽、时间列至少 256 DIP、交替行与正常字重；实际浅/深色软件绘制和窄窗测试通过。
  - [x] P3-05c2 逻辑结果集：语句、Measurement、Tag 组与有序列结构完全一致的传输分块归为一个结果集，结果集独立页号与连续行号；普通执行/快捷键完整读取，20000 行/100 分块实际入口回归，无分块标签或重复请求。用户真机待验收。
  - [x] P3-05c3 查询结果区独立每页 100–100000 条（默认 200），逻辑分页与 HTTP 分块独立，按行号二分定位缓存页，固定有界可见窗口。10 万行/500 传输分块、跨逻辑页及 100000 单页切换、末行/跳转/选择上限、无重查与实际框架窄窗回归。
  - [x] P3-05c4 真实虚拟滚动：10 万行单逻辑页全长滚动条、固定表头、滚轮/拖轮跨 200 行块、末行及快速多次定位；常规屏幕 25 行可见窗口，跨块单元格身份、会话查询耗时保真。浅/深色文本输入聚焦改中性细底线，不影响校验与其它控件焦点。
  - [x] P3-05d 跨批次选择行、原始 CSV/JSON 复制与导出、当前批稳定精确数值排序、长值只读预览、UTC/本地/Epoch ns/ms 显示（纳秒与原值保真）。真实 Windows 剪贴板仍待验收。
- [ ] P3-06 CSV/JSON 流式导出、UTF-8、转义逗号/引号/换行、取消保留旧文件、多个 series/tag 保真；真实 InfluxDB 1.12.3 和 MiniInflux 验证。
  - [x] P3-06a 完整查询直接流式导出或导出完整缓存：JSON（chunk/series/tag、原始值和缺失索引）；保真长表 CSV（固定 schema + cell 记录，JSON 字面值）与同列结构宽表 CSV（Excel 可读、公式风险文本显式前缀保护）。导出采用同目录临时文件及成功后原子移动/替换，取消、异常、结构不一致保留原文件。真实 InfluxDB 1.12.3 450 行验证。
  - [ ] P3-06b Windows 真机保存对话框与 MiniInflux 回归，以及进一步优化大数据导出吞吐。
- [ ] P3-07 趋势图增强：按 field/tag 选择曲线、时间范围、缩放、降采样、保留极值、空值断点；图表不得全量上 UI。

## P4 管理功能等价
- [x] P4-01 数据库创建、删除、刷新；独立管理面板，删除要求已选库及明确目标的独立二次弹窗确认（不输入名称）；限定库禁止创建/删除。
- [ ] P4-02 Measurement 查询、删除；Series 列表、过滤、删除；Tag Key/Value、Field Key/类型；标识符和正则转义测试。
  - [x] P4-02a 明确测量删除、明确测量全部 Series 删除（两后端、跨 RP）；限制歧义目标，清理旧结果。
  - [x] P4-02b 库级/测量级 Series 分页、字面标签等号 AND 服务器端筛选及删除（两后端真实验证，非快照）；库级仅浏览。
  - [ ] P4-02c 复杂转义及按单个 Series 完整 key 精确识别、更多 Tag/Field 元数据分页；不提供隐式全库删除。
- [x] P4-03 Retention Policy 查看、创建、修改、删除、默认项，校验 duration/shard duration/replication、确认缩短保留周期风险；双后端兼容差异明确限制。
- [ ] P4-04 Continuous Query 列表、DDL 查看、创建/删除、Backfill 目标/时间窗/预览；验证跨库/重复执行与错误。
  - [x] P4-04a 非限定连接当前库 CQ 列表、定义及复制、明确单 Field 聚合与源目标 RP、RESAMPLE EVERY/FOR、创建/重复名保护/实际调度/删除。回填 UTC 整桶半开时间窗、只读样本预览、目标确认、写入计数，双后端真实验证。
  - [ ] P4-04b 多 Field、复杂 SELECT INTO 语法与已有 CQ 定义安全复用、时间偏移/时区、更多聚合实库验证。
- [x] P4-05 用户增删、改密、管理员权限、数据库授权/撤销；InfluxDB 真实权限回归，MiniInflux 原生 read/write/all 命名 Token 创建/列表/撤销，显式能力区分、保护当前/最后管理员及秘密。
- [x] P4-06 Diagnostics、Stats 及模块统计、SHOW QUERIES/KILL QUERY；合法空分组、分页、敏感文本隐藏、同会话查询身份再校验，双后端真实运行查询终止验证。
- [x] P4-07a 写入 point（结构化单点及 UTF-8 LP 文本/批量文件）：字段/Tag/时间戳校验、固定磁盘预览、逐批 HTTP 204 确认、部分失败/取消停止、明确库/RP 和覆盖风险、双后端真实验证与 MiniInflux 反斜杠防腐拦截。
  - [ ] P4-07b 更大流量导入、取消/断点续传与按行级错误、复杂类型和仅写 Token 的安全路径。
- [ ] P4-08 设置、主题、字号、语言/时区/epoch、历史与日志清理、关于、许可证信息，导入导出不泄露凭据。
  - [x] P4-08a 持久化主题、普通/完整查询超时、写入每批点数和超时、关于；原子保存与修订保护。
  - [ ] P4-08b 字号、语言/时区/epoch、历史和日志、原生真机验收。

## P5 全量验收、性能与发布准备
- [ ] P5-01 客户端协议、解析、转义、错误、取消、资源释放、新版连接导入导出及设置回归；确定支持矩阵。
- [ ] P5-02 独立 InfluxDB 1.12.3 + MiniInflux v0.11.0 实例集成：已有独立带认证 fixture、库/RP/测量/Series 管理、拒绝权限及精确值/时间戳回归；CQ 基本调度执行/删除、回填与 reader 拒绝已验证；真实 InfluxDB 用户/授权、MiniInflux Token、双后端诊断/统计与运行查询终止亦已验证；类型化单点及 LP 文件写入、时间戳与权限拒绝亦已验证；新增两真实后端 450 grouped rows + 第二语句、磁盘分页及完整 JSON/长表 CSV、跨批选择导出回归；复杂 CQ 等更多能力待补。
- [ ] P5-03 Windows 真机 UI 测试：空/慢/异常连接、切换、关闭、中文/DPI/RDP、键盘焦点、Tab、网格和编辑器大文本；默认只读与危险操作确认。
- [ ] P5-04 同机 WinForms vs AwAUI AOT 性能基准：冷启动、首屏、空闲内存、10万/100万行、峰值内存、滚动、取消、导出。项目目标（以实测确认）：冷启动和空闲内存降低；UI 批次更新 p95 ≤ 50ms，滚动交互不因全部数据重新渲染；取消输入到界面反馈 ≤ 200ms；完整导出吞吐不显著退化（同环境下降不超过 10%）；完整结果内存不随总行数无界增长。任何未达标项需说明并修复/调整。
- [ ] P5-05 Native AOT build gate：禁止新 IL3050 与自有代码 IL2026，第三方警告逐条解释并验证；检查依赖漏洞、许可证、原生动态库、Windows 10/11 x64 无 .NET 运行时机器。
- [ ] P5-06 发布准备：win-x64 AOT ZIP/必要原生依赖、SHA256、迁移说明、已知限制、旧版回退；仅用户指示时创建版本、Tag 和 Release。暂不发布 Linux/macOS/ARM64。
  - [x] P5-06a 候选 CI AOT ZIP、实际托管 Windows 主窗口启动/退出及 SHA256 独立验证；[上轮功能候选 artifact](https://github.com/liu4113231988/InfluxdbManager/actions/runs/51931397540/artifacts/17905562379) 非正式 Release；[新版布局候选 artifact](https://github.com/liu4113231988/InfluxdbManager/actions/runs/51933149543/artifacts/17905973249) 已通过 Windows CI 与独立 SHA256 验证，本轮更推荐 [02414ce 连接弹窗与工作台优化测试候选](https://github.com/liu4113231988/InfluxdbManager/actions/runs/51945210516/artifacts/17911321562)，已独立核验完整性；最新 [c7a1e93 对象右键/工具栏及删除弹窗候选](https://github.com/liu4113231988/InfluxdbManager/actions/runs/51948658954/artifacts/17912985094) 已通过两条 Windows CI 与独立校验。
  - [ ] P5-06b 实际 Windows 10/11 无运行时环境与交互验收、许可确认及正式 Release。

## 旧功能对照表（基线，未完成项不得隐藏）

| 旧实现 | 新任务 | 当前 |
|---|---|---|
| ConnectionDialog / ManageConnectionsDialog / AppForm 连接树 | P1-01–04 / P2-01–04 | 连接配置、会话与可收合分层对象浏览已实现；完整多分支树及真机待完成 |
| CreateDatabaseDialog、数据库右键命令 | P4-01 | 已迁移独立管理面板数据库创建/删除/刷新；右键整合后续 |
| MeasurementControl / SeriesControl / TagKeysControl / TagValuesControl / FieldKeysControl | P2-02 / P4-02 | 只读元数据已部分迁移；测量及其全部 Series 删除、标签等号筛选删除、库级及测量级分页已验证，复杂标签/完整 key 待补 |
| QueryControl / RequestControl / QueryResultsControl / ExtendedTabControl | P3-01–06 / P2-03 | 只读多语句、原生语法着色/补全、快捷键、历史、逻辑结果集与分页、选中/全量 CSV/JSON、磁盘、时间显示和当前批排序已实现；完整语法、通用写管理语句、多标签工作区待完善 |
| RetentionPolicyControl / RetentionPolicyDialog | P4-03 | 列表、创建/编辑/删除、默认策略已双后端验证；不支持的参数降级 |
| ContinuousQueryControl / CreateContinuousQueryDialog / BackFillDialog | P4-04 | 双后端基础 CQ/实际调度/回填已验证；任意/复杂定义待补 |
| InfluxDbUsersControl / CreateUserDialog / EditUserDialog / UserPasswordDialog / GrantPrivilegeDialog / EditPrivilegeDialog | P4-05 | 已迁移 InfluxDB 账户/权限及 MiniInflux 原生 Token 管理 |
| DiagnosticsControl / StatsControl / RunningQueriesControl | P4-06 | 已迁移诊断/模块统计/查询列表与明确 KILL |
| 设置及 AboutDialog | P1-03 / P4-08 | 新版连接导入导出、主题/超时和写入设置及关于已实现 |
| 点数据写入 API（旧 UI 未实现） | P4-07 | 单点、文本和 LP 批量文件导入已验证 |
| 可交互趋势图 | P3-07 | 新增 |

优先顺序：P0 基础门槛 → P1 连接 → P2 工作区/元数据 → P3 核心查询完整闭环 → P4 管理功能 → P5 验收。任何阶段发现数据安全或 AOT 阻断优先修复。已进行真实 InfluxDB 1.12.3、MiniInflux v0.11.0 分项隔离验证与 Windows CI；完整兼容矩阵、Windows 真机与正式版本仍待验收，不对外宣称产品已完成。

首版评估与预览/稳定版界限见 [FIRST_RELEASE_CHECKLIST](FIRST_RELEASE_CHECKLIST.md)。取消旧版配置迁移是明确范围调整，不列为发行阻塞。

- v1.0.0 后续用户验收反馈（P4-01 / P4-05 / P4-06）：修复子节点导致全服务器操作不可用、用户列表不自动加载、管理功能入口及小窗口可达性；已增加独立创建页和直接菜单入口，限定库连接的安全边界仍保留。Windows 用户实际验证待完成。

- P2-02 / P3-05（v1.0.0 后续）：完成元数据四类 200 行数据页分页、独立标签键选择页、当前页及全部 CSV/JSON 导出；双真实后端 205/206 项回归通过，MiniInflux 字段 OFFSET 不支持时按有界响应取页；录入 UI 回归、切换隔离及重复页保护。后续继续多查询标签、复杂 CQ/回填、完整 Series 条件和真机验收。

- P2-01 / P4（v1.0.0 后续）：查询工具栏移除对象管理入口，管理功能使用独立原生模态弹窗并保留底层查询工作区；920×660 长表单滚动、固定关闭按钮、后台执行阻止和删除确认回归通过。
