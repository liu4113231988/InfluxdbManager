# 原系统功能完整对照

基线：[InfluxDBStudio bb31cee](https://github.com/liu4113231988/InfluxDBStudio/tree/bb31cee5462372f9cb944a7342c8363766881624)，按其 `Data/InfluxDbClient.cs` 的 36 个 abstract Task API（WriteAsync 三个重载分别计数）与实际界面入口整理。目标：旧程序实际可用功能尽量全部实现，在不降低数据安全、读写正确性与兼容性的情况下优化体验、性能并增加实用功能。不是机械移植旧实现；例如修正 ALTER RP 参数、全量结果复制、CSV 转义和 TLS 全局绕过问题。

**状态说明**：已验证 = 当前新实现的明确范围已通过自动化/真实 InfluxDB 测试，不等于全部真机验收；部分 = 有基本路径，尚有旧能力或验收缺口；待迁移 = 尚未实现，不能称为功能对齐。MiniInflux 和 Windows 真机验证另计，正式发行仅用户明确要求时进行。每轮同步本表、[迁移计划](MIGRATION_PLAN.md) 和 [进度](PROGRESS.md)。

## 旧客户端 API 逐项

| # | 旧 API | 对应任务 | 当前 |
|---:|---|---|---|
| 1 | GetDatabaseNamesAsync | P1/P2 | 已验证；刷新加载有界完整名单，树仅渲染前 200 个匹配项，可筛选定位其余库 |
| 2 | CreateDatabaseAsync | P4-01 | 已验证，两后端真实隔离实例创建/刷新；限定库连接禁止 |
| 3 | DropDatabaseAsync | P4-01 | 已验证，选中数据库、完整目标名二次确认、POST、刷新 |
| 4 | GetRetentionPoliciesAsync | P2/P4-03 | 已验证列表与详细编辑入口 |
| 5 | CreateRetentionPolicyAsync | P4-03 | 已验证，时长/默认项；InfluxDB 支持副本/分片参数，MiniInflux 降级 |
| 6 | AlterRetentionPolicyAsync | P4-03 | 已验证，先展示目标与 SQL，输入策略名确认可能的数据过期风险 |
| 7 | DropRetentionPolicyAsync | P4-03 | 已验证，明确目标及确认 |
| 8 | GetMeasurementNamesAsync | P2-02 | 已验证指定库分页；RP 特定列表待补 |
| 9 | DropMeasurementAsync | P4-02 | 已验证，明确库与测点，删除后清除旧结果/刷新 |
| 10 | GetTagKeysAsync | P2-02/P4-02 | 部分，测点级最多 200 |
| 11 | GetTagValuesAsync | P2-02/P4-02 | 部分，指定 Tag 值最多 200 |
| 12 | GetFieldKeysAsync | P2-02/P4-02 | 部分，测点字段与类型最多 200 |
| 13 | GetSeriesNamesAsync | P2-02/P4-02 | 已验证库级/测点级分页，等号标签 AND 筛选（每页 200）；非快照，变化时重新加载 |
| 14 | DropSeriesAsync | P4-02 | 已验证指定测点全部或显式标签等号 AND 匹配的 Series（跨 RP）；复杂转义/单独 Series 键匹配待补；不提供无目标的库级删除 |
| 15 | GetRunningQueriesAsync | P4-06 | 待迁移 |
| 16 | KillQueryAsync | P4-06/P3-04 | 待迁移（现有取消关闭本地 HTTP，不等于 KILL） |
| 17 | QueryAsync | P3 | 部分，单条只读 SELECT/SHOW、chunked、多 Series、磁盘页、完整导出已验证；POST/多语句/epoch 参数待补 |
| 18 | GetContinousQueriesAsync | P4-04 | 已验证非限定连接中当前库 CQ 列表、DDL 查看/复制，兼容两后端结果结构 |
| 19 | CreateContinuousQueryAsync | P4-04 | 部分：单 Field 聚合、时间桶、全部 Tags、明确源/目标 RP、RESAMPLE EVERY/FOR、真实调度已验证；多 Field/任意 SELECT INTO 待补 |
| 20 | DropContinuousQueryAsync | P4-04 | 已验证非限定连接所选 CQ 删除、检查重复/已不存在和目标名确认 |
| 21 | BackfillAsync | P4-04 | 部分：单 Field 同库明确 RP 的聚合回填、UTC 半开区间及只读预览、POST 行数已验证；旧 CQ 任意定义/多 Field 等待补 |
| 22 | WriteAsync（measurement 参数重载） | P4-07 | 旧 API 有、旧 UI 不完整；计划实现写入 UI 与协议 |
| 23 | WriteAsync（单 point） | P4-07 | 同上 |
| 24 | WriteAsync（批量 points） | P4-07 | 同上 |
| 25 | PingAsync | P1-02 | 已验证 |
| 26 | GetDiagnosticsAsync | P4-06 | 待迁移 |
| 27 | GetStatsAsync | P4-06 | 待迁移 |
| 28 | GetUsersAsync | P4-05 | 待迁移 |
| 29 | CreateUserAsync | P4-05 | 待迁移 |
| 30 | DropUserAsync | P4-05 | 待迁移 |
| 31 | SetPasswordAsync | P4-05 | 待迁移 |
| 32 | GetPrivilegesAsync | P4-05 | 待迁移 |
| 33 | GrantAdministratorAsync | P4-05 | 待迁移 |
| 34 | RevokeAdministratorAsync | P4-05 | 待迁移 |
| 35 | GrantPrivilegeAsync | P4-05 | 待迁移 |
| 36 | RevokePrivilegeAsync | P4-05 | 待迁移 |

## 原界面与新增项

- 连接配置、CRUD、探测、多个连接会话：核心已迁移；旧配置导入、加密凭据、真机交互待补。
- 主界面树、查询标签、窗口布局：初步左侧对象浏览和独立会话结果；完整多级对象树、右键命令、多查询标签、分割/布局待补。
- QueryControl/QueryResultsControl：现有只读编辑、流式预览、完整磁盘分页及三种导出；完整 InfluxQL 编辑器、语法安全的多语句/写语句、排序、历史/日志、旧格式兼容待补。
- 数据库、RP、测点删除及明确测点全部 Series 删除：独立管理界面、目标/DDL 确认，删除及 ALTER 需输入完整对象名；两后端隔离验证。库级及测点级 Series 分页、显式标签等号筛选/删除、CQ 列表/定义/创建/删除及常见聚合回填已迁移基本路径。复杂 Series/查询定义与用户/权限、诊断/统计/运行查询仍按 P4 推进。
- 设置、旧配置导入导出、关于：待补。
- 增强功能：完整流式 CSV/JSON、高精度值、磁盘分页、有界内存、趋势图、点写入 UI、AOT 与更好的 UI 响应；保留所有旧功能目标，不以增强替代遗漏模块。

## 后端能力边界（2026-12-26）
- InfluxDB 1.12.3：Basic 认证；本轮数据库、RP（含 shardGroupDuration 和 replication 参数）、测点/Series 管理真实隔离验证。
- MiniInflux v0.11.0：显式后端选择及 Bearer 命名 Token（不保存密钥）；数据库、RP 时长与默认项、测点/Series 管理已验证。该版本 RP parser/executor 不支持单独配置分片组时长和副本数，旧写法可能悄悄忽略这些选项及 DEFAULT，故界面禁用，Core 对未知后端先检查只读 RP 结构后才允许高级参数。并非依据 Ping 版本或登录推断权限。
- MiniInflux 配置管理员及命名 Token（read/write/all）不同于 InfluxDB 的运行时用户 CRUD、改密与按库授权。用户管理需以后按能力区分；不承诺兼容不支持的服务器功能。
- 为防止不同解析器将引号转义、逗号、正则、WHERE 等歧义目标解释为其他对象，当前管理 API 保守拒绝这些名称，读查询不受此限制。后续精确 Series/复杂名称支持必须以真实双后端测试为前提。

### Series / CQ / Backfill 验收范围
- 库级 Series 仅浏览，不允许无测点删除；筛选删除要求已选测点及至少一个字面 Tag 等号条件（界面最多两个 AND，Core 最多八个），执行前再验证 Tag Key 和至少一项匹配。删除所有符合条件的 Series，不等于只删除所见页面或保证只匹配一个 Series；跨 RP，同一条件中新到的数据也可能被删除。拒绝解析器歧义字符，复杂转义后续处理。
- CQ 列表兼容 InfluxDB 每库 series 与 MiniInflux 显式 database 列，当前库显示/复制原定义，非限定连接才允许（不通过限定库泄露服务器列表）。类型化创建/删除：同一数据库、明确源/目标 RP，一项 MEAN/SUM/MIN/MAX/COUNT/FIRST/LAST 聚合、所有标签、时间桶、可选 RESAMPLE；真实两后端验证 MEAN 调度执行、重复名阻止和删除。其余聚合及复杂 CQ 语法未做全量实库验收。
- 回填只读样本预览（最多 10 Series × 20 行），修改表单即作废；UTC 整桶、开始含/结束不含，最多 31 天/10000 桶，显式目标名确认写入。同时间/Tag/Field 可能覆盖，不能承诺幂等或完整事务；服务器报告写入数如实显示，网络失败不自动重试。任意旧 CQ 定义复用/多 Field、偏移/时区等尚未迁移。
