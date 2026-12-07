# 正义之怒：即时/回合切换措手不及修复补丁 (FlatFootedFix)

![Game](https://img.shields.io/badge/Game-Pathfinder%3A%20Wrath%20of%20the%20Righteous-8B0000)
![Mod Loader](https://img.shields.io/badge/Loader-Unity%20Mod%20Manager%20(UMM)-blue)
![Save Compatibility](https://img.shields.io/badge/Save%20Compatibility-100%25%20Safe%20(Zero%20Save%20Data)-brightgreen)
![License](https://img.shields.io/badge/License-MIT-green)

**简体中文 | [English](README_EN.md)**

面向 **《开拓者：正义之怒》(Pathfinder: Wrath of the Righteous)** 的轻量级 Unity Mod Manager (UMM) 纯代码修复补丁，专门解决原版引擎中存在已久的底层规则 Bug：**在战斗中途切换「即时制 (RTWP) ⇄ 回合制 (TBM)」时，明明已经出手行动过的角色会突然变回「措手不及 (Flat-Footed)」状态（丢失敏捷与闪避 AC 加值、吃满敌方偷袭伤害、且无法发动借机攻击）**，并同步修复原版脱离战斗时漏重置回合标记的跨战残留问题。

---

## 目录

- [问题复现：原版战斗切模式时的异常表现](#问题复现原版战斗切模式时的异常表现)
- [原版底层 Bug 根因分析（反编译级）](#原版底层-bug-根因分析反编译级)
- [补丁修复原理与防白嫖保证](#补丁修复原理与防白嫖保证)
- [修复前后行为对比](#修复前后行为对比)
- [存档与模组兼容性](#存档与模组兼容性)
- [安装方法](#安装方法)
- [从源码编译](#从源码编译)
- [开源协议](#开源协议)

---

## 问题复现：原版战斗切模式时的异常表现

根据 Pathfinder 1e 核心规则，参战单位仅在**战斗开始后、首次轮到自己行动之前**处于措手不及（Flat-Footed）状态；一旦角色在本场战斗中已经行动过，便不再因先攻等待而措手不及。但在《正义之怒》原版中，中途按 `T`（或点击右下角图标）切换战斗模式会触发双向 Bug：

1. **即时制打一半切入回合制（`RTWP → TBM`）**：
   即时制开战后，前排角色早已走完起手先攻冷却，甚至已经与敌人对砍数轮；此时切换为回合制，在轮到该角色的第一个回合制回合之前，**该角色会突然重新变成「措手不及」**——敏捷与闪避 AC 瞬间归零，被敌方游荡者/魅魔刀刀打出偷袭，且无法借机攻击（除非拥有「战斗反射」专长）。
2. **回合制打一半切回即时制（`TBM → RTWP`）**：
   回合制进行到第 2、3 轮甚至更晚，前排角色刚在自己的回合砍完一套，玩家看进入残局便切回即时制收尾——结果**本轮刚刚行动完毕的所有角色瞬间集体陷入长达 3~6 秒的「措手不及」**，站在原地白挨偷袭且丧失借机攻击能力。

---

## 原版底层 Bug 根因分析（反编译级）

通过对游戏 `Assembly-CSharp.dll` 的反编译定位，原版的措手不及判定（`Kingmaker.RuleSystem.Rules.RuleCheckTargetFlatFooted.OnTrigger`）与借机攻击资格判定（`Kingmaker.Controllers.Combat.UnitCombatState.AttackOfOpportunity`）均依赖 `UnitCombatState.CanActInCombat`：

```csharp
// 原版 Kingmaker.Controllers.Combat.UnitCombatState
public bool IsWaitingInitiative =>
    UnitHelper.GetRider(this.Unit) == null
    && (this.Cooldown.Initiative > 0f
        || (CombatController.IsInTurnBasedCombat() && !this.HadTurnInTMBCombat));

public bool CanActInCombat =>
    this.m_InCombat && (!this.IsWaitingInitiative || this.NotSurprised);
```

在 `RuleCheckTargetFlatFooted.OnTrigger` 中，只要 `!Target.CombatState.CanActInCombat && !IgnoreVisibility` 成立，目标就会被直接判定为 `IsFlatFooted = true`。原版引擎在此处同时存在 **3 处底层逻辑缺陷**：

### 缺陷 1：即时制 → 回合制（`HadTurnInTMBCombat` 从未在即时制更新）

扫描整个 `Assembly-CSharp.dll`，`UnitCombatState.HadTurnInTMBCombat = true` **全游戏仅在 `TurnBased.Controllers.CombatController.StartTurn` 一处被赋值**。

- 当战斗在即时制（RTWP）下进行时，哪怕角色早已走完起手的 `Cooldown.Initiative` 冷却、已经连续出手多轮，`HadTurnInTMBCombat` 依然一直是 `false`。
- 一旦玩家中途切入回合制，`CombatController.IsInTurnBasedCombat()` 变为 `true`，导致 `(IsInTurnBasedCombat() && !HadTurnInTMBCombat)` 瞬间成立，`CanActInCombat` 翻转为 `false`——**所有在即时制已出手过的角色立刻重新变回措手不及**。

### 缺陷 2：回合制 → 即时制（`CombatController.Disable()` 混用 `Cooldown.Initiative` 排期）

当玩家在回合制中途切回即时制时，`TurnBased.Controllers.CombatController.Disable()` 为了把回合制顺位折算为即时制下 `0~6 秒` 的错峰出手时间，直接将等待秒数写进了 **`Cooldown.Initiative`**：

```csharp
// 原版 TurnBased.Controllers.CombatController.Disable() 反编译逻辑
unit.CombatState.Cooldown.Initiative = (float)i * 6f / m_Units.Count;
if (!reachedCurrentTurn || unitInfo.Surprised)
{
    // 对本轮在回合制【已经行动完毕】的所有单位（顺位在当前行动者之前），额外 +6 秒
    unit.CombatState.Cooldown.Initiative += 6f;
}
// 随后整体减去最小先攻冷却做归一化 -> 本轮【已行动单位】被强行写入 3~6 秒的 Cooldown.Initiative
```

原版的设计意图是借助 `Cooldown.Initiative` 让 `UnitCommandController.ShouldStartCommand` 推迟本轮已动单位的下一轮动作；但副作用是 `Cooldown.Initiative > 0f` 会立刻让 `IsWaitingInitiative` 变回 `true`、**`CanActInCombat` 变回 `false`**。哪怕此时已经是回合制第 5 轮、角色已经行动过 5 次，切回即时制瞬间也会被系统当成“第 1 轮尚未过先攻的新单位”，白白挂上最长 **6 秒的措手不及 + 丧失借机攻击**。

### 缺陷 3：脱离战斗时漏重置 `HadTurnInTMBCombat`（跨战斗状态残留）

在 `UnitCombatState.LeaveCombat()` 调用的 `UnitCombatState.Clear()` 中，原版重置了 `Prepared`、`Initiative`、`NotSurprised`、`HitThisRound`、`ExecutedAttackNumber` 等几乎所有战斗状态字段，唯独**遗漏了 `HadTurnInTMBCombat = false`**。这导致同一张地图上只要打过一场回合制战斗，队友就会把残留的 `HadTurnInTMBCombat == true` 带入后续遭遇战（直到切换地图销毁实体），而新刷出的敌人则是 `false`，造成敌我措手不及判定不对称。

---

## 补丁修复原理与防白嫖保证

```mermaid
flowchart TD
    A["单位进入战斗 (JoinCombat)"] --> B{"是否已走完首轮先攻等待或已出手?"}
    B -- "否 (第1轮尚未轮到出手)" --> C["HadTurnInTMBCombat = false"]
    C --> D["保持正常的第1轮开战措手不及"]
    B -- "是 (RTWP先攻归零 / 已执行指令 / TBM已开始过回合)" --> E["记录 HadTurnInTMBCombat = true"]
    E --> F{"战斗中途切换模式"}
    F -- "即时制 → 回合制" --> G["IsWaitingInitiative 为 false (不再误判措手不及)"]
    F -- "回合制 → 即时制" --> H["Transpiler 解耦防卫判定与下轮动作排期"]
    H --> H1["不措手不及 + 保留借机攻击 + 原样等待下轮动作冷却"]
    G --> I["脱离战斗 (UnitCombatState.Clear)"]
    H1 --> I
    I --> J["重置 HadTurnInTMBCombat = false (消除跨战斗残留)"]
```

本补丁仅聚焦于解决上述措手不及与借机攻击 Bug，采用最小侵入式的 Harmony 补丁与 IL Transpiler 实现：

1. **即时制起手完成与行动追踪**：
   - `UnitCombatCooldownsController.TickOnUnit` (`[HarmonyPostfix]`)：在即时制下，一旦已完成先攻检定（`Prepared`）的参战单位走完第 1 轮起手 `Cooldown.Initiative <= 0f`，立即标记 `HadTurnInTMBCombat = true`。
   - `UnitCombatState.HandleUnitCommandDidAct` (`[HarmonyPostfix]`)：参战单位在战斗中实际执行动作指令时，标记 `HadTurnInTMBCombat = true`。
   - `CombatController.HandleCombatStart` (`[HarmonyPrefix]`，仅当 `isPartyCombatStateChanged == false` 即战斗中途切入回合制时)：将所有已走完即时制起手先攻的单位同步为 `HadTurnInTMBCombat = true`；而**仍处于第 1 轮起手先攻倒计时中（`Cooldown.Initiative > 0f`）尚未出手的单位**保持 `false`，切入回合制后继续按规则处于措手不及，直到轮到其首回合。
2. **精准解耦「下轮动作排期」与「措手不及 / 借机攻击判定」（严防刷双动漏洞）**：
   - 使用 `[HarmonyTranspiler]` **仅**在 `RuleCheckTargetFlatFooted.OnTrigger` 与 `UnitCombatState.AttackOfOpportunity` 两处，将 `cs.CanActInCombat` 替换为 `CanActOrAlreadyActedInCombat(cs)`（当 `cs.IsInCombat && cs.HadTurnInTMBCombat` 时返回 `true`）。
   - **原封不动保留 `UnitCommandController.ShouldStartCommand`**：回合制本轮已行动完毕的角色切回即时制后，**依然必须正常等完 3~6 秒的排期冷却才能发起下一轮主动动作（杜绝反复切模式白嫖额外回合的漏洞）**，但在等待期间不再被错误剥夺敏捷/闪避 AC 与借机攻击。
3. **补齐脱战状态清理**：
   - `UnitCombatState.Clear` (`[HarmonyPostfix]`)：单位脱离战斗时重置 `HadTurnInTMBCombat = false`，确保每场新遭遇战状态干净一致。

---

## 修复前后行为对比

| 战斗场景 | 原版表现 (Vanilla) | 修复后表现 (FlatFootedFix) |
| :--- | :--- | :--- |
| 开战第 1 轮，高先攻单位先动，低先攻单位尚未轮到首次行动 | 措手不及 | **措手不及**（严格遵循 PF1e 规则） |
| 即时制已走完起手先攻并交战，中途按 `T` 切换为回合制 | 已出手角色**错误变回措手不及**、丢借机 | **正常迎敌（不措手不及）**、保留借机攻击 |
| 即时制刚开战瞬间（起手先攻尚未走完），立即按 `T` 切回合制 | 未过先攻者措手不及 | **未过先攻者继续措手不及**，已过先攻者正常 |
| 回合制本轮已行动完毕，按 `T` 切换回即时制 | 已行动角色**错误措手不及 3~6 秒**、丢借机 | **正常迎敌（不措手不及）**、保留借机，且正常等待下轮动作冷却（零白嫖动作） |
| 同地图打完一场回合制战斗后，进入下一场新战斗 | 队友残留上一场的 `HadTurnInTMBCombat = true` | **脱战自动清零**，新战斗敌我规则完全对称 |

---

## 存档与模组兼容性

- **存档 100% 安全**：纯内存运行时代码补丁，**不修改任何 Blueprint 蓝图资产，不向 `.zks` 存档写入任何自定义数据**。支持在任意存档中途随时安装、在 UMM 面板开关或直接卸载，绝不污染存档。
- **模组兼容性**：修改范围极小且使用栈平衡的 IL Transpiler，与主流模组完全兼容：
  - **ToyBox (`0ToyBox0`)**
  - **TabletopTweaks (`TTT-Core` / `TTT-Base`)**
  - **BubbleBuffs / ModMenu / VisualAdjustments2**

---

## 安装方法

1. 确保已安装 [Unity Mod Manager (UMM)](https://www.nexusmods.com/site/mods/21) 并已关联《开拓者：正义之怒》游戏目录。
2. 在本仓库 **Releases** 页面下载最新版本的 `.zip` 压缩包。
3. 打开 **Unity Mod Manager** → 切换到 **Mods** 标签页 → 将 `.zip` 压缩包直接拖入窗口完成安装（或手动解压到游戏根目录下的 `Mods/` 文件夹中）。
4. 启动游戏即可自动生效（游戏内按 `Ctrl + F10` 可打开 UMM 界面随时启用/停用该修复）。

---

## 从源码编译

环境要求：Visual Studio 2022（或 MSBuild 构建工具，支持 `.NET Framework 4.8`）与本地安装的《开拓者：正义之怒》。

```powershell
# 若游戏未安装在默认路径，可通过 WrathInstallDir 指定游戏根目录
msbuild FlatFootedFix.csproj /p:Configuration=Release /p:WrathInstallDir="E:\SteamLibrary\steamapps\common\Pathfinder Second Adventure"
```

编译产物将输出至 `bin/Release/` 目录。

---

## 开源协议

本项目基于 [MIT License](LICENSE) 开源，欢迎自由使用、Fork 或集成至社区 Bug 修复合集。
