# ArmorControl Web Protocol v1

状态：协议 v1 实施基线。传输为 HTTP/1.1 与 RFC 6455 WebSocket；浏览器不直接使用 kRPC。

## 连接

### RCS 喷流扩展

- `/ws/vessel?effects=1` 在每个 JPEG 前连续发送一条 `vessel.image` JSON，含 `vesselId`、`revision`；元数据与 JPEG 在同一发送任务中成对写出，不会被其他应用帧插入。图像与效果各自只保留最新待发数据。
- `vessel.effects`（`version:1`）含 `sequence`、`vesselId`、`imageRevision` 和 `rcs[]`。效果采样仅在有载具图像订阅时运行，按物理步读取，最多约 20 Hz 发布，不等于 20 Hz 重绘载具网格。
- 每个 RCS 模块由 `partId + moduleIndex` 标识；字段 `enabled` 为当前可工作状态，`nozzleCount` 为当前有效喷口数，`activeNozzles`、`thrust` 分别为最新采样中的工作喷口数与标量推力之和（kN，非合力）。
- `nozzles[]` 仅发送有推力或本次发布窗口内点火过的喷口：`index` 为 `thrusterTransforms` 索引，`thrust` 为当前推力，`visualThrust` 为窗口峰值，仅用于避免短脉冲漏显示，不能代替实际推力读数。`strength` 为相对额定喷口推力的显示比例。
- `projected` 表示投影有效；`x/y` 是相应 JPEG 内的归一化坐标（左上原点），`dx/dy` 是该喷口排气单位轴的二维投影（右、下为正）。默认使用 RCS 的 `up` 轴，`useZaxis` 模块使用 `forward`。接近端视时画光点，不凭空选择方向。
- 前端只有在载具身份与已解码图像 revision 均匹配时叠加喷流；断线、页面隐藏或超过 350 ms 未更新时清除。图层随现有载具平移、缩放、旋转，不新增自动局部放大。
- `vessel.structure.parts[].engines[].realFuels` 为可选对象：`ignitionsRemaining` 是 RF 持久化计数（整数或 null），`ignitionsUnlimited` 是包含 RF 全局设置/无限燃料条件后的限制状态（bool 或 null），`propellantStatus` 是去除 Unity 富文本标签后的原始 RF 报告。非 RF 引擎不发送此对象。

### 通用连接

- 网页与健康检查：`http://<ksp-host>:8765/`、`GET /health`。
- 实时通道：`ws://<ksp-host>:8765/ws/realtime`。
- 载具图像通道：`ws://<ksp-host>:8765/ws/vessel` 默认只发送二进制 JPEG 帧；仅在载具页可见时连接。新版网页使用 `?effects=1` 选择加入逐喷口 RCS 数据（有 token 时使用 `&effects=1`），旧客户端保持 JPEG-only 行为。
- 当前默认关闭共享令牌，设备可直接打开 `http://<ksp-host>:8765/`。如以后在 `settings.cfg` 配置 `accessToken`，首次访问可使用 `http://<ksp-host>:8765/#token=<accessToken>`；网页会将令牌保存在该浏览器本地，并附加到受保护的 API 与 WebSocket 请求。
- 首版消息为 UTF-8 JSON。协议稳定后，快速遥测可增加二进制编码，但 JSON 字段语义保持不变。
- 服务端允许多个客户端。每个客户端有独立发送循环和最新遥测槽，慢客户端不会阻塞其他客户端。
- 两个 WebSocket 通道均处理 Ping/Pong 与 Close。有效的客户端关闭码和原因原样回应（空载荷也保持为空）；关闭回应由该连接唯一发送任务写出，之后不再发送应用帧，最多等待 1 秒后强制结束阻塞连接。载具图像通道不接收 JSON 控制命令，图像仍只保留最新帧。

所有服务端消息包含 `type` 与 `protocol`。未知的可选字段必须被忽略；不支持的主版本必须拒绝并显示升级提示。

## 服务端消息

### `hello`

连接建立后的第一条可靠消息：

```json
{
  "type": "hello",
  "protocol": 1,
  "mapVersion": 1,
  "clientId": "8e5f...",
  "capabilities": ["telemetry.fast", "telemetry.regular", "event.context", "event.vessel", "command.fifo", "multiClient"]
}
```

`clientId` 只用于命令追踪和诊断，不表示角色或控制权。

`mapVersion: 1` 表示支持下述地图订阅；没有该字段的旧服务端不支持地图页。它是可选能力，不改变主协议版本。

### `kos.terminal`

服务端检测到 kOS 终端接口后，才会在 `hello` 中发送 `kosTerminalVersion: 1`。客户端打开终端页时向 `/ws/realtime` 发送 `{"type":"kos.subscribe","active":true}`，离开时发送 `active:false`。订阅只影响当前连接。

有订阅者时，服务端每 250 ms 采集当前载具各处理器的可见字符屏。新订阅收到完整快照，之后只推送发生变化的画面。每个 `processors[]` 条目包含 `id`、`name`、`core`、`mode` 和 `screen`。屏幕文本用换行分隔，保留字符列位置。处理器关机、缺电或尚未初始化时，`screen` 为 `null`。载具没有处理器时列表为空，没有活动载具时 `vesselId` 为 `null`。

### `telemetry.map`

