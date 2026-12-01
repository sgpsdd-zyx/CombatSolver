# 实验设计审查：复核与采用（2026-09-23）

[实验设计](README.md) · [协议](protocol.json) · [候选完整牌组](root-candidates.json) · [Claude 审查原文](review.md) · [上一轮实施](../multiplayer-shared-damage-20260923/implementation.md)

复核对象为 `fbf0faba` 收录的静态审查，生产行为仍为 `fd976376 / 0.44.2`。本次核对源码、重新汇总已归档数字并定向保留原生反编译参考；修订设计和一条语义 skill 的措辞。没有实施新执行器、修改生产行为或运行新的搜索、游戏测试、构建与打包。原审查保留原样，以下区分成立的缺口与需要收窄的推论。

后续用户已授权实际实验；执行器、原生根和运行结果见[实施记录](implementation.md)。本文的“待实现/未运行”及 `readyToExecute=false` 是这次静态复核当时的状态，不覆盖后续证据。

## 1. 最重要的复核结果

### 搜索不足三周期，不等于退回原始评分

审查2.2关于350节点对完整牌组可能覆盖不足的担忧成立，但其代码解释不成立。[CreateMultiplayerOrdering](https://github.com/sgpsdd-zyx/CombatSolver/blob/v0.51.7/src/Search/CombatBeamSolver.MultiplayerEvaluation.cs#L39)取候选池已达到的周期，并以阶段剩余周期封顶；[MultiplayerFactsAt](https://github.com/sgpsdd-zyx/CombatSolver/blob/v0.51.7/src/Search/CombatBeamSolver.MultiplayerEvaluation.cs#L49)在第一或第二周期存在对应检查点时也可以返回 `Comparable=true`。只有比较双方均不可比且此前资格/风险/胜负条件未分出先后，才会走[Score回退](https://github.com/sgpsdd-zyx/CombatSolver/blob/v0.51.7/src/Search/CombatBeamSolver.MultiplayerEvaluation.cs#L129)。

应测量的是：阶段还剩几周期、共同比较到哪周期、候选是否可比、最深探索到哪周期，以及实际Score回退次数。不能只看最终路线长度，也不能把“阶段终点没覆盖”写成“换了比较器”。已归档 `final-defense` 两臂实际只探索/比较到2周期，因此“旧实验全部比较到3、探索5至10”也有例外。

### “四分之三必然相同”缺少前提

审查2.1正确指出共享信用需要有对应机制暴露，也正确建议负对照。历史首轮相同不能推出新牌组、新调度和后续重算全程相同；防御、投资、多敌这些主题也没有排除毒、无来源被动或混合机制。

需同时核对开关的全部作用：[共享进度](../../../../src/Search/MultiplayerContributionObjective.cs#L48)、阶段/尾值，以及[前沿代价条件](https://github.com/sgpsdd-zyx/CombatSolver/blob/v0.51.7/src/Search/CombatBeamSolver.Multiplayer.cs#L41)。在所有相关搜索路径均无无来源扣血、正常非饱和数值范围内，进度公式相同；[原支配轴](../../../../src/Search/MultiplayerPlanValue.cs#L24)保证较低生命/药水/死亡代价、不低个人进度与尾值，所以新增代价检查也被原条件涵盖。满足这些前提时预期等价，可以做两政策的零暴露对照；不能仅因代码多一个条件就断言它必有独立效果。

设计另加入**同一政策重复两次的A/A**，直接验证复位、RNG和动作驱动；这不依赖先证明某张牌是否可能制造无来源扣血。共享开关仍是主处理，估计其现有配套评分与保路政策的整体作用。H3/H14和配额开/关是其他研究问题，尚无证据保证每根都出现动作变化或收益，不替换为所谓“已知大效应”。已有毒敏感根和H7/H14晚回本根只作为正对照候选，新原生装置上仍须校准。

### 复用动作原语成立，绕过整回合部署门禁不足够

审查2.4关于避免重复映射的建议成立，初稿“不能复用”的表述过宽。修订稿明确复用 [FindCardForDeployment](../../../../src/Runtime/SolverController.cs#L3243)、[EnqueueAndCaptureActionAsync](../../../../src/Runtime/SolverController.cs#L3280) 和 [NativeChoiceRuntime](../../../../src/Runtime/NativeChoiceRuntime.cs)。卡牌匹配沿现有状态键/出现序号及旧动作的ID/出现序号回退；它不是永久实例ID，日志另记实际执行对象。

但[完整部署循环](../../../../src/Runtime/SolverController.cs#L2843)还拥有路线消耗、自动漂移重搜、路线耗尽重搜和结束回合流程，不能仅绕过 `StartDeployment` 的多人拒绝就实现逐牌交错与固定手动重算节奏。测试侧应调度单项原生动作，生产门禁继续保留。若以后抽出共享单步执行器，再按职责迁移合同实施，不在本次静态复核中声称已完成。

审查引用的[遗物归属夹具](../../../../src/Testing/Contracts/Multiplayer/UnattendedTestRunner.MultiplayerRelicOwnership.cs#L107)将 `LocalContext.NetId` 设为本机；队友动作使用 `SpendResources` / `OnPlayWrapper` 直接调用。它不能证明切换身份后通过原生动作队列驱动队友已验收。新装置需要明确队友Actor合同，任何全局身份覆盖都必须在无在途动作/搜索时隔离并恢复。

### 首动变化测敏感性，不能直接称重算收益

审查2.7建议的打断点重搜适合定位问题，已采用为独立诊断。比较旧路线的**下一项**与新建议的第一项，并包含实例匹配、目标、药水和选牌；非法旧动作、无新建议和失败分别计数。额外搜索从冻结根/政策/阶段账本隔离运行，不影响原轨迹的前缀、缓存、账本和调度，成本另报。

建议改变可能更好、持平或更差，也可能只是有限预算下的敏感性。要量化收益，仍须从同一打断点实际执行“沿旧建议”与“重算后建议”的配对续行；不能用首动改变率替代生命代价或团队终局。

## 2. 八项意见的采用表

| 审查项 | 判断与实际修改 |
| --- | --- |
| 2.1 处理因子、正负对照、政策快照 | 部分采用。登记A/A、候选正对照、完整政策快照和允许变化字段；按预先存在的机制分层。保留共享信用主问题，不按主题预判整条轨迹相同。 |
| 2.2 预算与整副牌 | 采用覆盖校准，纠正Comparable推论。350节点只验启动和协议；另设Beam60/240000节点/10000ms/DOP1诊断格，明确为时间截短的当前Medium多人参数，不等同完整生产预算。 |
| 2.3 local_first | 采用。本机整批先手、队友整批先手、逐牌交错均登记；两种手动节奏去重后是4个有效组合。 |
| 2.4 部署复用 | 采用已有映射/入队/选择原语，拒绝将完整单人自动部署旁路当作已解决方案。队友入队身份另验。 |
| 2.5 原根为空 | 采用纯配置复用思路。登记4份同一受控模板的完整牌组候选；两份角色配置注入一个新RunState，不合并两场已运行的对象和RNG。完整原生捕获/恢复仍待做。 |
| 2.6 无选择牌池 | 采用为首版边界。精确ID与整副牌数量已登记；怪物、遗物和自动生成牌的选择链仍须准入，不能运行中跳过不支持牌。C批次再扩展。 |
| 2.7 打断点重搜 | 采用隔离诊断与独立分母，名称改为重算敏感性；未实现、未运行。 |
| 2.8 批次顺序 | 先做A/A、动作映射/身份、正对照与覆盖，再做B；不以未经校准的H3/H14取代主处理。 |

B现在为4候选配置 × 2队友族 × 4有效组合 × 2臂，即**64条计划轨迹、32对**。候选目前属于一个受控模板组，**已验证独立真人来源为0**。A/A、正对照、覆盖校准和打断点诊断另计，尚未冻结其数量；64不是整个方案的总执行量，也不是已通过数量。`protocol.json` 与候选清单均为 `readyToExecute=false`，不能直接交现有无人测试CLI执行。

## 3. 0.44.2评分的两项实际局限

**本机唯一毒源仍会被均分。** 在信用坐标里，`U/n` 确实只给本机无来源伤害的一部分，值得专设唯一毒源与混合毒源两个条件。但这不等于整条毒路线总价值恰好是直接伤害的1/n：实际敌人HP、击杀、战损和尾值仍参与选择；也不能由公式直接断言所有毒流派在真实对局中都受损。该局限已补入现役实施说明。

**applier不是完整来源账本。** 原生毒使用同一个计数实例；后续不同玩家叠毒时修改既有Amount，并没有把这个实例拆成按来源保存的层。首次实例的 `Applier` 不能归属全部混合毒伤。若研究来源信用，需要另外定义来源观察、混合层、衰减、Fork与跨重算口径，并保留原生null dealer。语义skill已改成保护原始事实、允许策略层研究派生信用，没有强制未来永远均分。

`H0/n`同样带有均摊责任的政策假设，原说明不能给人“没有假设”的印象；它与把历史DPS外推未来仍有区别。现役不往战斗状态写入队友未来出牌/伤害，只用该目标比较本机负担。ready作为当前事实可以记录，本次加入测试事件；是否纳入生产根或UI取决于明确用途，不能由“可撤销”一概排除，也不能把它升级为未来不动的保证。

## 4. 历史数字复核与交付范围

以下是对[归档JSON](../multiplayer-shared-damage-20260923/implementation-evidence.json)的静态计数，不是重跑实验：

| 计数口径 | 结果 |
| --- | --- |
| `experiments`记录 | 18条：17条含0/1两臂，1条为冻结旧DLL单臂 |
| 0/1的`firstTurn`不同的记录 | 4条：`dev-poison`、`final-poison`、`new-poison-high`、`new-poison-low` |
| 合并重复的开发/最终同毒根后 | 16个不同输入根、3个首轮不同根，与审查的去重结果一致；不同HP/种子仍不是独立真人来源 |
| 比较深度的例外 | `final-defense`两臂为2周期、48展开，不能写全部为3周期 |
| 已执行搜索数 | 保留原71次变体搜索，另14次H7/H14；本次新增0次 |

审查指出的汇报省略部分成立，但需保留提交时间边界：三个skill及共享伤害UI投影在实现提交 `fd976376`；后来的 `be773943` 是归档和AGENTS规则精简，`556d629d` 是实验初稿。不能把早先UI改动写成那轮归档新增的生产行为。此次仅纠正 `combat-semantic-change` 的归属措辞，其他两个skill和AGENTS不再改写。

本地ZIP来源仍是 `fd976376`；后续归档将玩家日志收窄为“增加选路价值”。日志文字后改不改变包内DLL，按仓库规定不因此重建/重新打包。本次未重新打开包、验证安装、推送或发布。

## 5. 原生参考补证

“先前补读没有保留正文”的批评成立。此次从本机当前游戏程序集重新定向提取7个类型到约定目录 `.local/decompiled/sts2-v0.111.0/`，工具为 `ilspycmd 9.1.0.7988`。来源路径、类型名、输出与工具提示处理见本地 `.local/multiplayer-design-review-20260923/native-source-receipt.json`。没有把此次留存倒填成旧轮已有证据，也没有提交游戏完整源码。

| 本地参考文件与起点 | 可复核事实 |
| --- | --- |
| `Powers.PoisonPower.cs:66`，`PoisonPower.Trigger` | 调用伤害命令时dealer/cardSource为null，随后减层。 |
| `Models.PowerModel.cs:144`，`PowerModel.InstanceType` | 默认None；PoisonPower未覆写为按applier分实例。 |
| `Commands.PowerCmd.cs:116`，`Apply`；`:169`，`FindExistingInstanceForStacking`；`:219`，`ModifyAmount` | 先找既有实例；None按目标Power ID查找。仅新实例设置Applier，叠层走ModifyAmount并记录事件的applier，不重写实例Applier。 |
| `Runs.RunRngSet.cs:104`，字符串种子构造与`:139`，`CreateRng` | 正常跑局按类型分别创建RNG对象；同一类型全队共用不等于所有类型共用一条流。`RunRngSet(Rng)`的特殊构造不代替正常跑局构造；九条是当前捕获的战斗流，不是游戏全部随机源数量。 |
| `Cards.Intercept.cs:26`，`OnPlay` | 施放者获得格挡，目标获得Covered，带施放者来源。 |
| `Powers.CoveredPower.cs:28`，`AfterApplied`；`:47`，`ModifyDamageMultiplicative` | 登记覆盖关系；满足Owner目标及PoweredAttack条件时伤害乘数为0。 |
| `Powers.InterceptPower.cs:59`，`ModifyDamageMultiplicative` | 对施放者自身的PoweredAttack伤害乘数为覆盖人数加1；说明双方防守耦合，不能简化为逐笔复制队友的实际伤害。 |

这是静态原生机制证据。当前模拟的Intercept仍是已知未支持边界，没有新增 `Passed`。毒的原生差分沿用既有记录，不重复运行。

## 6. 本次验证与下一步

本次验证层为L0：文档链接与引用路径、两个JSON的结构/计数/未执行状态、牌组ID清单与数量的一致性、原生留存类型的对应关系，以及补丁空白检查。具体凭证位于 `.local/multiplayer-design-review-20260923/design-review-l0.json`。静态牌ID检查只核对清单内部一致性，不等于游戏ModelDb准入成功。

下一实施边界已经收敛为A批次：完整双人原生根、双方各一项动作、两次手动请求、下一回合、阶段账本和复位对照。执行器、原生根清单、双方动作队列、覆盖校准及真人代表性仍待验证；不先堆64条数据，也不靠调大超时或生产预算补装置缺口。
