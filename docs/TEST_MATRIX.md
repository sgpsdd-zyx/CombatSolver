# CombatSolver 测试入口

## 多人 fork 1.1.3 的卡名、卡池与路线面板

`--check-hot-layout` 第 21、22 组检查未知关键词和第三方卡池的中英提示，`--verify-hot-import` 第 6 项检查卡名。用 [ROUTE-ROW-REUSE](../coverage/fixtures/ui/route-row-reuse.json) 和 [MULTIPLAYER-TOASTY-CONTROLS](../coverage/fixtures/scenarios/state/multiplayer-toasty-controls.json) 验证语言切换、遗物归属和建议行数。旧 `UI-LOCALIZATION` 请求在当前执行器中没有专用断言。结果和限制见[合并记录](archive/strategy/upstream-9df8983c-merge-20261218.md)。

## 多人 fork 1.1.2 与游戏 0.115.0

`OfflineSearchHarness --check-hot-layout` 第 20 组覆盖旋律重置、受击与「雕琢打击+」选牌。`--verify-hot-team` 检查双愚者、群攻、反伤、额外回合及选牌边界。`--verify-hot-team-powers` 对照跨成员能力复制。单人回放、离线组别及手动操作验证见[合并记录](archive/strategy/upstream-111-merge-20261212.md)。

## 多人残局与协作选路

`--verify-hot-team-last-survivor` 逐步执行建议直到清场，并检查预算受限与队友复活的手动新根。附加 `boss` 参数检查首领战窗口。`--verify-hot-team-long-term` 对照队友尚可行动时的伤亡、用药与已找到的胜局。原生回放、单人内核和测试范围见[1.0.12 回放](archive/strategy/upstream-109-merge-20261204.md)。

## 官方 1.0.8 合并验证

1.0.11 定版时的单人六职业回放、药水策略、多人伤害及手动输入结果见[合并记录](archive/strategy/upstream-108-merge-20261204.md)。多人药水代价专项使用 `--verify-hot-team-potion-costs`。

## 多人涡旋防御

`--verify-hot-team-spiral` 在游戏程序集的双铁甲局面中将同名普通防御和涡旋防御放入手牌。剩 1 能量、即将受到 9 点伤害时，多人搜索选择涡旋防御。另用 2 能量逐张核对计划匹配的原牌实例、模拟与原生格挡增量（10 和 5），以及面板的附魔标题、提示与重放次数（1 和 0）。面板验证覆盖结构化快照。

## 多人六职业长线对照

混合牌组可用 `--bench-hot-team <角色ID> mixed-mercenary|mixed-group|mixed-rats|mixed-nibbits|mixed-berserker [wide]`。前四种用于常规比较，最后一种单列压力观察。每名成员各自行动，按对应牌组自然洗牌。记录每次请求的展开数、时间和终止原因，终局分别记录两名成员的生命。[短推演成对结果与复跑方法](archive/strategy/multiplayer-rollout-20261202/README.md)

`--bench-hot-team <角色ID> starter|group|hopper|mercenary` 使用双人原生牌组与自然洗牌，每回合从队友行动后的战场重算本机建议。胜负、两人余血和回合数按职业分别比较。[24 个局面的结果与边界](archive/strategy/multiplayer-class-ranking-20261202/README.md)

## 1.0.9 多人保护队友与抽牌铺垫

`OfflineSearchHarness --verify-hot-team-tactics <局面>` 可复跑四种双人局面。保护队友使用 `guard` 和 `covered`，抽牌斩杀使用 `draw` 和 `unaffordable`。固定预算、逐步对照与双方终局生命见[1.0.9 测试归档](archive/testing/multiplayer-109-20261201.md)。

## 1.0.8 多人阶段后击杀

`OfflineSearchHarness --verify-hot-team-long-term` 在同一双铁甲局面下对照短战斩杀、先铺垫再斩杀和长战起手。阶段建议前缀可用 `--verify-hot-team` 复跑。固定预算、原生回放结果与未验证范围见[1.0.8 测试归档](archive/testing/multiplayer-108-20261201.md)。

## 多人 0.114 原生对照

官方 1.0.6 合并时通过的游戏宿主场景包括 `MULTIPLAYER-TOASTY-CONTROLS`、`MULTIPLAYER-ARROW-OWNERSHIP`、`MULTIPLAYER-SHARED-DAMAGE`、`MULTIPLAYER-RELIC-OWNERSHIP`、`MULTIPLAYER-RELIC-EXTRA-TURN-SOURCE`、标准与恐惧模式 `MULTIPLAYER-MODE-MOVES` 及 `MULTIPLAYER-TARGETED-MOVES`。额外回合覆盖仅队友、仅本机和双方参加三种情况。离线 `--verify-hot-team-block` 用本机与队友不同的敏捷值和队友脆弱对照三张格挡牌。`--verify-hot-team-powers` 逐步核对拦截后的受击、跨玩家生成灵魂与能力牌复制。`--verify-hot-team-resources` 对照金币、最大生命、队友死亡、复活和监听恢复。历史单人验证按各自版本列在下方。