仅向订阅地图的客户端推送，目标频率 1 Hz，使用独立 latest-only 槽。相同时间窗口只计算一次，不同设备可独立选范围。无活动飞行载具时 `available=false`；采集失败返回 `status=capture_failed`，不发送虚构轨迹。

- 上下文：`sequence`、`vesselId`、当前 `ut`、`requestKey`。
- 天体：内部名称 `body`、显示名称 `bodyName`、米制 `radius`、`atmosphere`、`atmosphereDepth`。
- 当前状态：`latitude`、`longitude`（角度）、米制 `altitude`、`apoapsis`、`periapsis`，角度制 `inclination`，`eccentricity` 与秒制 `period`。逃逸轨道的 AP/周期为 `null`。
- 时间窗口：绝对 UT 秒制 `start`/`end`、`automatic`、`defaultReason`（`current`、`atmosphere`、`impact`）、`historyMissing`。
- 预测：`entryUt`、`impactUt`、`impactSource`（`Trajectories`、`terrain`、`sphere` 或 `null`）、`entryTimeUnknown`、`predictionStatus`、`predictionEnd`、`endReason`。不可得的时间为 `null`。
- 底图：`mapKey`、`mapReady`、`mapSource`、`mapStatus`。图片在游戏侧生成和缓存，网络线程不访问 Unity 纹理。
- 航点：`waypointsAvailable` 与 `waypoints` 数组，只包含当前天体上 KSP WaypointManager 已注册且未隐藏的点，不限于当前导航目标。每项含稳定 `id`、原始 `name`、角度制 `latitude`/`longitude`、米制 `altitude`，以及 `navigating`、`onSurface`、`custom`。原版和通过原生列表注册的第三方航点均支持；不依赖第三方 Waypoint Manager DLL。读取失败时数组为空且 `waypointsAvailable=false`，不影响轨迹通道。
- 目标载具：新增可选 `target` 对象，跟随 KSP 当前目标；对接口映射到所属载具，星球目标和自身目标视为无目标载具。包含 `available`、无连字符 `id`、原始 `name`、`body`/`bodyName`、`onSurface`、角度制 `latitude`/`longitude`、米制 `altitude`、`status`、`endReason`、`historyMissing` 和同格式的 `segments`。无目标为 `status=none`；其他天体为 `status=other_body`、`available=false`，坐标为 `null` 且无轨迹；失败为 `status=unavailable`，不阻断本载具地图。旧服务端缺失整个字段时，前端提示升级而不是声称未选目标。
- 诊断：`mapReadbackMs` 包含本张底图首次纹理读取、UV 校准和 GPU 回读的主线程耗时；`mapEncodeMs` 是后台 PNG 编码耗时。它们不是每秒重复绘图的耗时。
- `segments`：每项含 `source`（`history`、`orbit` 或 `atmosphere`）、`dashed` 与 `points`。每个点为 `[UT, latitude, longitude, altitude]`；坐标是上方为北的地固经纬度，高度以米计、相对平均半径。

服务端按每个点的高度分段：`h ≤ 0.1R` 实线，`0.1R < h ≤ 12R` 虚线，`h > 12R` 隐藏。`12R = 6D`，不是距天体中心的距离。隐藏区域两端不得连接，客户端还必须在 ±180° 经线断开路径。

自动范围：普通飞行从当前 UT 起 5 小时；有可得的大气进入时刻时，从进入前 600 秒起 3 小时；无大气且 PE < 0、撞击时刻可得时，从撞击前 10800 秒起 3 小时。若加载时已在大气中且没有进入记录，不能把加载时刻伪装成进入时刻；返回 `entryTimeUnknown=true`，保留从当前起的默认范围。过去轨迹仅来自本次活动载具上下文的实际采样；缺失历史不由当前轨道倒推补画。

`status` 包含 `ready`、`missing_aero`、`missing_impact`、`above_height_limit`、`landed`。`endReason` 可为 `soi`、`impact`、`prediction_end`、`maneuver` 或 `atmosphere`。若大气预测不可用，只画进入大气前的真空轨迹；载具已在大气内时不以真空椭圆替代气动预测。无大气且 PE < 0 但撞击时刻不可得时，保留已记录历史，不延长可能穿地的真空轨道。Trajectories 不足以覆盖整个范围时不自行延长其结果。

`target.status` 为 `ground`（着陆/溅落，位置标记，无轨迹）、`orbit`（地固轨道轨迹）、`atmosphere`（当前位于大气内，仅位置）、`missing_impact`（撞击时刻不可得，仅位置），以及上述 `none`/`other_body`/`unavailable`。目标使用当前窗口的未来部分，从 `max(start, ut)` 起算，不倒推目标历史；选择过去窗口时 `historyMissing=true`。目标轨迹遵循相同 0.1R/12R 高度裁切，在下一个机动、SOI 切换、大气入口或无大气地形撞击处停止。不得把活动载具的 Trajectories 预测套给目标。前端紫色目标图层可独立显隐，定位目标仅改变网页视角，不发送目标选择或载具控制命令。

### `telemetry.fast`

服务端以 KSP 物理快照为来源。该消息采用 latest-only 语义：未发送的旧帧可被新帧覆盖，不补传过时帧。

