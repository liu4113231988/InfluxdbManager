# 架构及技术约束

## 选型

- .NET 10 LTS（net10.0），Windows x64 Native AOT；不回退至 WPF/WinForms/WebView，也不引入额外运行时。
- AwAUI 0.3.24 固定版本，Fluent/CSS，纯 C# UI。原因：该版本 AwAUI.Markup 生成器引用 Roslyn 5.12，.NET 10 SDK 10.0.405/Roslyn 5.9 不兼容。暂不添加 .awaui / 反射依赖；升级必须有明确收益和 AOT 回归。
- 主工作台采用 AwAUI 原生 DropDownButton/MenuFlyoutItem、ContextMenu/MenuItem、ToolTip、DialogHost、GridSplitter、自有通用 SVG 矢量图标和有界层级对象行；保存连接与活动连接分离，主机/端口/SSL 编辑映射至原完整 HTTP(S) URL，Ping 不发送认证，Test 与自动只读元数据加载绑定目标会话，不将整个查询区放入长滚动表单。会话/数据库/测量展开状态与查询结果独立；查询编辑器与结果表格独立增缩，原生分割拖动受控比例；表格按逻辑页构建虚拟滚动范围（10 万行约 280 万 DIP），仅渲染可见窗口和少量相邻行（常规屏 25 行 × 6 列，特大窗口最多 128 行），固定列头；查询结果每页记录数可以从 100 到 100000（默认 200），不等于渲染数量；Measurement 统一称测量，不与单个数据点混用。
- 数据表格采用显式列、强类型取值委托及虚拟化；AwAUI DataGrid 0.3.24 自身声明 IsAotCompatible=false，自动列及字符串绑定路径依赖反射。接入前逐路径验证，记录上游警告；不得全局屏蔽 IL2026/IL3050。
- InfluxQL 编辑器独立词法模块，原生 TextArea.HighlightSpans 内联语法着色、按需上下文补全、快捷键、选择、历史和撤销；IME 组合期间不处理编辑快捷键。文档/单语句/语句数有界，全批次先校验、去除确认为注释的文本、统一外部空白，各语句 GET 且结果带 statement_id。对 MiniInflux 解析器有歧义的 INTO 和限定库标识符转义 fail closed，不开放任意写 SQL。

## 分层与目标目录

```
src/
  InfluxdbManager.App/       # Windows 桌面、页面/组件、主题与发布配置
  InfluxdbManager.Core/      # 连接模型、HTTP/协议、元数据、查询、导出、应用状态
tests/
  InfluxdbManager.SmokeTests/ # 无数据库的基础烟测
  (后续) InfluxdbManager.Core.Tests/
  (后续) InfluxdbManager.IntegrationTests/
  (后续) InfluxdbManager.UiTests/
docs/
  ARCHITECTURE.md
  MIGRATION_PLAN.md
  PROGRESS.md
```

Core 不依赖 UI；UI 将 I/O 和解析交给 Core，主线程只发布批次结果。按实际规模再拆分子项目，不引入运行时程序集扫描/动态代理。JSON 使用 System.Text.Json 源生成；动态查询单元采用可辨识的 JSON 类型而非统一 double 或字符串。

## 数据访问、安全和性能