## 官方 1.0.7 与 1.0.8 的历史验证

官方 1.0.7 的 219 场黄金集（207 胜）与冒烟检查见[官方交接记录](archive/performance/handoff-mac-1.0.7.md)。官方 1.0.8 记录了 10 组独立检查和 11 项内核检查。多人 fork 合入 1.0.8 时的验证见[合并记录](archive/strategy/upstream-108-merge-20261204.md)。

## 1.0.6 Var0 精度导入、Wither 扣血与 12 张动态计算牌差值去重

`--verify-hot-import`（5/5 实机 `sts2.dll` 导入回归）、`--verify-strategy-policies`（5/5 suites、31/31 checks）、`--verify-hot-parity --dop 8`（Gate A 19/19、Gate B1 6 角色 246 步、Gate B2 DOP1==DOP8、Gate C `1,269,741 trans/s`, `0.0 B/step`）、`--check-hot-layout`（7/7）、`--audit-hot-coverage`（0 gaps, 185/185）、发布安全门禁、工具/覆盖率/文档与 6/6 独立检查全绿记录见[历史卷 39](archive/testing/volume-39.md)。

## 1.0.5 偷窃遭遇保牌保钱修复与 C# `HotKernel` 语义对拍

`--verify-strategy-policies`（5/5 suites、31/31 checks，含 Suite E `E0`–`E5` 偷窃遭遇端到端合同）、`--verify-hot-parity --dop 8`（Gate A 19/19、Gate B1 6 角色 246 步、Gate B2 DOP1==DOP8、Gate C `1,233,764 trans/s`, `0.0 B/step`）、`--check-hot-layout`、`--audit-hot-coverage`（0 gaps, 185/185）、发布安全门禁与 6/6 独立检查全绿记录见[历史卷 38](archive/testing/volume-38.md)。

旧版 1.0.4 原生内核与部署检查归入[历史卷 37](archive/testing/volume-37.md)。

## 1.0.3 STS2 v0.114.0 适配与安全加固

v0.114.0 全实体零缺口审计、800 场零差异差分模糊、200 场零重算实机部署压测、发布二进制安全扫描与全量门禁见[历史卷 36](archive/testing/volume-36.md)。

## 1.0.2 搜索策略调优与高风险战斗重算清零

2,600 场全绿差分模糊（4 种子零差异零崩溃）、400 场零重算实机部署模拟、170 局搜索质量与耗时对照及 4 项快速内核/策略门禁见[历史卷 35](archive/testing/volume-35.md)。

## 1.0.1 策略通路恢复与高风险重算清零

全部 25 项策略端到端合同、双 500 场差分模糊（`seed=4026` high-risk 与 `seed=3026` all）、`seed=4026` 高风险 300 场部署零重算与 `seed=9001` 120 场零重算验证见[历史卷 34](archive/testing/volume-34.md)。

## 1.0.0 新一代高速引擎与 0.113.1 适配

架构/工具门禁、离线内核自洽与确定性、120 场零计划外重算部署压测、300 场差分模糊、离线提速对照及无头首战卡顿验证见[历史卷 33](archive/testing/volume-33.md)。

## 0.51.9 愚者能力牌路线优化

能力牌登记、万事无忧的触发合同及愚者整场对照见[历史卷 32](archive/testing/volume-32.md)。

## 0.51.8 治疗补丁启动修复

治疗后置补丁加载时的求解、治疗原生差分和日志包回执合同见[历史卷 31](archive/testing/volume-31.md)。

## 0.51.7 薄荷尖塔兼容与诊断取证

真实薄荷尖塔与 BaseLib 的原生差分、诊断 ZIP 和上传回执合同见[历史卷 30](archive/testing/volume-30.md)。

## 0.51.6 社区 PR 与工具整合

原生差分、离线合同、独立检查和测试工具的复跑入口见[历史卷 29](archive/testing/volume-29.md)。

## 0.51.5 结算顺序与运行时交接

