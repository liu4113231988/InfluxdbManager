# 原系统功能完整对照

基线：[InfluxDBStudio bb31cee](https://github.com/liu4113231988/InfluxDBStudio/tree/bb31cee5462372f9cb944a7342c8363766881624)，按其 `Data/InfluxDbClient.cs` 的 36 个 abstract Task API（WriteAsync 三个重载分别计数）与实际界面入口整理。目标：旧程序实际可用功能尽量全部实现，在不降低数据安全、读写正确性与兼容性的情况下优化体验、性能并增加实用功能。不是机械移植旧实现；例如修正 ALTER RP 参数、全量结果复制、CSV 转义和 TLS 全局绕过问题。

**状态说明**：已验证 = 当前新实现的明确范围已通过自动化/真实 InfluxDB 测试，不等于全部真机验收；部分 = 有基本路径，尚有旧能力或验收缺口；待迁移 = 尚未实现，不能称为功能对齐。MiniInflux 和 Windows 真机验证另计，正式发行仅用户明确要求时进行。每轮同步本表、[迁移计划](MIGRATION_PLAN.md) 和 [进度](PROGRESS.md)。

## 旧客户端 API 逐项

| # | 旧 API | 对应任务 | 当前 |
|---:|---|---|---|
| 1 | GetDatabaseNamesAsync | P1/P2 | 已验证；刷新加载有界完整名单，树仅渲染前 200 个匹配项，可筛选定位其余库 |
| 2 | CreateDatabaseAsync | P4-01 | 已验证，两后端真实隔离实例创建/刷新；限定库连接禁止 |
| 3 | DropDatabaseAsync | P4-01 | 已验证，选中数据库、显示完整目标名的二次弹窗确认、POST、刷新 |
| 4 | GetRetentionPoliciesAsync | P2/P4-03 | 已验证列表与详细编辑入口 |
| 5 | CreateRetentionPolicyAsync | P4-03 | 已验证，时长/默认项；InfluxDB 支持副本/分片参数，MiniInflux 降级 |
| 6 | AlterRetentionPolicyAsync | P4-03 | 已验证，先展示目标与 SQL，输入策略名确认可能的数据过期风险 |
| 7 | DropRetentionPolicyAsync | P4-03 | 已验证，明确目标及确认 |
| 8 | GetMeasurementNamesAsync | P2-02 | 已验证指定库分页；RP 特定列表待补 |
| 9 | DropMeasurementAsync | P4-02 | 已验证，明确库与测量，删除后清除旧结果/刷新 |
| 10 | GetTagKeysAsync | P2-02/P4-02 | 已验证，测量级服务端每页 200，独立标签键翻页 |
| 11 | GetTagValuesAsync | P2-02/P4-02 | 已验证，指定 Tag 值每页 200，独立翻页 |
| 12 | GetFieldKeysAsync | P2-02/P4-02 | 已验证，测量字段与类型分页；MiniInflux 字段列表有界本地分页 |
| 13 | GetSeriesNamesAsync | P2-02/P4-02 | 已验证库级/测量级分页，右侧元数据结果直接翻页、等号标签 AND 筛选（每页 200）；非快照，变化时重新加载 |
| 14 | DropSeriesAsync | P4-02 | 已验证指定测量全部或显式标签等号 AND 匹配的 Series（跨 RP）；复杂转义/单独 Series 键匹配待补；不提供无目标的库级删除 |
| 15 | GetRunningQueriesAsync | P4-06 | 已验证双后端 SHOW QUERIES、ID/库/主机/状态/耗时快照、筛选与敏感文本隐藏 |
| 16 | KillQueryAsync | P4-06/P3-04 | 已验证双后端真实运行查询终止；同会话、ID 确认、再验证指纹与耗时，过期/变化拒绝 |
| 17 | QueryAsync | P3 | 部分，只读文档/选中/当前、多语句逐条 GET、chunked、多 Series、磁盘页、完整和选中行导出已验证；任意 POST、复杂语法与 epoch 请求参数待补 |
| 18 | GetContinousQueriesAsync | P4-04 | 已验证非限定连接中当前库 CQ 列表、DDL 查看/复制，兼容两后端结果结构 |
| 19 | CreateContinuousQueryAsync | P4-04 | 部分：单 Field 聚合、时间桶、全部 Tags、明确源/目标 RP、RESAMPLE EVERY/FOR、真实调度已验证；多 Field/任意 SELECT INTO 待补 |
| 20 | DropContinuousQueryAsync | P4-04 | 已验证非限定连接所选 CQ 删除、检查重复/已不存在和目标名确认 |
| 21 | BackfillAsync | P4-04 | 部分：单 Field 同库明确 RP 的聚合回填、UTC 半开区间及只读预览、POST 行数已验证；旧 CQ 任意定义/多 Field 等待补 |
| 22 | WriteAsync（measurement 参数重载） | P4-07 | 已验证显式库/RP/测量、结构化点生成和精度校验、POST 写入 |
| 23 | WriteAsync（单 point） | P4-07 | 已验证整数/浮点/布尔/字符串、Tag、epoch 与确认 |
| 24 | WriteAsync（批量 points） | P4-07 | 已验证 UTF-8 LP 文本/文件预检、磁盘固定快照、分批写入、部分失败停止 |
| 25 | PingAsync | P1-02 | 已验证 |
| 26 | GetDiagnosticsAsync | P4-06 | 已验证双后端诊断分组、合法空分组、分页显示与敏感值隐藏 |
| 27 | GetStatsAsync | P4-06 | 已验证双后端统计、结果分组/Tag/行列分页、模块筛选（runtime 与 MiniInflux 测量） |
| 28 | GetUsersAsync | P4-05 | 已验证 InfluxDB 用户及管理员标志；MiniInflux 显式替换为命名 Token 列表 |
| 29 | CreateUserAsync | P4-05 | 已验证 InfluxDB 新用户/管理员选项、密码保密；MiniInflux 提供创建 read/write/all Token |
| 30 | DropUserAsync | P4-05 | 已验证 InfluxDB 删除及当前/最后管理员保护，MiniInflux 撤销命名 Token |
| 31 | SetPasswordAsync | P4-05 | 已验证 InfluxDB 转义密码、修改后新/旧密码验证；MiniInflux 不支持运行时改密 |
| 32 | GetPrivilegesAsync | P4-05 | 已验证 InfluxDB 按库权限列表，MiniInflux 显示 Token 权限等级 |
| 33 | GrantAdministratorAsync | P4-05 | 已验证 InfluxDB 授予管理员，MiniInflux 不提供该 API |
| 34 | RevokeAdministratorAsync | P4-05 | 已验证 InfluxDB 撤销管理员；保护当前/最后管理员 |
| 35 | GrantPrivilegeAsync | P4-05 | 已验证 InfluxDB READ/WRITE/ALL 库级授权，MiniInflux 不支持按库授权 |
| 36 | RevokePrivilegeAsync | P4-05 | 已验证 InfluxDB READ/WRITE/ALL 库级撤销，MiniInflux 不支持按库授权 |

## 原界面与新增项

- 连接配置、CRUD、探测、多个连接会话：核心已迁移；新版连接导入/导出已验证，明确取消旧版配置迁移（2026-12-26 用户要求）；连接密码/Token 采用 Windows DPAPI 当前用户加密持久化，导出不含密钥；真机交互待补。
- 主界面树、查询标签、窗口布局：顶部真正下拉菜单、统一 SVG 图标紧凑工具栏、独立模态连接列表与主机/端口/SSL 设置（保留完整 URL、独立 Ping/Test），左侧活动连接/数据库/测量自动只读加载及可收合对象导航、右上编辑器/右下结果与双向拖动分割、独立会话结果及状态栏，实绘与指针回归通过；三类对象右键与上下文图标工具栏已实现并软实绘；完整多分支树、多查询标签及 Windows 真机仍待验收。
- QueryControl/QueryResultsControl：原生 TextArea 内联语法着色、Ctrl+Enter/Ctrl+Space/Ctrl+/、安全格式化、搜索替换、撤销/重做、本会话历史、选中/当前/全部只读语句、默认完整磁盘读取、逻辑结果集分页及显式流式快速预览、跨批次选中行 CSV/JSON、当前批稳定精确排序、时间显示和长值预览已验证。完整语法解析、通用写 SQL、同步行号栏、持久历史及复杂语法仍待补。
- 数据库、RP、测量删除及明确测量全部 Series 删除：独立管理界面、目标/DDL 确认，删除为二次弹窗确认（不输入名称），ALTER 仍需输入完整对象名；两后端隔离验证。库级及测量级 Series 分页、显式标签等号筛选/删除、CQ 列表/定义/创建/删除及常见聚合回填已迁移基本路径。复杂 Series/查询定义仍按 P4 推进；用户/权限（MiniInflux 命名 Token）、诊断、统计、运行查询及 KILL 已完成双后端适配与真实隔离验证。
- 系统设置（主题、超时、写入批次/超时）、新版连接导入/导出和关于已实现；语言/时区、历史/日志、真机交互待补。
- 增强功能：完整流式 CSV/JSON、高精度值、磁盘分页、有界内存、趋势图、点写入 UI、AOT 与更好的 UI 响应；保留所有旧功能目标，不以增强替代遗漏模块。

## 后端能力边界（2026-12-26）
- InfluxDB 1.12.3：Basic 认证；本轮数据库、RP（含 shardGroupDuration 和 replication 参数）、测量/Series 管理真实隔离验证。
- MiniInflux v0.11.0：显式后端选择及 Bearer 命名 Token（保存连接时使用本机 DPAPI 加密）；数据库、RP 时长与默认项、测量/Series 管理已验证。该版本 RP parser/executor 不支持单独配置分片组时长和副本数，旧写法可能悄悄忽略这些选项及 DEFAULT，故界面禁用，Core 对未知后端先检查只读 RP 结构后才允许高级参数。并非依据 Ping 版本或登录推断权限。
- MiniInflux 配置管理员及命名 Token（read/write/all）不同于 InfluxDB 的运行时用户 CRUD、改密与按库授权。已按显式后端区分用户与 Token 管理；不承诺兼容不支持的服务器功能。
- 为防止不同解析器将引号转义、逗号、正则、WHERE 等歧义目标解释为其他对象，当前管理 API 保守拒绝这些名称，读查询不受此限制。后续精确 Series/复杂名称支持必须以真实双后端测试为前提。

### Series / CQ / Backfill 验收范围
- 库级 Series 仅浏览，不允许无测量删除；筛选删除要求已选测量及至少一个字面 Tag 等号条件（界面最多两个 AND，Core 最多八个），执行前再验证 Tag Key 和至少一项匹配。删除所有符合条件的 Series，不等于只删除所见页面或保证只匹配一个 Series；跨 RP，同一条件中新到的数据也可能被删除。拒绝解析器歧义字符，复杂转义后续处理。
- CQ 列表兼容 InfluxDB 每库 series 与 MiniInflux 显式 database 列，当前库显示/复制原定义，非限定连接才允许（不通过限定库泄露服务器列表）。类型化创建/删除：同一数据库、明确源/目标 RP，一项 MEAN/SUM/MIN/MAX/COUNT/FIRST/LAST 聚合、所有标签、时间桶、可选 RESAMPLE；真实两后端验证 MEAN 调度执行、重复名阻止和删除。其余聚合及复杂 CQ 语法未做全量实库验收。
- 回填只读样本预览（最多 10 Series × 20 行），修改表单即作废；UTC 整桶、开始含/结束不含，最多 31 天/10000 桶，显式目标名确认写入。同时间/Tag/Field 可能覆盖，不能承诺幂等或完整事务；服务器报告写入数如实显示，网络失败不自动重试。任意旧 CQ 定义复用/多 Field、偏移/时区等尚未迁移。

### 服务器权限及运维验收边界
- InfluxDB 1.12.3 支持用户创建/删除/改密、管理员授予撤销及 READ/WRITE/ALL 按库授权撤销。MiniInflux v0.11.0 使用命名 read/write/all Token（新建、列表、撤销）；不将原生用户权限体系伪装成可用。服务器级管理仅非限定库连接开放，实际服务端鉴权仍为最终判据。禁止删除当前用户/最后管理员、撤销其管理员权限及撤销当前使用的 MiniInflux Token（前缀检查）。
- 密码需两次输入、目标名确认，生成真实 POST 时才使用密码，错误不回显原始服务端文本；不存入项目、配置、管理命令描述。新 Token 仅当次返回，默认隐藏、可明确展示/复制/清除，切换会话清除；不可从列表找回明文。内存字符串释放不等于安全擦除，HTTP 认证需明确许可。用户/Token 名称采用安全字面子集，复杂名待补。
- SHOW DIAGNOSTICS / SHOW STATS / 模块统计允许合法无名及空分组；保留标签分组、分页显示和数值，可能含秘密的列/键隐藏。运行查询按服务器当前快照显示，KILL 强制目标 ID 确认、同客户端与 30 秒有效期、重新比对 ID/查询指纹/数据库/主机/运行时长。两真实后端均观察并终止实际流式查询，消失后复核。无法保证服务器外部并发或重启时的原子 compare-and-kill，目标变化/完成则拒绝，不自动重试。

### 写入及新版配置导入/导出
- 结构化单点经类型化生成 LP；原始 UTF-8 LP 文件/文本预检，所有数据验证完成才开放确认。文件最多 256 MiB、200 万点、每行 64 Ki 字符；临时文件固定已验证快照，每批最多 5000 点或 4 MiB。必须明确库/RP 且以读元数据验证存在，不会默默建库/RP；支持 ns/us/ms/s、Int64、浮点、布尔、字符串。服务端相同时间/Tag/Field 可能覆盖，成功计数是服务端确认点数而非新增唯一数据数。
- 已实测 MiniInflux v0.11.0 会丢弃字面反斜杠。本客户端对明确 MiniInflux 或无法确认兼容 RP 元数据的目标预先拒绝含该字符的完整计划，不发送任何批次。普通转义逗号、引号、Unicode、纳秒和微秒已真实双后端验证。暂不支持 unsigned 字段、复杂非通用 LP 语法或 write-only token 元数据无法核实的写入。
- 新版导出格式 InfluxdbManager.connections.v1。只导出保存的非秘密连接信息；已有文件不覆盖；导入严格版本/字段/大小校验、预览、明确合并，重复跳过、同名不同配置自动重命名，现有 ID/配置不动。用户明确取消旧版配置迁移。

### 首版候选编辑器与结果增强
- 文档最多 64 Ki 字符，最多 16 条 SELECT/SHOW，每条不超过 8192 字符。词法分割引号/正则/注释，统一外部空白后全部先做只读校验，再依次明确 GET；不同 statement_id 保留到预览、磁盘和导出。限定库拒绝跨库及全局 SHOW。MiniInflux 0.11 的 SELECT INTO 检测不尊重引号，故兼容安全门槛拒绝引号内歧义 INTO，限定库拒绝歧义转义标识符。任意写 SQL 仍不开放，数据与管理变更使用专用确认入口。
- 原生多行输入内联语法颜色、行/列状态、格式化、注释/取消、撤销/重做、搜索/替换、Ctrl+Space 上下文候选、Ctrl+Enter 选中/当前与 Ctrl+Shift+Enter 全部。字段/Tag 只用本会话匹配测量元数据，显式补全可加载未缓存元数据，迟到响应不跨会话。历史/撤销有界且内存独立，不默认持久化查询文本。仍不是全语法 IDE、无同步滚动行号栏和任意写查询。
- 可在结果区设每页 100–100000 条（默认 200），独立于分块，虚拟列表滚动窗口（普通屏 25 行，自适应且有界）；结果集按语句、Measurement、完整 Tag 与列结构归组，行号连续，物理分块仅作内部分页，无重复结果标签；结果行号选择跨 Stream/磁盘页保留；选中行复制 CSV/JSON 或流式导出（完整保留重名列、NULL/缺失和原时戳；异构结构请用 JSON/长表 CSV），选中上限 10000 行、剪贴板额外限制 2 MiB。当前加载区排序仅改变显示顺序（精确数值比较），选中行身份和导出原顺序不变；列宽按标题估算、长值只读预览及复制原值。Time 列可显示原始、UTC、本地、Epoch ns/ms，保留纳秒精度，显示不修改实际数据。

- v1.0.0：普通结果导出读取当前已捕获结果缓存；预览导出仅限已有预览行，不再隐式重新执行其它 SQL。直接完整查询导出单独标注。宽 CSV 加入语句编号及前导不可见字符公式保护，原始 JSON 不改变。

### v1.0.0 后续用户反馈
- 创建数据库及用户/命名 Token 管理不再依赖选中连接根节点：工具栏解析所属连接，数据库菜单提供独立入口，用户页自动读取实际列表；保留策略管理和服务器运维也可直接打开。限定库连接继续保持范围约束，连接编辑器明确标注该字段并说明留空才开放服务器级管理。新建数据库成功后刷新树并返回查询。管理页面采用有界列表/非压缩可滚动表单，新增小窗口实绘与请求回归。

### 元数据分页与导出（v1.0.0 后续）
- 字段、标签键、标签值、测量 Series 均可按 200 条数据页继续查看，单次界面渲染窗口仍为 25 行 × 6 列。标签值页面的标签键选择器独立分页，切换测量、标签键页或标签键会清除不再对应的旧值；行号连续。明确区别当前数据页与界面行窗口。
- InfluxDB 1.12.3 四类均支持 OFFSET；MiniInflux 0.11.0 的 SHOW FIELD KEYS 忽略 LIMIT/OFFSET，故该后端字段读取使用无 LIMIT 的单次有界响应（8 MiB）取本地 200 行窗口，超限明确失败，不假装加载完整。其它三类使用服务端 OFFSET。双后端实际 205 字段、206 标签键、205 标签值和 Series，无重复、无遗漏，空尾页与作用域隔离已验证。
- 元数据页可不重新查询导出当前完整数据页 CSV，或从第一页重新读取全部 CSV/JSON（最多 4 万行和 8 Mi 字符，超限/重复页/列结构变化/失败原文件保留；非事务快照，运行中元数据变化请重新读取）。保留策略也支持导出。UI 自动回归覆盖第二页及切换测量、标签键独立翻页、原始值导出、重复页保护；Windows 真机操作待验收。

- 用户反馈：查询区已去除对象管理按钮，原有管理入口集中顶部菜单/主工具栏/对象树右键并通过独立弹窗处理。小窗口滚动、固定关闭按钮、查询结果保留、删除确认和变更中关闭保护均有软件实绘或 UI 测试；实际 Windows 桌面验收待用户验证。