| 字段 | 单位/类型 | 语义 |
|---|---|---|
| `sequence` | int64 | 服务启动期内单调递增的快照序号 |
| `ut` | s | KSP Universal Time |
| `met` | s | 当前载具 Mission Elapsed Time；无载具时为 0 |
| `scene` | string | KSP 场景 |
| `vesselId` | string/null | 当前载具 GUID |
| `vesselName` | string/null | 当前载具名称 |
| `altitude` | m | 海平面高度 |
| `radarAltitude` | m | 雷达/地形高度 |
| `surfaceSpeed` | m/s | 地表参考系速度 |
| `verticalSpeed` | m/s | 垂直速度，向上为正 |
| `heading` | deg | 航向 `[0, 360)` |
| `pitch` | deg | 俯仰 `[-180, 180]` |
| `roll` | deg | 滚转 `[-180, 180]` |
| `throttle` | ratio | 油门 `[0, 1]` |
| `geeForce` | g | 当前 G 力 |
| `dynamicPressureKpa` | kPa | 飞行动压 |

非有限浮点值序列化为 `null`，不得输出非标准 JSON 的 `NaN` 或 `Infinity`。

### `telemetry.flightPanel`

5 Hz、latest-only 的 MechJeb 同源 Flight Pannel 快照。包含当前本机配置中的全部只读项：轨道、地表、性能、载具、飞行数据和目标距离；数值字段保留底层单位，倒计时、Biome、坐标与 MechJeb 组合摘要保留公开 API 返回文本。三项操作（自动分级、太阳能板、天线）归入控制/状态协议，不伪装成只读遥测。

### `telemetry.automation`

5 Hz、latest-only 的节点和自动驾驶权威状态。`maneuverNodes` 是当前 KSP 机动节点的完整有序数组，每项包含 `ut` 与 `deltaV`；`maneuverNodeCount`、`nextNodeUt`、`nextNodeDeltaV` 保留为快速摘要。消息还包含：

- Node Executor、Smart A.S.S.、自动发射、自动交汇、自动着陆和自动对接的启用状态；Smart A.S.S. 当前 target 和自动停用配置。自动着陆包含 MJ 当前状态、步骤、下降策略、着陆架/降落伞级数限制，以及预测结果、坐标、ASL 高度、目标偏差、最大阻力、所需 Δv、着陆时间和气动刹车后轨道。自动对接包含速度限制、安全距离覆盖、起始距离覆盖、Force Roll 角度与边界框设置；对接轴数据包含有效性、目标对接口局部坐标系中的有符号 X/Y 偏差、轴向距离与横向合量，它直接由当前目标对接口计算，不依赖自动对接是否已经启动。
- Node Executor 的 `autoWarp` 权威状态；节点规划页与自动控制页显示并修改同一个值。
- 当前 KSP 目标名称、类型、距离、相对速度和目标轨道摘要，以及 MechJeb 地面位置目标的天体、纬度和经度。
- `targetCatalog`：天体层级、其他载具及已加载载具对接口的目录；浏览器按 `parentId` 渲染目标树。
- MechJeb 2.14.3 三种上升制导器的通用及路径专属参数，以及自动交汇的距离、相位轨道数、接近速度和状态。
- 自动着陆预测是否可用、对接步骤、轴向距离和横向合量。
- SAS/RCS/起落架/刹车/灯光、动作组位图、太阳能板、天线和自动分级的权威状态。
- Porkchop revision、计算状态和进度；矩阵本体仍通过 bulk 通道/API 传输。
- `envelope*`：直接来自 MechJeb 2.14.3 Thrust Controller 与全局 Staging Controller 的飞行包线状态，包括终端速度、动压、加速度、最大/最小油门、过热、熄火、点火稳定、RCS 沉降、进气口、平滑油门、差动油门和自动分级。
- `trajectory`：通过运行时桥接读取本机 Trajectories 2.4.5.4 的显示/计算设置、气动模型、撞击时间/位置/速度、最大减速度、目标点与四段下降剖面。没有安装或未就绪时 `available=false`，不影响 ArmorControl 其他功能。

### `recorder.sample`

直接来自 `MechJebModuleFlightRecorder.history` 的新增记录点，字段与 MechJeb 的 18 个 `recordType` 一一对应。每客户端只保留尚未发送的最新增量；初次打开先读取一次 `/api/v1/recorder` 历史，之后只消费 WebSocket 增量。

### `command.ack`

```json
{
  "type": "command.ack",
  "protocol": 1,
  "commandId": "client-generated-id",
  "serverSequence": 18,
  "success": true,
  "code": "ok",
  "message": "..."
}
```

回执在命令经过全局 FIFO 并由 KSP 主线程处理后产生。按钮只能在成功回执或后续权威状态帧到达后确认状态。

### `event.context`

场景或活动载具发生变化时可靠发送，包含 `sequence`、`scene`、`vesselId` 与 `vesselName`。客户端收到后应清空属于旧载具的 Recorder、零件选择、节点预览和未确认危险操作。

### `event.vessel`

同一活动载具的结构摘要发生变化时可靠发送。`changes` 数组可包含 `stage`、`target`、`parts` 与 `crew`；对接、解体等复合事件会表现为其中一个或多个变化。客户端必须把该事件视为“重新拉取对应模块数据”的失效通知，而不是依赖它推断完整物理过程。

### `pong` 与 `error`

`pong.sequence` 原样返回客户端心跳序号。`error` 包含稳定的机器码 `code` 和可显示文本 `message`。

## 客户端消息

### `map.subscribe`

```json
{"type":"map.subscribe","active":true,"automatic":false,"startOffset":-600,"hours":3}
```

