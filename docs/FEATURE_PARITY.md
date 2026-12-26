# 原系统功能完整对照

基线：[InfluxDBStudio bb31cee](https://github.com/liu4113231988/InfluxDBStudio/tree/bb31cee5462372f9cb944a7342c8363766881624)，按其 `Data/InfluxDbClient.cs` 的 36 个 abstract Task API（WriteAsync 三个重载分别计数）与实际界面入口整理。目标：旧程序实际可用功能尽量全部实现，在不降低数据安全、读写正确性与兼容性的情况下优化体验、性能并增加实用功能。不是机械移植旧实现；例如修正 ALTER RP 参数、全量结果复制、CSV 转义和 TLS 全局绕过问题。

**状态说明**：已验证 = 当前新实现的明确范围已通过自动化/真实 InfluxDB 测试，不等于全部真机验收；部分 = 有基本路径，尚有旧能力或验收缺口；待迁移 = 尚未实现，不能称为功能对齐。MiniInflux 和 Windows 真机验证另计，正式发行仅用户明确要求时进行。每轮同步本表、[迁移计划](MIGRATION_PLAN.md) 和 [进度](PROGRESS.md)。

## 旧客户端 API 逐项

| # | 旧 API | 对应任务 | 当前 |
|---:|---|---|---|
| 1 | GetDatabaseNamesAsync | P1/P2 | 部分，非限定库可查看（界面预览 200 项） |
| 2 | CreateDatabaseAsync | P4-01 | 待迁移 |
| 3 | DropDatabaseAsync | P4-01 | 待迁移 |
| 4 | GetRetentionPoliciesAsync | P2/P4-03 | 已验证只读列表；RP 详细编辑入口待补 |
| 5 | CreateRetentionPolicyAsync | P4-03 | 待迁移 |
| 6 | AlterRetentionPolicyAsync | P4-03 | 待迁移 |
| 7 | DropRetentionPolicyAsync | P4-03 | 待迁移 |
| 8 | GetMeasurementNamesAsync | P2-02 | 已验证指定库分页；RP 特定列表待补 |
| 9 | DropMeasurementAsync | P4-02 | 待迁移 |
| 10 | GetTagKeysAsync | P2-02/P4-02 | 部分，测点级最多 200 |
| 11 | GetTagValuesAsync | P2-02/P4-02 | 部分，指定 Tag 值最多 200 |
| 12 | GetFieldKeysAsync | P2-02/P4-02 | 部分，测点字段与类型最多 200 |
| 13 | GetSeriesNamesAsync | P2-02/P4-02 | 部分，指定测点最多 200，库级全量浏览待补 |
| 14 | DropSeriesAsync | P4-02 | 待迁移 |
| 15 | GetRunningQueriesAsync | P4-06 | 待迁移 |
| 16 | KillQueryAsync | P4-06/P3-04 | 待迁移（现有取消关闭本地 HTTP，不等于 KILL） |
| 17 | QueryAsync | P3 | 部分，单条只读 SELECT/SHOW、chunked、多 Series、磁盘页、完整导出已验证；POST/多语句/epoch 参数待补 |
| 18 | GetContinousQueriesAsync | P4-04 | 待迁移 |
| 19 | CreateContinuousQueryAsync | P4-04 | 待迁移 |
| 20 | DropContinuousQueryAsync | P4-04 | 待迁移 |
| 21 | BackfillAsync | P4-04 | 待迁移 |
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
- 所有数据库、RP、Measurement、Series、CQ、Backfill、用户/权限、诊断/统计/运行查询的管理窗口：按 P4 逐项实现，变更操作必须确认且在真实隔离环境验证。
- 设置、旧配置导入导出、关于：待补。
- 增强功能：完整流式 CSV/JSON、高精度值、磁盘分页、有界内存、趋势图、点写入 UI、AOT 与更好的 UI 响应；保留所有旧功能目标，不以增强替代遗漏模块。
