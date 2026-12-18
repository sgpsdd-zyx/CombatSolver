# CombatSolver 开发笔记

## 已发布的多人 fork 1.1.3

合入官方主线 `9df8983c`。按语言冻结卡名，按需格式化升级等级。路线布局保留滚动条宽度，限制同帧重复调整。导入随机牌池时对符合条件的第三方卡牌报告来源，搜索初始化失败时保留首个异常。多人编号、遗物归属、手动操作与选路策略保持不变。详见[合并与验证记录](archive/strategy/upstream-9df8983c-merge-20261218.md)和[发布凭证](releases/1.1.3-PUBLISH.md)。

## 已发布的多人 fork 1.1.2

适配游戏 0.115.0 Beta。共享战斗结算合入新版旋律、选牌和受击规则。多人保留各成员的能力复制、金币归属与独立选路。单人直播的分房间时限与停搜设置只应用到单人。详见[合并与验证记录](archive/strategy/upstream-111-merge-20261212.md)和[发布凭证](releases/1.1.2-PUBLISH.md)。

## 已发布的多人 fork 1.0.12

1.0.12 合入官方 1.0.9，队友全部倒下后以存活清场为目标。多人协作和残局的区别见[多人指南](multiplayer-advisor.md)，单人分配修复与原生回放结果见[合并记录](archive/strategy/upstream-109-merge-20261204.md)。[发布凭证](releases/1.0.12-PUBLISH.md)

## 多人 fork 1.0.11

合入官方 1.0.8。多人沿用手动请求与原有药水代价，按席位复用官方受击处理。边界与验证见[合并记录](archive/strategy/upstream-108-merge-20261204.md)。

### 随版交付的 1.0.10 本地修复

多人动作原已记录涡旋附魔并按额外一次重放结算，但面板只读取基础重放次数，且只为墨染附魔追加名称。多人建议现在复用战斗内核的附魔重放次数，涡旋的标题与提示使用游戏本地化。

## 多人策略实验

在 1.0.9 的六职业实验中，18–20 张的本机牌组只有一个窄束局面受益于回合交界短推演，宽束 12 个配对终局均持平。提前结算弃选路线另有一局新增伤亡。这两项实验均未进入该版生产策略。[出牌、双方余血和候选差异](archive/strategy/multiplayer-rollout-20261202/README.md)

离线宿主新增六职业跨遭遇的双人基准。两种长线排序候选在铁甲诊断用例中改善首牌，但均在常规混合牌组中出现退步，保留 1.0.9 的生产策略。[六职业对照](archive/strategy/multiplayer-class-ranking-20261202/README.md)

## 多人 fork 已发布记录

1.0.9 的队友生命评分与抽牌铺垫见[开发归档](archive/development/multiplayer-109-20261201.md)，交付记录见[发布凭证](releases/1.0.9-PUBLISH.md)。

1.0.8 的长线选路与能力牌铺垫见[开发归档](archive/development/multiplayer-108-20261201.md)，交付记录见[发布凭证](releases/1.0.8-PUBLISH.md)。1.0.7 迁移托管战斗内核的开发与验证记录见[官方 1.0.6 合并归档](archive/strategy/upstream-106-preflight-20261201.md)。

官方 1.0.8 的搜索内核深度与中后盘精炼升级、混沌药水与生成药水策略完善、实时候选预览／阶段状态栏／默认 300 秒预算，以及手操误报重算、万物一心、枯萎打击与原生选牌修复见[1.0.8 更新日志](releases/upstream/1.0.8-RELEASE_NOTES.md)。

官方 1.0.7 的 Wave 3B/4A/4D/5 搜索内核全面升级（219 场黄金集 `207/219`）、金色更优世界线横幅与一键提交、文本输入热键隔离及战斗重置代次修复见[1.0.7 更新日志](releases/upstream/1.0.7-RELEASE_NOTES.md)，Mac 过夜冲刺 Wave 6 交接基线见[1.0.7 交接手册](archive/performance/handoff-mac-1.0.7.md)。

1.0.6 的 Var0 精度导入修复、Wither 回合末扣血对齐与 12 张动态计算牌差值去重见[历史卷 39](archive/development/volume-39.md)，玩家说明见[1.0.6 更新日志](releases/1.0.6-RELEASE_NOTES.md)。