`startOffset` 是相对当前 UT 的秒数，正值表示之后，负值表示之前，服务端取整到秒，绝对值不超过 366 天。`hours` 只接受整数 `1`、`3`、`5`、`10`。`automatic=true` 使用上述默认规则；`active=false` 退订。这不是飞行控制命令，不进入控制 FIFO、不修改游戏设置，也不向其他设备同步选中的时间范围。

自动订阅的 `requestKey` 为 `auto`，手动为 `<整秒 startOffset>:<hours>`，用于拒绝刚切换范围后的旧帧。最多同时允许 16 个不同窗口；超额返回 `map_busy`，非法参数返回 `invalid_map_window`，保留先前有效订阅。关闭连接自动退订；客户端在离开地图页或页面隐藏时也应退订。

### `ping`

```json
{"type":"ping","sequence":77}
```

浏览器默认每秒发送一次。它用于测量应用层链路和发现半开连接，不代表用户角色或控制租约。

### `command`

```json
{
  "type": "command",
  "commandId": "8e5f-1720000000-4",
  "name": "noop",
  "sequence": 4
}
```

- 所有客户端的离散命令进入同一个全局 FIFO，`serverSequence` 给出实际入队顺序。
- `commandId` 必须唯一。服务端缓存最近 2048 个完成结果；相同 ID 在排队期间只执行一次并向所有等待者返回同一结果，完成后的重试直接重放原回执。
- 原生 KSP 控制不依赖 MechJeb；`mechjeb.*` 命令在当前载具没有 MechJeb 核心时返回 `mechjeb_unavailable`。

### 控制命令