- 独立 InfluxDB HTTP API 客户端：复用 HttpClient；仅读取明确只读请求使用 GET；管理变更及写入使用 POST；/ping、/query、/write。认证信息不拼 URL、不打印响应中的秘密。支持明确地址/端口/反向代理 base path、认证与超时、取消；默认验证 TLS，若允许自签证书则限定当前连接，绝不使用全局证书绕过。
- 查询请求绑定快照：连接、库、RP、文本、epoch；取消、切换和关闭时禁止旧响应覆盖当前标签。HTTP 200 内的 result/error、部分失败、空结果、分组、缺失字段、多个 statement 单独展示；不吞异常。
- 使用 ResponseHeadersRead + chunked=true 流式解码；设置响应行数、批次、字节限制，默认执行完整写入临时磁盘缓存（每结果 512 MiB、10 万物理页、进程 1 GiB）；按语句、Measurement、完整 Tag 集合及有序列结构建立有界逻辑索引（不缓存行，仅页映射与身份，最大身份字符 16 Mi），同一结果集连续行号、页码跳转；仅不同逻辑结果集切换，网络分块不作标签。逻辑页与物理缓存块无关，页码按逻辑总行数计算，跨页、跳行、滚轮与滚动条拖动时对每组行偏移二分定位，按需读取邻近缓存块，最多 8 Mi 个字符/15 万单元的解码窗口（单块自身受 Core 上限保护），快速滚动合并为最后目标，不重查数据库；选择本逻辑页最多 10000 行，排序仅当前已加载块与所在逻辑页的交集。查询耗时与结果会话绑定，后续浏览不会覆盖；含网络、解析、缓存读取，不是服务端单独执行时间。显式快速预览仍有上限。失败/取消不提交不完整磁盘缓存；完整导出从既有缓存读取不重复查询。禁止结果全量复制、每行创建控件、重复 JSON 序列化和无界内存。64 位数值/时戳、标签、null 与空字符串保真。
- 所有危险操作：明确实际目标，预览语句、二次操作确认与权限判断；迁移旧程序错误而非照搬。管理命令仅可由强类型工厂构造，使用 POST；歧义目标名保守拒绝。删除使用显示完整目标、命令及不可逆风险的二次模态弹窗，取消/关闭不发送；ALTER 等非删除高风险操作仍须完整目标名确认；失败或响应丢失不可自动重试，刷新核对实际状态。MiniInflux 显式后端选择及 Bearer Token，连接密钥通过当前 Windows 用户 DPAPI 加密保存；不根据 Ping 猜测能力。高级 RP 参数只读预检，MiniInflux v0.11.0 明确禁用不支持的副本/分片设置。Series 删除只接受明确测量和受限标签等号条件，预检已有 Tag/匹配项；CQ 与回填为类型化单 Field 聚合，禁止同源目标反馈、跨库、任意写 SQL；回填完整历史桶、有界范围、只读预览后重新确认。CQ 服务器级列表仅非限定连接可读并按选定库过滤。服务器用户/授权与 MiniInflux 命名 Token 单独能力入口，仅非限定连接使用；密码不进入确认描述，Token 明文仅创建时暂存。诊断/统计保留标签和数值并隐藏敏感字段，KILL 须同客户端、短时快照、确认 ID 和重新比较运行查询身份，非原子控制因此不承诺并发下绝对一致。
- 配置独立目录，版本化、原子保存，配置 v2 支持读取 v1，连接密码/Token 使用 Windows DPAPI CurrentUser 加密后和连接原子保存；认证密文绑定连接 ID、服务地址、用户名、后端、认证模式及 HTTP 明文许可。修改身份清空原凭据；复制、导入导出不携带密钥或 HTTP 许可。无法解密时提示重新输入，禁止静默覆盖。仅新版连接归档导入、导出，严格格式、预览合并与冲突重命名，不迁移旧配置、不覆盖原文件。日志默认脱敏；不把连接密码、真实查询内容或客户数据加入 Git/CI。
- 性能以实际可重复实验为准：同一 Windows 机器、服务端/数据/网络一致、JIT 预热和冷启动分别记录，比较旧 WinForms 与新 AOT，报告 p50/p95、峰值私有内存、吞吐、UI 帧停顿、取消延迟。早先 Linux 离屏试验不能代替 Windows 或真实库的结果。

参考： [AwAUI v0.3.24](https://github.com/AwAUI/AwAUI/releases/tag/v0.3.24)、[Native AOT](https://awaui.com/docs/native-aot)、[InfluxDB 1.x HTTP API](https://docs.influxdata.com/influxdb/v1/tools/api/)。

- Line Protocol：结构化点或 UTF-8 文件/文本先完全校验并固定临时磁盘计划，字节/点数/行长有界，逐批 POST 固定数据库与 RP。只接受 /write 的 HTTP 204，失败批次可能部分成功或未知；不重试、不伪称新增唯一点数。MiniInflux 0.11.0 字面反斜杠会被错误丢弃，无法验证兼容时预先拒绝含该字符的计划。

- 所选行以固定批次及物理行号标识，跨批次选择/导出原值，当前批排序和时区/Epoch 展示仅改显示、不改原始值及导出顺序。剪贴板有点数/字符/字节限额，大结果走磁盘导出。

- 对象右键以类型化连接/库/测量身份捕获，打开仅高亮不改变查询目标，执行前重验会话/限定库/已加载对象；元数据视图独立于查询数据及磁盘缓存，有界显示；删除/回填走原确认和预检。

- 默认导出已显示结果：完整缓存导出实际已读取全量；预览仅导出已读取部分（不隐式重查）；直接重查编辑器全部语句的完整导出是明确独立操作。宽 CSV 同时保留 __statement_id / 批次 / 行内顺序，防公式前缀包括前导不可见格式字符；JSON 与长表 CSV 用于完整原值保真。
