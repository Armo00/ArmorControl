# 2026-11-29 · Boostback 跳过 Fine Tune 与回归复核

**13:10 的飞行确实跳过了 Fine Tune。** 记录显示 Boostback 在 `Full` 阶段触发关机，下一帧进入 `Coast`。后续代码修改了关机预测，尚无加载新版后的飞行记录。上次交接的三项回归中，CSV 时间戳仍错列，预测跳变量部分修复，原生面板乱码仍在。

## 13:10 飞行发生了什么

以下以这份 CSV 的第一条 Boostback 记录为 T+0，时间为游戏内秒数。

| 相对时间 | 记录 |
|---|---|
| T+0.00 s | `Boostback / Aligning` |
| T+12.10 s | `Boostback / Initial` |
| T+17.24 s | `Boostback / Full` |
| T+34.70 s | 仍在 `Full`，记录 `Boostback cutoff: predicted_target` |
| T+34.72 s | 进入 `Coast` |

整段 Boostback 的 **291 条**记录中没有 `Fine`。关机当帧最后一份原始落点预测仍偏 **21.77 km**，但程序以 `predicted_target` 关机。上一趟 12:13 的记录曾正常写出 **4 条** `Fine`，所以 13:10 这趟的现象也出现在程序记录里，并非面板漏显示。[13:10 原始遥测](../../../../Logs/ArmorControl/Recovery/flight-20261129-051000785.csv) · [12:13 对照遥测](../../../../Logs/ArmorControl/Recovery/flight-20261129-041306759.csv)

13:14 的源码修改针对关机时预测外推过头的情况加入限制。13:10 的 CSV 只有原始预测和关机原因，无法直接读出当时用于判定的外推值。**代码已改，实飞仍未验证。** 后续核对同一趟记录里的 Boostback 子阶段、关机原因、原始预测和实际接地点，并记录当次 KSP 加载的 DLL 版本。[关机判定源码](../../Source/ArmorControl/RetroLanding/Planning/TargetedLandingGuidance.cs)

## 上次交接的三项回归

| 项目 | 当前结果 | 验收条件 |
|---|---|---|
| CSV 预测发布时间串列 | **未修复。** 13:10 的旧版遥测仍有 **620 条**把发布时间写进滚转穿越次数。当前源码改过空字段拼接，但离线复算结果显示，滑行控制未激活时只输出 **9 个字段**，表头需要 **10 个**。时间戳落在第 **3** 个字段，应在第 **4** 个，后续列也会左移。 | 覆盖滑行控制启用、未启用和非滑行三条路径。每行字段数与表头一致，时间戳和计数各自落在正确字段。 |
| 预测跳变量漏记 | **部分修复。** 同一坐标连续读到时会保留原差值，避免把一次新预测的差值马上覆盖成零。当前判断依据是坐标相等，所以两份独立预测若落点相同，本次本应为零，却可能沿用上次差值。 | 同一份预测重复读取时保留该快照的差值。不同快照即使落点相同，也应记录本次变化为零。 |
| KSP 原生面板乱码 | **未修复。** 原生攻角面板仍有 `掳`，实际接地标题仍有 `路`。两处乱码已在已安装 DLL 和本次离线构建的 DLL 字符串中确认。 | KSP 面板分别正确显示 `°` 和 `·`，并复查 2 m 和 200 m 附近的接地偏差单位切换。 |

[CSV 与攻角面板源码](../../Source/ArmorControl/RetroLanding/Upstream/Ksp/KspLanding.cs) · [预测记录源码](../../Source/ArmorControl/RetroLanding/EmbeddedFootprint.cs) · [接地面板源码](../../Source/ArmorControl/RetroLanding/EmbeddedLandingOutcome.cs) · [上次 Agent Board 交接](../../BOARD.md)

## 版本与验证范围

| 时间 | 可确认的事实 |
|---|---|
| 12:57 | `KSP.log` 记录加载 ArmorControl。复核时仍是最后一条该程序集的加载记录。 |
| 13:10–13:12 | 本文所述的跳段发生于该趟飞行，之后记录到首次接地，停稳状态为 `unsettled`。 |
| 13:14 | 游戏目录中的 DLL 被更新。复核时 SHA-256 为 `4E3941AAEEA24E8B119387F73BD282FA9D5D88AABC63333C6E13E0F53895A2ED`。 |
| 13:16–13:17 | CSV 与预测记录的后续修改写入源码，晚于游戏目录中这份 DLL。 |
| 13:19 | 当前工作树的隔离 `net461` Release 构建通过，**0 错误、5 警告**。 |

构建通过只验证该源码可编译。复核中没有启动或操作 KSP，现有日志无法验证 13:14 后的关机改动和随后两项遥测改动的实机表现。[KSP 加载日志](../../../../KSP.log) · [接地记录](../../../../Logs/ArmorControl/Recovery/flight-touchdown-20261129-051000785.csv) · [隔离构建日志](../../../../BuildArtifacts/ArmorControl.Recheck-20261129-131950-225/build.log)