- `vessel.system.toggle`：参数 `system` 为 `sas`、`rcs`、`gear`、`brakes` 或 `lights`。
- `vessel.actionGroup.toggle`：参数 `group` 为 1–10。
- `vessel.stage`、`vessel.solar.toggle`、`vessel.antenna.toggle`。
- `game.quicksave.load`：通过 KSP 1.12.5 原生 QuickSaveLoad 管线直接加载 `quicksave.sfs`。活动存档含 quicksave 时优先使用；主菜单、启动加载阶段或当前目录缺少 quicksave 时选择最近写入的有效 quicksave。网页要求单击后将确认滑块拖到最右端，文件不存在或 KSP 加载器未就绪时返回失败。
- `vessel.part.engine.setActive`、`vessel.part.engine.setThrustLimit`：用 `partId` + `moduleIndex` 唯一定位一个 `ModuleEngines`；分别显式设置点火状态和 0–100% 推力限制。RCS 不进入引擎数组。
- `vessel.part.gimbal.set`、`vessel.part.rcs.set`、`vessel.part.light.set`、`vessel.part.gear.set`、`vessel.part.cargo.set`：显式设置单个模块状态。起落架兼容原版 WheelDeployment 和当前安装的 KSPWheel，货舱只识别真正的货舱部署动画。
- `vessel.part.gimbal.setLimit`：`partId`、`moduleIndex`、`percent`（0–100），拖动即设置 TVC 限制；不改变锁定状态。`vessel.part.gimbal.set` 的 `enabled` 独立控制锁定/解锁。同零件存在 KIU `ModuleUnifiedGimbalController` 时，两种命令均使用该统一控制器的 `gimbalLimiter` / `gimbalLocked` 和 `ApplyControllerState()`，旧客户端指向下属 Gimbal 的请求也路由至该控制器，避免与 KIU 设置冲突。
- `vessel.partGroup.set`：参数 `kind` 为 `engine`、`rcs`、`light`、`gear` 或 `cargo`，参数 `enabled` 为目标状态；整个载具的批量变更作为一条 FIFO 主线程命令执行。
- `vessel.crew.eva`：用 `crewName` + `partId` 定位当前载具成员，并通过 KSP `FlightEVA` 从所在舱段执行 EVA。网页仅此操作及分级/quicksave 使用单击后滑动到底的确认轨；自动发射页底部的手动分级与控制页调用同一个 `vessel.stage` 命令。
- `vessel.view.mode`：参数 `mode` 为 `state`、`stage`、`heat` 或 `resource`，触发一次低频网格重绘。
- `vessel.view.rotate`、`vessel.view.fit`：切换正交观察平面或重新适配画布，并触发一次网格重绘。
- `vessel.control.set`：`pitch`、`yaw`、`roll` 限幅到 `[-1,1]`，像 KSP 键盘轴一样叠加到当前 FlyByWire 状态，不会主动停止 MechJeb；姿态续期每 100 ms 一次，`holdMilliseconds` 限制到 100–1000 ms，默认 350 ms。`throttle` 限幅到 `[0,1]`，是持久设定值而不是带超时的瞬时轴：主线程接受命令时写入 KSP 原生 `FlightInputHandler.state.mainThrottle` 和当前载具控制状态，不在 FlyByWire 中缓存并重复覆盖。`throttleEnabled=true` 才提交油门；姿态输入传 `false` 并省略 `throttle`，旧客户端省略该布尔字段仍视为明确提交油门。网页油门松手/取消触控后停止续发；后续游戏原生输入和其他设备的明确油门命令正常生效。新版网页要求 `hello.capabilities` 同时包含 `control.independentThrottle` 和 `control.persistentThrottle`，避免误连仍采用临时覆盖语义的 DLL。
- `vessel.control.release`：立即解除 ArmorControl 的 FlyByWire 回调并清空姿态输入，**不写入油门**。释放、超时、断连、隐藏页面都保留最后有效油门，不归零、不恢复接管前的旧值。例如原生 60% → 网页 18% → 释放后仍为 18%；需要关油门时明确发送 `throttleEnabled=true, throttle=0`。当 MechJeb 自动发射、节点执行器或自动着陆启用时，网页油门锁定，服务端忽略油门写入，姿态仍可叠加；不存在 MJ 停止后重新应用旧网页油门的回调缓存。
- `mechjeb.recorder.clear`（兼容别名 `mechjeb.recorder.mark`）：调用 MechJeb Flight Recorder 的 `Mark()`，清除 DLL 与网页的旧历史，并把当前时刻作为新的 T+0。
- `mechjeb.smartass.set`：`target` 使用 MechJeb Smart A.S.S. 枚举名；可带 `pitchOffset`、`yawOffset`、`rollOffset` 和 `autoDisable`。只有 Surface/Surface Velocity 模式接受 Pitch/Yaw 偏移，其余模式只写入 Roll 偏移。`mechjeb.smartass.off` 解除接管。
- `mechjeb.ascent.start`：直接配置并启用本地 MechJeb 2.14.3 的 Ascent Autopilot；除目标高度、倾角、LAN、油门/转向/分级/部署、迎角/动压、滚转与圆化选项外，还按 `ascentPath`（`GRAVITYTURN`、`PVG` 或 `CLASSIC`）写入该制导器的专属路径参数。`launchMode` 支持 `IMMEDIATE`、`COUNTDOWN`、`TARGET_PLANE`、`TARGET_LAN` 与 `RENDEZVOUS`；后三项均要求目标与载具绕同一天体运行。`TARGET_PLANE` 调用 MJ 的最早目标轨道面窗口并解析顺/逆行倾角，`TARGET_LAN` 精确调用目标 LAN 窗口且仅用于 PVG，`RENDEZVOUS` 调用交会相位窗口且仅用于非 PVG；旧客户端的 `TARGET_ORBIT` 作为 `TARGET_PLANE` 兼容别名继续接受。PVG 下 `orbitAltitudeKm` 明确表示 PE，`pvgDesiredApoapsisKm` 表示 AP，且服务端拒绝 AP 低于 PE；`pvgDesiredAttachAltitudeKm` 对应燃尽/轨道插入高度。`mechjeb.ascent.stop` 取消倒计时、清除全部 MJ 发射模式标志并解除上升制导。
- `vessel.view.selectPart`：按 `partId` 设置 VesselView 高亮零件；选择变化只触发一帧重绘。
- `vessel.structure` 中的 `aerodynamicCenter`：来自本地 FAR 0.16.1.2 的当前总气动力与以 CoM 为参考的气动力矩。包含是否可用、是否在当前载具投影内、归一化投影坐标以及相对 CoM 的前/右/上偏移。气动力过低时明确报告不可用。
- `mechjeb.autowarp.set`：参数 `enabled`，直接修改 MechJeb Node Executor 的 `autowarp`。
- `target.set`：参数来自 `targetCatalog` 的 `kind`、`bodyName`、`vesselId`、`partId`，通过 KSP Target Controller 设置天体、载具或对接口目标；`target.clear` 清除目标。
- `mechjeb.rendezvous.start`：参数 `desiredDistance`、`maxPhasingOrbits`、`maxClosingSpeed`，要求有效轨道目标；`mechjeb.rendezvous.stop` 解除自动交汇。
- `mechjeb.landing.configure`：即时写入 MJ 2.14.3 的接地速度、着陆架/降落伞部署及最低级数、RCS 微调，以及着陆预测、气动刹车节点、世界/相机轨迹显示设置。`mechjeb.landing.setTarget` 的参数为 `latitude`、`longitude`，通过 MechJeb Target Controller 的位置目标 API 设置。`mechjeb.landing.target`、`mechjeb.landing.untargeted` 接受同一组设置并启动对应自动驾驶；`mechjeb.landing.stop` 解除接管。
- `telemetry.automation.recoveryEngines` 每秒采集当前已进入物理模拟、且带有 kOS 处理器的载具。每行使用 `partId` 和 `moduleIndex` 标识发动机。无处理器时省略该字段，有处理器但无发动机时发送空数组。`candidate` 表示通过模块状态、空中点火次数和可用推进剂供应筛查。RF 的推进剂状态按模块原文提供。
- 每行的 `thrustKn` 读取 KSP 发动机模块当前的实际推力，单位为 kN。零表示当前无推力，未知值为 null。
- `recovery.retro.start` 让内置 Retro Landing 接管当前活动载具，`recovery.retro.stop` 结束接管。旧版 `recovery.suborbital.start` 和 `recovery.suborbital.stop` 也调用同一控制器。
- `recovery.retro.targeted.start` 锁定当前天体上的导航航点并启动定点模式，使用同一个停止命令。可用性由 `retroLanding.canStartTargeted` 返回，接管后 `retroLanding.targeted` 提供航点、阶段、计划 AOA、滚转角、剩余 Boostback 速度增量和回退原因。
- `recovery.retro.vessel.start` 使用同一天体上的当前已着陆 KSP 目标载具。可带上面板显示的 `expectedTargetVesselId`，以便在目标切换时拒绝启动。配置项 `vesselTargetEastOffset` 和 `vesselTargetNorthOffset` 单位为米，正值分别朝东和朝北。接管时将偏移后的地面坐标锁定为目标。
- `recovery.retro.configure` 接受 `field` 与字符串形式的 `value`。`boostbackMaxG`、`entryMaxG`、`maxG` 分别为返航、再入、着陆的推力过载上限。`boostbackStartAoa` 以度表示初始点火夹角，`boostbackFineKm` 以 km 表示返航末段微调距离。其余字段为 `finalSeconds`、`roll`、`coastPitch`、`coastPitchMin`、`coastPitchMax`、`maxIgnitionKm`、`entryAltitudeKm`、`entrySpeed`、`optimizeFuel`、`optimizeRecoveryTrajectory` 及目标偏移。联合轨迹求解默认关闭。`recovery.retro.defaults.save` 保存当前值为默认值，`recovery.retro.defaults.reset` 恢复已保存的默认值。
- `telemetry.automation.retroLanding` 返回可用状态、当前参数、制导读数及箭底视图。`flight` 中净空用米，速度用米每秒，点火倒计时用秒，攻角用度。`engineBay.engines[]` 按 `partId` 和 `moduleIndex` 区分模块，省略已确认无法再点火且已停止工作的发动机。喷口和实时重心 `engineBay.massCenter` 均为相对载具控制点投影的 `[x,z]`，单位为米。`commanded` 表示控制器选择的发动机，`producing` 依据实际推力判断。推力单位为 kN。
- 固体发动机在纳入制导目录前过滤。反推着陆的箭底视图、推力汇总和 `recoveryEngines` 明细仅包含非固体发动机。
- `fixedBurn` 表示其余点火与供油筛查已通过，但 KSP 模块同时设置了固定油门和禁止关机。清单内的零件 TVC 限幅来自同一载具最新的 `vessel.structure.parts[].tvcControls`。百分比表示游戏控制器的限幅设置。点击发动机名称会打开载具页，定位该零件及对应模块。
- RF 压送式发动机报告供压不足时，清单状态为 `lowFeedPressure`。供压读数尚未初始化时为 `unavailable`。推进剂稳定性沿用 RF 单独报告的状态。
- `kosRecoveryTargetKind`、`kosRecoveryLatitude` 和 `kosRecoveryLongitude` 表示正在运行的 ChrisGNC 回收程序当前采用的位置。`kosRecoveryTargetSource` 为 `program` 时，坐标直接取自该处理器中已解析的 kOS 地理坐标，网页显示六位小数。仅在无法读取原生目标时回读活动终端的回收页，来源为 `terminal`，显示其原有的四位小数。程序退回解释器、运行其他已识别的脚本、或多个处理器同时给出目标时，不选择其中一个作为当前目标。
- `kosRecoveryReferenceLatitude` 和 `kosRecoveryReferenceLongitude` 表示用来计算偏移的任务目标。`kosRecoveryReferenceSource` 为 `configuration` 时，使用该回收程序任务配置中的原始指定坐标。`program` 或 `terminal` 表示首次读到的固定坐标或航点，或者移动目标本次的有效位置。程序随后改降时，已确定的固定参考点会保留。仅有自动自然落点时没有指定参考点。
- `kosRecoveryMiss` 是从参考点到同一天体上 Trajectories 预计落点的地表距离（米）。`kosRecoveryBearing` 是从参考点朝预计落点的方位，真北为 0°，正东为 90°。同一程序继续运行时，终端清屏不影响已记录的固定参考点。坐标缺失的移动目标、没有有效预计落点或参考点属于另一天体时，偏移和方位为 null。MJ 自己的目标和预测使用单独的 `landingPredictionTargetDistance` 和 `landingPredictionTargetBearing`。
- 装有 kOS 的载具没有 ChrisGNC 指定参考点时，网页可显示 Trajectories 在当前天体的目标。`trajectory.targetOnVesselBody` 表示此目标属于当前载具所在的天体。载具在空中且预测触地时间在未来时，网页读取同一预测的 `impactTargetDistance` 和 `targetImpactBearing`，分别显示距离及从目标朝预计落点的方位。
- `recoverySurfaceState` 读取 KSP 载具状态，可为 `Prelaunch`、`Airborne`、`Landed` 或 `Splashed`。
- 在 MJ 发射制导自动分离后，切换到装有 kOS 的一级，再发送 `recovery.suborbital.start`。ArmorControl 会关闭该载具上正在运行的 MJ 飞控，取得一级的控制权，并通过 KSP 原版 SAS 和飞行输入控制姿态与油门。启动要求载具已经离地。持续接地或溅落、手动中止（`recovery.suborbital.stop`）、切换载具或退出飞行均释放控制。启动与中止命令使用当前活动载具 ID。
- `suborbitalPhase` 报告当前阶段，`suborbitalActive` 表示是否仍在接管。`suborbitalAirSource` 标明当前使用 Trajectories 的 FAR 预测、FAR 实际气动力、FAR 载具模型、真空或正在等待气动数据。`suborbitalDrag` 是 FAR 沿气流方向测得的减速度，单位为 m/s²，无有效实测值时返回 null。`suborbitalEngineCount` 和 `suborbitalBankChanges` 分别表示受控组合的发动机数和已用的组合切换次数。各台发动机的实际推力见载具页，`recoveryEngines` 给出点火与 RF 状态。
- `suborbitalController` 在接管时为 `ArmorControl`，`suborbitalThrottle` 为本次下达给 KSP 的归一化油门指令。释放后两项为 null。原生 MJ 2.14.3 的飞控输入在交接时停用，回收结束后恢复其原先的输入开关；已停止的 MJ 任务需手动重新启动。用户的 MJ 飞行包线配置独立保留。
- `suborbitalWaitReason` 在回收控制器等候发动机时给出具体原因。客户端应区分油门指令和物理推力，也应保留小于 1% 的非零油门读数。
- 海上回收按首次软触水验收，记录 KSP 首次进入 `SPLASHED` 前后的速度和该时刻的零件完整性。首次触水时切断回收发动机，接触状态持续后释放飞控。入水后的倾倒可以接受。
- `mechjeb.docking.configure`：即时写入 MJ 2.14.3 自动对接设置但不启动接管。参数为 `speedLimit`、`overrideSafeDistance`、`safeDistance`、`overrideStartDistance`、`startDistance`、`forceRoll`、`roll`、`drawBoundingBox`；其中 MJ 内部历史字段名 `overrideTargetSize/overridenTargetSize` 实际对应原生面板的 Override Start Distance。`mechjeb.docking.start` 接受相同参数并启动自动对接；旧客户端的 `overrideTargetSize/targetSize` 参数继续作为起始距离兼容别名；`mechjeb.docking.stop` 解除接管。
- `mechjeb.maneuver.create`：参数 `operation` 与该 Operation 的字段；`timeReference` 直接使用 MechJeb `TimeReference` 名称，`X_FROM_NOW` 可带 `leadTime`。`replaceLast` 在成功求解后替换最后节点，`execute` 将“创建并执行”作为一个 FIFO 原子命令。新建节点以现有最后节点的 `nextPatch` 为规划轨道。
- `mechjeb.porkchop.solve` 异步生成真实转移代价矩阵；默认时间范围与 MechJeb 2.14.3 `OperationAdvancedTransfer.ComputeTimes` 一致：出发窗口为 1.5 个会合周期，最短飞行时间 3600 秒，最长飞行时间为名义转移时间的 2 倍。服务端从 `MechJebModuleTargetController.Target` 获取目标天体，并把因 FIFO 延迟而落后于当前 UT 的最早出发时刻向前钳制。`mechjeb.porkchop.create` 接受矩阵索引以及同样的 `replaceLast` / `execute` 原子语义。未完成真实解算时网页不生成估算值。
- `mechjeb.node.executeOne`、`mechjeb.node.executeAll`、`mechjeb.node.abort`、`mechjeb.node.removeAll` 与 `mechjeb.autostage.toggle` 由对应 MechJeb 模块执行。
- `mechjeb.envelope.set`：验证后写入 MechJeb Thrust Controller 设置；省略字段保留游戏当前值。数值参数为 `maximumDynamicPressureKpa`、`maximumAcceleration`、`maximumThrottlePercent`、`minimumThrottlePercent`、`flameoutSafetyPercent`、`smoothingTime`；布尔参数为 `dynamicPressure`、`acceleration`、`maximumThrottle`、`minimumThrottle`、`preventOverheat`、`terminalVelocity`、`preventFlameout`、`preventUnstableIgnition`、`autoRcsUllage`、`smoothThrottle`、`manageIntakes`、`differentialThrottle`；`autoStage` 写入全局 Staging Controller。网页只提交有修改的字段，其余字段继续回读；成功回执和一致的后续遥测共同确认已保存，失败/超时保留草稿供重试或放弃。
- `trajectories.settings.set`：写入 Trajectories 的 `DisplayTrajectories`、`DisplayTrajectoriesInFlight`、`AlwaysUpdate`、`DisplayCompleteTrajectory`、`BodyFixedMode`、`AutoUpdateAeroDynamicModel`、`UseCache`、`IntegrationStepSize`、`MaxPatchCount` 与 `MaxFramesPerPatch`，并调用插件自身保存逻辑。

