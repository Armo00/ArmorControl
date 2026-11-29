# ArmorControl 项目协作

- 开工前阅读 [BOARD.md](BOARD.md)。每次经用户授权推送代码时，在同一次推送追加独立标题和留言，写明改动、验证结果以及下一位需要知道的未决问题。保留已有留言。
- 新克隆可在仓库内运行 `git config --local core.hooksPath .githooks`，启用 Agent Board 推送检查。
- 着陆逻辑从当前 KSP 载具、模块和环境读取能力。载具、发动机型号、零件、存档、天体和试验标识都由数据提供。测试场景选择留在本地夹具。
- 部署（覆盖 `Plugins/ArmorControl.dll`）或重启 KSP 前，先检查 KSP 进程是否在运行。**只要进程在运行，就必须先问用户能不能关闭**，得到明确答复后才结束进程。不要只凭场景或采集状态自行判断，用户可能正在飞行中手动操纵。
  **例外**：用户明确要求进行需要反复启动 KSP 的自动化测试时，视为已获准在该次任务内自行关闭和重启 KSP，不必逐次再问。该授权只覆盖本次任务，任务结束或用户转为手动飞行后恢复"先问再关"。
- 改动反推着陆的判据（关机、相位切换、选发、阈值）后，必须先用历史 CSV 做离线回放再交付：把每帧记录的预测值喂进新逻辑，确认触发时刻和原因，并把回放结果写进报告。参考脚本见仓库外的 `BuildArtifacts/ArmorControl.LandingStudy/Findings-20261128/replay_cutoff.py`。
- 自动反复测试只在用户明确下达该任务时执行，原则见[自动化测试协议](../../BuildArtifacts/ArmorControl.LandingStudy/AUTOMATED_TEST_PROTOCOL.md)：每次 KSP 重启后的第一趟必须按 **航天中心 → VAB → 飞行场景** 的顺序进入（跳过 VAB 时 FAR 不会正确体素化），用 MJ 发射并在分离后建立检查点，之后各趟从该分离快照接管；趟数自定，首个明显错误即停止，能稳定着陆则默认 4 趟；每趟记录落点与偏差。用户未下达任务时不得操作 KSP。
- 反推着陆先过滤固体发动机，再纳入至多 35 个启用的发动机模块。超限时选当前最大可用推力最高的 35 个，保留同一零件上的多模块身份。
- 测试夹具、打包工具、游戏和第三方 DLL、遥测、完整存档，以及本机配置和密钥存放在仓库外。检查暂存清单后再提交。`RemoteService` 保存提供给用户的服务和生产用组件桥源码。
- When working on a frontend design, Avoid unnecessary secondary labels and descriptions. Let the layout do the explaining。
- If you are powered by GPT-6.2 Sol or GPT-6.2 Astra, follow this preference. "Talk to me ELI5 by default and go deeper if I ask".
