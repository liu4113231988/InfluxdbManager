# InfluxdbManager 项目协作规则
- .NET 10 LTS / AwAUI / Native AOT；首期仅 Windows x64。新项目不修改旧 InfluxDBStudio。
- 每轮先读 docs/MIGRATION_PLAN.md、docs/PROGRESS.md、docs/ARCHITECTURE.md，选择最靠前的实际未完成任务。
- 每项完成后在同一提交更新任务勾选状态与验证日志，区分代码完成、自动化通过、Windows 真机与真实数据库待验收。不得把模拟结果称为生产实测。
- 按当前默认主分支正常提交推送；不新建分支，不强推，不绕过分支保护。仅用户要求时正式发布。
- 优先避免数据损坏、信息泄露、UI 卡顿和 AOT 反射问题；不全局屏蔽裁剪/AOT 警告。测试只使用专用临时库或假服务，不操作用户生产库。
- 运行与变更相关的真实入口、回归和 Windows AOT CI；失败应记录，不能标记通过。
