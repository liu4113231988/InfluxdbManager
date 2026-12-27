# 首版发布候选门槛

用户确认不迁移 InfluxDBStudio 旧连接配置，仅支持 InfluxdbManager 新版连接归档导入/导出。用户已明确授权 v1.0.0 首次正式 GitHub Release，定位 Windows x64 Native AOT 核心管理工具；不宣称与旧版完全等价、不承诺生产级性能或全场景兼容。自动化与独立数据库全面复验通过方可发布；真实用户环境仍需按下列指引验收。历史候选仅作开发证据。

当前版本及下载入口以 [Releases](https://github.com/liu4113231988/InfluxdbManager/releases) 为准；验证尚未发行的改动时使用对应 Actions 测试候选或本次交付包，核对候选 BUILD_INFO.txt 与 SHA256。自后续正式发行起，程序 ZIP 只含 EXE，许可独立作为 THIRD-PARTY-NOTICES.zip，SHA256SUMS.txt 校验两包；普通 CI 生成并验证同结构预览，不等于实际发行。下文的早期候选、固定摘要和 v1.0.0 记录均为历史证据，不作为当前下载推荐。

## 功能与安全
- 已有真实 InfluxDB 1.12.3 / MiniInflux v0.11.0 隔离回归：连接、认证、数据库/RP、元数据/Series、查询/流式分页/完整导出（InfluxDB）、CQ 实际调度/回填、用户与 Token、诊断/统计与真实 KILL、单点及 LP 文件批量写入。已验证精确 Int64、纳秒、微秒、受限权限拒绝、明确目标确认、失败不重试。
- 已有新版连接文件导入/导出及设置：严格格式校验、无秘密归档、合并预览、重复跳过、同名重命名、不覆盖现有连接/导出文件；主题/查询与写入超时/批次设置原子保存。
- 写入限制：确认相同时间/Tag/Field 可能覆盖；无法证明的失败批次可能部分成功，不自动重试；要求读取既有 RP，MiniInflux v0.11.0 字面反斜杠存在后端丢失缺陷，无法验证兼容时预先拦截。不能把受支持范围夸大为任意 LP 或全量事务。
- Release 构建和本地自动化通过；Windows [CI #51928977484](https://github.com/liu4113231988/InfluxdbManager/actions/runs/51928977484) 已全绿：构建、Native AOT、原生自检、托管 Windows 实际主窗口响应与正常关闭、ZIP 和 SHA256。正式 App 无裁剪警告。候选包[下载](https://github.com/liu4113231988/InfluxdbManager/actions/runs/51928977484/artifacts/17904207896)（14 天保留期，非 Release）；独立下载校验 ZIP 完整，内层大小 19,468,445 B，SHA256 `71a4518ed5e505cce31b90ca3888e3785c4bb9aded8ad888b1390ea5aa7e071e`，x64 EXE 16,717,824 B，包含 .NET/AwAUI/InfluxDBStudio 许可声明。测试候选含 PDB 调试符号，正式发布可单独提供符号包。
- NuGet App 直接及传递依赖漏洞扫描使用官方 nuget.org 源（本轮无已知漏洞），不等于完整安全审计。

## 发布前必做桌面验收（使用实际 Windows 预期部署环境）
1. 下载候选 Windows x64 ZIP，核对 SHA256，解压后在未安装 .NET 桌面运行时的 Windows 10/11 x64 环境启动、关闭和重启。
2. 真实桌面 100%/150% DPI 下验证中文输入法、键盘焦点、长结果/滚动、Light/Dark/System、剪贴板、原生文件选择器（导入、导出、取消、不覆盖）。检查窄窗口无关键操作遮挡。
3. 临时数据库验证连接/受限认证、多会话切换、非默认 RP、真实查询/结果导出、LP 写入/部分失败/取消、确认后目标正确。MiniInflux 做同类测试；禁止使用生产库作为破坏性验收目标。
4. 确认包内所有文件及许可证/第三方声明，选择项目自身许可证（如要开放源代码），检查 .NET 与 AwAUI 的附带许可，发布说明写明支持版本、已知限制和升级/回退；无旧版迁移需求。
5. 明确确认无阻断错误后才发布 GitHub Release。CI 候选包不等同正式发布。

## 稳定版本仍需完成
- SQL 编辑器基础增强已完成：原生内联着色、上下文补全、快捷键、格式化/注释/搜索替换、撤销重做、会话历史、有界只读多语句、选中行原始 CSV/JSON、当前批排序与精确时间显示。仍需复杂语法/任意写 SQL、同步滚动行号栏、持久历史、复杂 CQ、Series 精确完整 key 等边界增强。
- MiniInflux 450 grouped rows + 第二只读语句完整磁盘/JSON/CSV 导出与选择回归已通过；任务取消及超大文件压力、真实桌面 GPU/DPI/RDP/IME、长期运行与同机旧版性能对比。新增普通执行 100000 行/500 个 HTTP 分块仅呈现一个逻辑结果集（可设每页 100000），末页、任意行跳转及跨页连续行号回归；百万行磁盘分页是合成试验，不是旧版对比的实测。
- 连接密码/Token 使用 Windows 当前用户 DPAPI 加密保存；编辑时遮蔽，重启可直接连接。归档不携带密钥，复制或换 Windows 用户/电脑须重新输入；仍需用户真机验证。不要将生产数据/认证信息带入测试或导出配置。

实际 Windows 用户验收请按 [WINDOWS_TEST_GUIDE](WINDOWS_TEST_GUIDE.md) 执行。上一轮 [e716bd1 功能候选](https://github.com/liu4113231988/InfluxdbManager/actions/runs/51931397540/artifacts/17905562379) 已通过 Windows CI/原生自检，内层 ZIP 7,597,508 字节，SHA256 `c263369375cf724f8706affb03de49730f90806a9262b8b8aa1f5083d3dc5b30`（历史包）。根据用户真机反馈重构经典数据库工作台，[新布局候选 CI #51933149543](https://github.com/liu4113231988/InfluxdbManager/actions/runs/51933149543) 全绿，历史 [新 Windows x64 Native AOT 候选包](https://github.com/liu4113231988/InfluxdbManager/actions/runs/51933149543/artifacts/17905973249)（非正式 Release）。内层 ZIP 7,713,711 字节，SHA256 `a60b60f046ced8b3bcce4eed02af0d9420f5cb884c20f301e49f13a95e8025d4`，校验完整；无 PDB，附 Windows 测试指南。

- 新布局：顶部下拉菜单、左侧可收合连接/数据库/测量、右上查询编辑器和右下结果集、双向可拖分割、底部状态栏。已通过实际框架软件布局、窄窗、浅/深色绘制和拖动回归；待用户真实 Windows/DPI/IME 验收。

- 对照旧版实际截图的新连接（管理列表/设置）模态窗口、主机端口 SSL/完整 URL、独立 Ping/Test、原生图标工具栏与自动只读对象加载已完成；[Windows CI #51945210516](https://github.com/liu4113231988/InfluxdbManager/actions/runs/51945210516) 全部通过，历史 [02414ce Windows x64 Native AOT 测试包](https://github.com/liu4113231988/InfluxdbManager/actions/runs/51945210516/artifacts/17911321562)，内层 ZIP 7,752,226 字节，SHA256 `bcd8f5573690aedf0a64daed1b2b125e1aa4622d88403bebe78d2b3ac06ebb0a`，独立验证完整、无 PDB。非正式 Release，须继续用户桌面验收。

- 三类对象原生右键、上下文工具栏和独立元数据结果已完成，[Windows CI #51948658954](https://github.com/liu4113231988/InfluxdbManager/actions/runs/51948658954) 全通过，[c7a1e93 新候选](https://github.com/liu4113231988/InfluxdbManager/actions/runs/51948658954/artifacts/17912985094) 内层 ZIP 7,799,631 字节，SHA256 `05dbed52a9bd0e96bc4f3922f04651054f03f2557cb151bae6fdd92001797a35`（独立校验，无 PDB，非正式 Release）；真机验证右键、悬停、限定库禁用与删除二次弹窗：不要求手工输入对象名，但仍显示对象及风险、取消/关闭不发送。

- 历史候选： [336c32c Windows x64 Native AOT](https://github.com/liu4113231988/InfluxdbManager/actions/runs/51951719183/artifacts/17913228287)，内层 7,843,097 字节，SHA256 `9fa94a62dc871f4d1b524c3964a0c8b1a1843411e417c17d10a8729dd1022ad8`。Windows CI 两条 job 全通过；DPAPI、菜单七组对齐、LIMIT 20000 完整逻辑结果集、跨页与正常执行回归。当时替代旧候选，用户真机待验收，非正式 Release。

- 历史候选 [1153836 Windows x64 Native AOT](https://github.com/liu4113231988/InfluxdbManager/actions/runs/51961734716/artifacts/17917112184)，7,949,237 B，SHA256 `10f686e4eecd79af699aa3deb1e45176f3033d0177d22b791b625b765f983d70`。Windows CI 两条 job 全通过，包含 100000 单页虚拟滚动/最后一行/快速拖动/焦点、图标及查询耗时回归；AMD64 EXE 七种 ICO 尺寸独立验证。当时替代旧候选，非正式 Release。

- **v1.0.0 已正式发布**（2026-12-26 22:47 北京时间）：[v1.0.0](https://github.com/liu4113231988/InfluxdbManager/releases/tag/v1.0.0)，标签指向主分支代码 0617ffb，Windows CI #51963135063 的 build/Native AOT、GridProbe、publish-release 三个 job 全部通过。正式包 7,972,203 B，SHA256 `9a2339246899226e653f27391eefee395831b834c731319bd693f8490675d733`，独立下载校验、完整许可证及 ICO 七尺寸通过；真实 InfluxDB / MiniInflux 隔离回归通过，仍需真实用户现场验收。