1.0.5 的偷窃遭遇保牌保钱修复与 C# `HotKernel` 16 项语义对拍收口见[历史卷 38](archive/development/volume-38.md)，玩家说明见[1.0.5 更新日志](releases/1.0.5-RELEASE_NOTES.md)。

1.0.4 的原生 Rust 并行战斗内核集成（PR #278）、审计加固、直播 API 与离线批测升级见[历史卷 37](archive/development/volume-37.md)，玩家说明见[1.0.4 更新日志](releases/1.0.4-RELEASE_NOTES.md)。

1.0.3 的 STS2 v0.114.0 全量适配、发布安全加固与 30s/600s 求解时长调整见[历史卷 36](archive/development/volume-36.md)，玩家说明见[1.0.3 更新日志](releases/1.0.3-RELEASE_NOTES.md)。

1.0.2 的搜索策略调优、死循环消除与高风险战斗重算清零见[历史卷 35](archive/development/volume-35.md)，玩家说明见[1.0.2 更新日志](releases/1.0.2-RELEASE_NOTES.md)。

1.0.1 的遗物计数／局外成长全链路恢复与高风险重算清零见[历史卷 34](archive/development/volume-34.md)，玩家说明见[1.0.1 更新日志](releases/1.0.1-RELEASE_NOTES.md)。

1.0.0 的 HotKernel v2 新一代高速引擎、药水省血阈值与 0.113.1 全量适配见[历史卷 33](archive/development/volume-33.md)，玩家说明见[1.0.0 更新日志](releases/1.0.0-RELEASE_NOTES.md)。

0.50.1 本地定稿的智能药水修复及 PR #213、#224、#226 见[历史卷22](archive/development/volume-22.md)，玩家说明见[0.50.1 更新日志](releases/0.50.1-RELEASE_NOTES.md)。外部发布状态以对应标签及发布记录为准。

0.50.0 的 PR #207、PR #211、智能药水与组合补搜定稿及性能研究见[历史卷20](archive/development/volume-20.md)。其他记录见[归档索引](archive/development/README.md)。

0.51.0 的标准模式适配、请求预算显示和路线优化见[历史卷 23](archive/development/volume-23.md)，玩家说明见[0.51.0 更新日志](releases/0.51.0-RELEASE_NOTES.md)。

0.51.1 的恐惧／极速模式适配与实例状态修复见[历史卷 24](archive/development/volume-24.md)，玩家说明见[0.51.1 更新日志](releases/0.51.1-RELEASE_NOTES.md)。

0.51.2 的属性削减、诅咒持续时间和仪式兽修复见[历史卷 25](archive/development/volume-25.md)，玩家说明见[0.51.2 更新日志](releases/0.51.2-RELEASE_NOTES.md)。

0.51.3 的同牌多减益与部署异常修复见[历史卷 26](archive/development/volume-26.md)，玩家说明见[0.51.3 更新日志](releases/0.51.3-RELEASE_NOTES.md)。

0.51.4 的战斗逻辑与选牌续接修复见[历史卷 27](archive/development/volume-27.md)，玩家说明见[0.51.4 更新日志](releases/0.51.4-RELEASE_NOTES.md)。

0.51.5 的结算顺序与运行时交接修复见[历史卷 28](archive/development/volume-28.md)，玩家说明见[0.51.5 更新日志](releases/0.51.5-RELEASE_NOTES.md)。

0.51.6 的社区 PR 整合与日志上传修复见[历史卷 29](archive/development/volume-29.md)，玩家说明见[官方 0.51.6 更新日志](releases/upstream/0.51.6-RELEASE_NOTES.md)。

0.51.7 的薄荷尖塔兼容与诊断取证修复见[历史卷 30](archive/development/volume-30.md)，玩家说明见[官方 0.51.7 更新日志](releases/upstream/0.51.7-RELEASE_NOTES.md)。

0.51.8 的治疗补丁启动修复见[历史卷 31](archive/development/volume-31.md)，玩家说明见[0.51.8 更新日志](releases/0.51.8-RELEASE_NOTES.md)。

0.51.9 的愚者能力牌路线优化见[历史卷 32](archive/development/volume-32.md)，玩家说明见[0.51.9 更新日志](releases/0.51.9-RELEASE_NOTES.md)。