定向原生差分、第二回合续用、便携 GC 合同及未验证项见[历史卷 28](archive/testing/volume-28.md#0515-结算顺序与运行时交接)。

## 0.51.4 战斗逻辑与选牌续接

5 项定向原生验证、复跑入口和未验证项见[历史卷 27](archive/testing/volume-27.md#0514-战斗逻辑与选牌续接)。

## 0.51.3 同牌多减益与部署异常

本轮三项定向原生差分、复跑入口及待定位的原生飞刀异常见[历史卷 26](archive/testing/volume-26.md#0513-同牌多减益与部署异常)。

## 0.51.2 属性削减与诅咒持续时间

0.51.2 的族母、诅咒持续时间、仪式兽最小差分及验证范围见[历史卷 25](archive/testing/volume-25.md#0512-属性削减与诅咒持续时间)。

## 0.113 实例状态与 RNG 问题包

0.51.1 的最小差分、失败记录与验证范围见[历史卷 24](archive/testing/volume-24.md#0113-实例状态与-rng-问题包)。

## 0.113 Part 2：恐惧与极速

0.51.1 的领域、怪物、随机生成、六角色集成、续用与恢复证据见[历史卷 24](archive/testing/volume-24.md#0113-part-2恐惧与极速)。

## 请求预算显示

0.51.0 定稿的验证结果、复跑入口、失败与未验证项见[历史卷 23](archive/testing/volume-23.md#请求预算显示)。

## v0.113.0 标准模式适配

0.51.0 定稿的验证结果、复跑入口、失败与未验证项见[历史卷 23](archive/testing/volume-23.md#v01130-标准模式适配)。

## 首领卖血预算搜索

0.51.0 定稿的验证结果、复跑入口、失败与未验证项见[历史卷 23](archive/testing/volume-23.md#首领卖血预算搜索)。

## 社区批次 Q010 与组合补搜

现行组合入口按共享节点与时间准入，执行期间在每批提交边界处理内存预约、回收和停止。原包 SearchOnly、Beam 组合检查及真实 CLR 合同的结果、失败与未验证项见 [历史卷 20](archive/testing/volume-20.md#社区批次-q010-与组合补搜)。

## 0.50.1 智能药水机会成本

终局单药／双药低收益拒绝与 Force、奖励抵扣、原价高收益哨兵历史结果见[问题记录](issues/potion-opportunity-20261006.md)（原生 runId `d9629992ac31423586c7465510c18f6d` Passed，旧独立检查脚本已随旧栈退出当前树）。

## 社区批次 Q015：路线保留

0.51.0 定稿的验证结果、复跑入口、失败与未验证项见[历史卷 23](archive/testing/volume-23.md#社区批次-q015路线保留)。

## 社区批次 Q013 同根哨兵与部署夹具

0.51.0 定稿的验证结果、复跑入口、失败与未验证项见[历史卷 23](archive/testing/volume-23.md#社区批次-q013-同根哨兵与部署夹具)。

## 开局药水补搜准入

固定两槽满栏，使用原版奖励 RNG 捕获确定掉药／不掉药的搜索根。`SMART-OPENING-POTION-ADMISSION` 覆盖低损共同准入与换药抵扣，`SMART-OPENING-POTION-VALUE` 覆盖原价省血边界。失败基线、最终结果与验证范围见 [历史卷 20](archive/testing/volume-20.md#开局药水补搜准入)。

```text
pwsh -NoProfile -File tools/testing/run-unattended-test.ps1 -ScenarioId SMART-OPENING-POTION-ADMISSION -CharacterId SILENT -EncounterId FUZZY_WURM_CRAWLER_WEAK -EnemyCurrentHp 1000 -EnableNoGcRegionForTest 0 -TimeoutSeconds 120 -CleanupInstanceOnExit
./tools/testing/run-unattended-test.sh --scenario-id SMART-OPENING-POTION-ADMISSION --character-id SILENT --encounter-id FUZZY_WURM_CRAWLER_WEAK --enemy-current-hp 1000 --enable-no-gc-region-for-test 0 --timeout-seconds 120 --cleanup-instance-on-exit
```

将 ScenarioId 改为 `SMART-OPENING-POTION-VALUE` 可单独执行原价省血边界。

## 0.49.1 日志站硬逻辑（2026-10-04）

强制结束回合选牌、群体 Power、死亡金币回调、延迟能量／等离子球、开局小刀、回合末自动出牌、行动意图、资源隔离、反应格挡和界面归属的原生差分见 [逐类验收](issues/0.49.1-hardbugs-20261004.md#原生验收证据)。该记录保留失败基线、runId、复跑入口、第三方边界及未验证项；生产部署合同包含增量验证和计划外重算断言。

0.49.2 内容性 Mod 失败分类的原生合同、完整命令及未验证范围见[历史卷19](archive/testing/volume-19.md)。

## 0.49.1 内存提交回归（2026-10-04，历史）

旧 NoGC / 默认 GC 回收检查记录、固定报告身份与触发窗口保留在[排查记录](issues/0.49.0-memory-commit-regression-20261004.md)；对应 `SearchGcPolicy` 与独立检查已随 HotKernel v2 退役。

## PR #203 的机制合同

金币、最大生命回复与遗物间接回复的贡献者证据见 [专题记录](performance/gold-max-hp-healing-20261003.md)。独立场景为 `GOLD-HEALING-MECHANISMS`、`MAX-HP-HEALING-CALLBACKS`、`FEED-MAX-HP-CAP`、`RELIC-MAX-HP-HEALING-BOUNDS` 和 `AXEBOT-JOSS-DEFERRED-FORK`，均从平台原生无人入口运行，使用 IRONCLAD、FUZZY_WURM_CRAWLER_WEAK、120 秒上限及实例清理。原作者结果与本轮合并验证分别记账。

金币和回复合同同时传 `-EvidenceDirectory .local/validation/pr203/<场景>`（Bash：`--evidence-directory`），初始生命为 50/80。金纸合同还传 `-RelicsPath coverage/fixtures/regressions/axebot/axebot-joss-deferred-relics.json`（Bash：`--relics-path`）。搜索阶段顺序合同为 `KNOWN-HEALING-MEMBERS` 和 `KNOWN-HEALING-OPENING`，使用 SILENT；受影响的固定前缀合同使用 IRONCLAD，强制结束回合牌合同使用 REGENT。

## 当前矩阵命令

矩阵启动器只读取本节的平台原生命令；历史记录不作为自动执行清单。以下两项分别检查稳定根捕获 + `HotRootBundle` Pack/Unpack 往返合同，以及原版铁甲战士整场自动部署。需要当前游戏及 RitsuLib 路径，矩阵启动器统一管理实例并在结束时清理。

```powershell
pwsh -NoProfile -File tools\testing\run-unattended-test.ps1 -ScenarioId COMBAT-ROOT-SNAPSHOT-CONTRACT -CharacterId IRONCLAD -EncounterId FUZZY_WURM_CRAWLER_WEAK -VerifyCombatRootSnapshot -StopAfterCombatRootSnapshotAssertion -HeadlessFastModeForTest Instant -TimeoutSeconds 120
pwsh -NoProfile -File tools\testing\run-unattended-test.ps1 -ScenarioId IRONCLAD-AUTO-DEPLOY-CONTRACT -CharacterId IRONCLAD -EncounterId FUZZY_WURM_CRAWLER_WEAK -VerifyCombatRootSnapshot -HeadlessFastModeForTest Instant -DeploymentFastModeForTest Instant -DeploymentInterActionDelaySecondsForTest 0 -TimeoutSeconds 120
```

```bash
./tools/testing/run-unattended-test.sh --scenario-id COMBAT-ROOT-SNAPSHOT-CONTRACT --character-id IRONCLAD --encounter-id FUZZY_WURM_CRAWLER_WEAK --verify-combat-root-snapshot --stop-after-combat-root-snapshot-assertion --headless-fast-mode-for-test Instant --timeout-seconds 120
./tools/testing/run-unattended-test.sh --scenario-id IRONCLAD-AUTO-DEPLOY-CONTRACT --character-id IRONCLAD --encounter-id FUZZY_WURM_CRAWLER_WEAK --verify-combat-root-snapshot --headless-fast-mode-for-test Instant --deployment-fast-mode-for-test Instant --deployment-inter-action-delay-seconds-for-test 0 --timeout-seconds 120
```

## 0.48.0 硬错误机制合同

历史结果和复跑命令见[历史卷 22](archive/testing/volume-22.md)。

## 社区批次 B013 回归夹具（2026-10-03，Refs #172）

PR #204 五项夹具原记录、变基复跑与哨兵明细见[历史归档](archive/testing/pr203-204-b013-20261004.md#社区批次-b013-回归夹具2026-10-03refs-172)。

## PR #203、#204 合并验收（2026-10-04）

13 项无头验收 runId、真实 CLR 工具与 L0 门禁完整明细见[历史归档](archive/testing/pr203-204-b013-20261004.md#pr-203204-合并验收2026-10-04)。

## 性能研究分支

既有组件、药水、魂枢及未达标原型的合同与历史结果见[历史卷18](archive/testing/volume-18.md)。PR #207最新上游整合、逐次ABBA、23根品质回归及NoGC波动/超时限制见[当前验收](archive/performance/upstream-0500/pr207-upstream-0494-integration-20261005.md)。

## 手牌上限状态一致性（PR #224）

原版根／Fork 合同与贡献者的动态上限及耗时证据见[历史卷21](archive/testing/volume-21.md#手牌上限状态一致性pr-224)。
