# KSP 控制服务

在 KSP 所在电脑的 Windows 桌面会话中运行。服务可启动或关闭 KSP、调用组件桥、控制遥测采集，以及下载 JSONL、CSV 和交互图。需要 Python 3.10 或更新版本。服务、遥测和图表代码随 ArmorControl 源码提供。

## 组件桥

KSP 的启停由服务直接处理。要读取或操作游戏内的存档与载具，还需加载 KSPComponentControl。已有兼容的安装可以继续使用。此目录下的组件桥提供面向服务的运行功能，供独立安装。

从 KSP 安装目录执行构建。

```powershell
dotnet build 'GameData/ArmorControl/RemoteService/Component/KSPComponentControl.csproj' -c Release
```

将 `BuildArtifacts/ArmorControl/RemoteComponent/bin/KSPComponentControl.dll` 安装到 `GameData/KSPComponentControl/Plugins/`。KSP 在启动时加载该 DLL。独立检出时可传入 `-p:KspRoot=你的安装目录`。同一个安装应使用一份 KSPComponentControl。

## 配置和启动

在 KSP 安装目录运行一次初始化，再启动服务。

```powershell
python 'GameData/ArmorControl/RemoteService/service.py' init --port 18771
python 'GameData/ArmorControl/RemoteService/service.py' serve
```

配置 `config.json` 和密钥 `config.key` 与 `service.py` 同目录。`listenIp` 默认是 `127.0.0.1`。修改 `listenIp` 或 `port` 后重启控制服务。需要从可信局域网访问时，可以填写 KSP 电脑的 IPv4 地址。`gameRoot` 指向包含 `KSP_x64.exe` 和 `GameData` 的目录。在其他位置运行时也可通过 `--game-root` 指定该目录。

从旧目录迁移时，可以继续使用原密钥和端口。配置里的旧 `recorderDirectory` 字段由本目录下的采集代码代替。现有遥测仍读取 KSP 安装目录下的 `BuildArtifacts/KSPTelemetryRecorder`。

## 调用

每个请求都使用 `Authorization: Bearer <key>`。

```powershell
$servicePath = 'GameData/ArmorControl/RemoteService'
$config = Get-Content -Raw "$servicePath/config.json" | ConvertFrom-Json
$key = (Get-Content -Raw "$servicePath/config.key").Trim()
$auth = @{ Authorization = "Bearer $key" }
$base = "http://$($config.listenIp):$($config.port)"
Invoke-RestMethod "$base/v1/status" -Headers $auth
```

监听 `0.0.0.0` 时，用实际 IPv4 地址访问服务。

| 方法和路径 | 操作 |
| --- | --- |
| `GET /v1/status` | 查看 KSP 进程、游戏场景和采集状态 |
| `POST /v1/ksp/start` | 启动可见的 KSP，或返回该安装的现有进程 |
| `POST /v1/ksp/stop` | 请求正常关闭 KSP 并结束本服务的采集 |
| `POST /v1/control` | 按 JSON 中的 `op` 调用游戏内组件 |
| `POST /v1/telemetry/start` | 开始采集，可提前进入等待 |
| `POST /v1/telemetry/stop` | 停止采集并导出文件 |
| `GET /v1/telemetry/status` | 查看这一轮记录的 ID、状态与样本数 |
| `GET /v1/recordings` | 列出已完成的记录和可下载文件 |
| `GET /v1/recordings/{id}/{file}` | 下载 `telemetry.jsonl`、`telemetry.csv` 或 `telemetry.html` |

组件操作支持 `status`、`saves`、`snapshots`、`craft`、`vessels`、`parts`、`telemetry`、`load`、`spacecenter`、`launch`、`focus`、`checkpoint` 和 `armor`。`parts`、`telemetry`、`checkpoint` 和 `armor` 使用状态接口读到的存档名和载具 ID。`armor` 的 `name` 对应 ArmorControl 船载命令，`params` 是该命令的参数对象。对应回执的 `response` 字段包含原始 JSON 字符串。

```powershell
$flight = (Invoke-RestMethod "$base/v1/status" -Headers $auth).component
$body = @{ op = 'telemetry'; save = $flight.save; vesselId = $flight.vesselId; kind = 'fast' } | ConvertTo-Json
Invoke-RestMethod "$base/v1/control" -Method Post -Headers $auth -ContentType 'application/json' -Body $body

Invoke-RestMethod "$base/v1/telemetry/start" -Method Post -Headers $auth
$result = Invoke-RestMethod "$base/v1/telemetry/stop" -Method Post -Headers $auth
# 等待 /v1/telemetry/status 返回 complete
Invoke-WebRequest "$base/v1/recordings/$($result.id)/telemetry.csv" -Headers $auth -OutFile telemetry.csv
```

一轮采集绑定首次进入的有效载具。切换载具后会等待原载具。独立游戏进程关闭后，服务仍可列出和下载已完成的记录。