网页显示开关只提交对应布尔参数（以及 `display`/`displayInFlight` 的必要联动），不会携带尚未应用的计算数值草稿。数值参数通过 `integrationStep`、`maxPatches`、`maxFramesPerPatch` 提交；编辑中的字段保留本地值，其余字段跟随权威遥测。
- `trajectories.profile.set`：写入 Entry、High、Low、Final 四段下降剖面。每段分别传 `mode`（`VELOCITY` 或 `HORIZON`）、`retrograde` 和角度制数值 `angle`；桥接层按 Trajectories API 约定转换为弧度。
- `trajectories.target.set`：用 `latitude`、`longitude`、`altitude` 设置手动撞击目标；`trajectories.target.clear` 清除目标；`trajectories.update` 请求插件立即重算。

控制命令仍通过全局 FIFO 接收。姿态输入是短时有效状态，页面隐藏、活动载具变化或续期超时后清空并释放回调；连接断开且没有续期时最迟在有效期结束后释放。油门是保留最后值的设定，停止接管不等于关油门。断连后若需要改变油门，应使用游戏原生控制或另一台设备。

## 背压与可靠性

- `hello`、命令回执、错误、结构事件必须可靠排队。
- 快速遥测每客户端只保留一份尚未发送的最新帧。
- Recorder 与 Porkchop 使用独立 bulk 通道，避免大消息阻塞实时通道。
- 页面分别记录 WebSocket 消息、`telemetry.fast`、`telemetry.regular` 与 `pong` 的到达时间。快速遥测超过 1 秒未更新时，即使心跳仍正常也必须标记“遥测延迟”；连接关闭后进入演示/重连状态，不继续显示为实时。
- 客户端收到不支持的 `hello.protocol` 后停止自动重连并显示版本不兼容；用户手动重连可重新执行协商。

