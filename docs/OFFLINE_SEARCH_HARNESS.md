# OfflineSearchHarness 离线搜索与校验宿主

多人分支增加 `--verify-hot-team`。该入口在游戏程序集上建立双玩家战斗，比较冻结根、成员状态和托管搜索结果；不连接联机服务。`--verify-hot-team-block` 对照跨玩家格挡，`--verify-hot-team-powers` 验证跨玩家能力后续效果，`--verify-hot-team-resources` 验证死亡与复活后的金币监听，`--verify-hot-team-potion-costs` 对照多人药水默认代价、自定义阈值和战斗生成瓶，`--multiplayer-strategy-contracts` 验证三周期账本与战损成本。`--verify-hot-team-long-term` 固定搜索预算比较立即斩杀与延迟收益，并通过游戏原生出牌回放一条穿过阶段截止的胜利路线。依赖旧影子模拟器的窗口评审与实验命令在 [v0.51.7 的宿主](https://github.com/sgpsdd-zyx/CombatSolver/tree/v0.51.7/tools/search/OfflineSearchHarness) 中复跑，需使用对应版游戏。

`--verify-hot-team-tactics` 接受一个局面名。用 `guard` 和 `covered` 对照是否需要保护队友，用 `draw` 和 `unaffordable` 对照抽牌后能否当回合打出斩杀。四种局面都通过游戏程序集回放所选牌序，并核对双方终局生命。[条件与结果](TEST_MATRIX.md)

`tools/search/OfflineSearchHarness` 直接在纯 .NET 进程内引导游戏静态表与 Mod 运行时，脱离 Godot 界面驱动 `HotRootBuilder`、`HotCombatEngine` 与 `HotSearchCoordinator`。日常开发、内核校验、差分测试与 A/B 调优均优先使用本工具。

`--bench-hot-team <角色ID> starter|group|hopper|mercenary` 输出原生双人局面的双方余血、回合数与清场或伤亡边界。每局独立启动宿主，可用 `OFFLINE_HARNESS_COMBATSOLVER_DLL` 指向对照 DLL。[角色、固定输入与用法](archive/strategy/multiplayer-class-ranking-20261202/README.md)

中段混合牌组使用 `mixed-mercenary`、`mixed-group`、`mixed-rats` 或 `mixed-nibbits`，压力观察使用 `mixed-berserker`。命令末尾可加 `wide` 将固定预算从束宽 12／1,200 节点切换至束宽 96／6,000 节点。两档限时均为每次请求 12 秒。[六职业牌组与独立队友的试验记录](archive/strategy/multiplayer-rollout-20261202/README.md)

## 1. 构建与位置

```powershell
dotnet build tools\search\OfflineSearchHarness\OfflineSearchHarness.csproj -c Release
```

默认输出可执行文件：
`.local/tool-build/OfflineSearchHarness/bin/Release/net9.0/OfflineSearchHarness.exe`

也可直接执行 `--help` 查看完整内置说明：
```powershell
.local\tool-build\bin\OfflineSearchHarness\Release\net9.0\OfflineSearchHarness.exe --help
```

## 2. 快速自检子命令（秒级）

| 命令 | 用途 |
| --- | --- |
| `--check-hot-layout` | 校验 `CombatHotState` / `HotStructs` 非托管布局与容量上限 |
| `--audit-hot-coverage` | 枚举当前单人全实体与 `HotKernel` 规则覆盖、反射字段审计 |
| `--dump-high-risk-pool` | 打印高风险池三级分类（Tier 0 Excluded / Tier 1 Moderate / Tier 2 UltraHighRisk） |
| `--verify-hot-parity [--gate A|B|C] [--dop N]` | 校验 Gate A（19 根捕获）、Gate B（多回合自洽与 `DOP=1/N` 确定性）、Gate C（微基准） |
| `--verify-strategy-policies` | 端到端校验 11 项局外成长、成长开关、卡遗物/肉块与 `BrightestFlame` 等策略合同 |

## 3. 差分模糊与实机部署压测

- **`--fuzz-combat`**：在原版实况状态与 `HotKernel` 之间执行覆盖引导单人差分模糊。
  ```powershell
  OfflineSearchHarness.exe --fuzz-combat --fights 500 --seed 4026 --phase high-risk --max-turns 30 --dump-dir .local\tmp\fuzz
  ```
  - `--phase` 支持：`all` | `sweep` | `synergy` | `high-risk`（80% Tier2 / 20% Tier1）
- **`--replay-fuzz <repro.json>`**：确定性回放 `--fuzz-combat` 或压测导出的单个最小复现包。
- **`--soak-deploy`**：整场运行“搜索 → 实机部署 → 跨回合续用”链路，统计计划外重算（目标为 0）与部署失败：
  ```powershell
  OfflineSearchHarness.exe --soak-deploy --fights 200 --seed 4026 --pool high-risk --profile Medium --dop 8 --out .local\tmp\soak
  ```
  - 常用选项：`--pool all|high-risk`、`--profile Medium|High`、`--dop`、`--budget-ms`、`--only-fight <idx>`、`--dump-outcomes <path>`。

## 4. 语料评测、玩家回放与成对 A/B 对比

- **`--replay-bundle <zip>`**：纯 .NET 单包问题排查、锁步差分与部署审计：
  ```powershell
  OfflineSearchHarness.exe --replay-bundle .local\tmp\bundle.zip --lockstep-actions --deploy --dump-diff .local\tmp\diff.json
  ```
- **`--bench-corpora`**：真实固定根语料批量基准：
  - `--tier all|dev|holdout`、`--slice`、`--profile`、`--beam`、`--nodes`、`--dop`、`--budget-ms`、`--search-mode`、`--potion-policy Smart|Disabled`、`--stop-at-zero-loss`、`--filter`、`--dump-outcomes <path>`
- **`--bench-choices`**：Stage 8D 高分支选牌与回合准备基准（`--profile`、`--beam`、`--nodes`、`--dop`、`--budget-ms`、`--filter`、`--strict`、`--dump-outcomes <path>`）。
- **`--bench-player-corpus <manifest.json>`**：玩家击败求解器真实语料批量评测：
  - `--split all|dev|holdout`、`--tier`、`--slice`、`--limit`、`--deploy`、`--no-rollout`、`--dump-outcomes <path>`
- **`--compare-outcomes <base.json> <cand.json> [--out PATH] [--check-exact] [--gate]`**：成对对比两次评测的经济价值 `V`、胜率、战损、中位/`p90` 延迟与重算变化。

离线求解问题包或玩家语料时，可以设置 `OFFLINE_HARNESS_TRACE_SEARCH_MEMBERS=1` 输出各搜索成员的束宽、停止原因、节点数、当前最佳路线净值与进程累计峰值 RSS。该设置保留命令行指定的 DOP。

## 5. 单根即时求解（无子命令前缀）

直接指定角色与遭遇或生成的测试请求 JSON，执行单次根捕获与搜索：

```powershell
OfflineSearchHarness.exe --character IRONCLAD --encounter GREMLIN_NOB --ascension 20 --profile Medium --dop 8 --potion-policy Smart --out .local\tmp\run1
```

常用参数：`--request <json>`、`--seed <str>`、`--act-index <0..2>`、`--profile`、`--beam`、`--nodes`、`--card-branches`、`--pile-branches`、`--hand-branches`、`--dop`、`--budget-ms`、`--potion-policy`、`--search-mode`、`--stop-at-zero-loss`、`--no-rollout`、`--production-budget`、`--measure-phases`、`--milestone M1|M2`、`--workspace <dir>`、`--out <dir>`、`--language <code>`、`--verbose-game-log`。

## 6. 多代理并发约定

- 并行运行多个 `OfflineSearchHarness` 进程时，不要在 Worker 内重复执行 `dotnet build`；由协调器先统一构建好二进制，再并发调用 `.exe`。
- 每个并发 Worker 建议设置 `--dop 4`（避免 CPU 过度抢占导致耗时指标失真），并通过 `--out` / `--dump-outcomes` / `--dump-dir` / `--workspace` 隔离在各自 `.local/tool-tasks/<task>/` 子目录下。
