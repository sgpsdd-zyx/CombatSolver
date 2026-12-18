# 循环展示区间检查

`dotnet run --project tools/testing/checks/LoopDisplayChecks -c Release`

直接编译生产纯值区间代码。检查空/短/随机/长周期的完整还原、每个动作索引恰好映射一个显示位置、末次完成和非循环后缀；Godot 路线行复用、语言切换和部署高亮另由 ROUTE-ROW-REUSE 验证。此检查不覆盖可见窗口缩放。