## 服务配置与采样

`ArmorControl/settings.cfg` 控制服务启动参数：`enabled`、`autoStartServer`、`bindAddress`、`port`、`fastTelemetryHz`、`regularTelemetryHz` 与 `accessToken`。默认随 DLL 加载自动启动；用户仍可通过 KSP 原生工具栏的 ArmorControl 面板设置端口并启动/停止服务。默认监听 `0.0.0.0:8765`，快速/常规遥测分别为 30 Hz 与 5 Hz。快速频率有效范围为 1–60 Hz，常规频率为 1–20 Hz；采样仍只在 KSP 主线程执行。将 `accessToken` 留空会关闭鉴权，只建议用于受控的本机调试。

`GET /health` 的 `metrics` 返回累计的快速/常规采样数量、采样平均与峰值毫秒，以及快速 JSON 序列化平均与峰值毫秒。它用于 30/60 Hz 帧预算验收，不参与飞行控制。

`structureSamples` 统计实际完成的零件快照采集。`structureCaptureAverageMs` 和 `structureCaptureMaximumMs` 计入零件扫描、成员、资源、动态动作、FAR 和快照发布。`regularCycleAverageMs` 与 `regularCycleMaximumMs` 覆盖完整常规循环，包括基础常规遥测、零件、记录仪、Flight Panel 和自动驾驶。所有时长以毫秒计，累计值包含菜单阶段。

新增可选 `mapMetrics`：`captureSamples`、`captureAverageMs`、`captureMaximumMs` 为有地图订阅时的主线程采集/预测/序列化统计，首次底图处理包含在内；`cachedReadbackMaximumMs`、`cachedEncodeMaximumMs` 为仍在缓存中的底图处理峰值；`activeWindows` 为当前去重后的订阅窗口数。未打开地图时不生成底图或预测，诊断读取不会触发游戏计算。

## 按需结构与历史 API

- `GET /api/v1/crew`：只返回当前活动载具成员、职业、等级、所在零件/舱段、载具容量，以及逐人的 EVA 可用状态/原因。
- `GET /api/v1/vessel`：返回当前载具完整零件树、温度、资源和模块名称，并为每个零件返回带稳定模块索引的 `engines` 与 `toggles`。引擎包含点火、重启/关机能力、推力限制和对应 Gimbal；`toggles.kind` 独立区分 `rcs`、`light`、`gear`、`cargo`。协议不设零件数量上限。

每个 `engines[]` 新增 `currentThrust`（kN）、`currentThrottle`（0–1）、`enabled`（模块是否启用）、`operational`、`flameout`、`status` / `statusDetail`（引擎自身的状态报告），以及 `operatingState`：`running` / `idle` / `off` / `flameout` / `disabled` / `unavailable`。`ignited` 仍表示激活状态，不等于正在产生推力。模块启用且实际推力大于 0.000001 kN 时判定正在推进，包含停机后的残余推力；未启用的多模式模块不算运行。旧 DLL 缺少这些字段时，网页不推测实际推力。

引擎数据随零件快照约 5 Hz 更新；列表局部更新，不重建筛选/选中行。正在编辑推力限制时，状态和实际推力读数仍更新。载具图在活动引擎状态下约 1 Hz 重绘；推进开始/结束触发重绘，尾焰与网格使用同一帧投影，按喷口方向和实际推力绘制简化图形，不模拟粒子效果。

`engines[].currentIsp` 单位秒，读取当前引擎 `realIsp`（包括本地 RealFuels/SolverEngines 写入的实时值），不以真空/海平面曲线值代替；0 或缺失时前端显示无读数。每个零件新增 `tvcControls[]`：`moduleIndex`、`kind`（`stock` / `kiuUnified`）、`name`、`limit`（百分比）、`enabled`、`available`、`gimbalCount`。KIU 统一控制器只出现一条，作用于该零件的全部 Gimbal；非 KIU 零件返回每个原版 Gimbal，包含无引擎的 TVC 支架零件。控制器不兼容或禁用时不暴露可写的下属替代控件。旧 DLL 没有 `tvcControls` 时只保留旧开关，不虚构可用的限制条。
- `GET /api/v1/vessel-image.jpg`：返回最近一次载具投影，主要用于诊断；正式网页使用 `/ws/vessel`，不轮询此端点。
- `GET /api/v1/planet-map?key=<mapKey>`：获取已缓存的 2048×1024、经纬度对齐的 PNG 颜色底图。需要时携带与其他 API 相同的访问令牌。`key` 只查内存缓存，不解释为文件路径；未就绪/已淘汰返回 404。每个底图加载一次，轨迹变化不重新请求图片。
- `GET /api/v1/recorder`：返回当前 3000 点记录窗口，只在首次打开或上下文重置后请求。
- `GET /api/v1/recorder.csv`：以 MechJeb 的 18 列顺序导出同一记录窗口。

这些端点不是高频轮询通道。完整 `vessel.structure` 快照随实时 WebSocket 的 regular 频率更新；网格只在首次观看、载具/模式/观察方向变化时重绘，并以 5 秒一次作兜底。Recorder 通过 `recorder.sample` 增量续接。
