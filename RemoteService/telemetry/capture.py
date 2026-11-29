"""Read-only KSP telemetry and offline exports for the desktop recorder."""

import csv
from datetime import datetime, timezone
import json
import math
from pathlib import Path
import time


HERE = Path(__file__).resolve().parent

# Fast telemetry anchors untimestamped IPC responses. Each cycle alternates
# between a fast sample and the oldest outstanding secondary channel.
INTERVALS = {'status': .6, 'parts': .65, 'panel': .65, 'regular': .75,
             'automation': 2.2, 'landingReadback': 2.4, 'kos': 4}
STATUS_FIELDS = ('vesselId', 'situation', 'altitude', 'radarAltitude', 'verticalSpeed', 'surfaceSpeed',
                 'partCount', 'warp', 'uprightDegrees', 'throttle')

# Each entry gives a plotted unit, the visible label and its source field.
GROUPS = (
    ('高度', 'm', (('海拔', 'fast.altitude'), ('雷达高度', 'fast.radarAltitude'), ('底部离地', 'panel.altitudeBottom'))),
    ('速度', 'm/s', (('地速', 'fast.surfaceSpeed'), ('水平速度', 'regular.horizontalSurfaceSpeed'),
                      ('垂直速度', 'fast.verticalSpeed'), ('轨道速度', 'panel.orbitalSpeed'))),
    ('姿态', '°', (('Pitch', 'fast.pitch'), ('Yaw / 航向', 'fast.heading'), ('Roll', 'fast.roll'),
                    ('偏离竖直', 'status.uprightDegrees'))),
    ('Final 姿态跟踪', '°', (('实际倾角', 'final.bodyTiltDeg'), ('原始目标', 'final.rawTiltDeg'),
                            ('限幅后目标', 'final.targetTiltDeg'), ('倾角上限', 'final.tiltLimitDeg'),
                            ('指向误差', 'final.aimErrorDeg'), ('Roll 误差', 'final.rollErrorDeg'))),
    ('Final 姿态角速度', '°/s', (('目标转动', 'final.aimSlewDegS'), ('目标转动限值', 'final.aimRateLimitDegS'),
                                ('机体 Pitch', 'final.bodyRateDegS.x'), ('机体 Roll', 'final.bodyRateDegS.y'),
                                ('机体 Yaw', 'final.bodyRateDegS.z'), ('Pitch / Yaw 控制限值', 'final.bodyRateLimitDegS'),
                                ('Roll 控制限值', 'final.rollRateLimitDegS'))),
    ('Final TVC', '°', (('受限喷管最大实际偏转', 'final.tvcDeflectionDeg'), ('组合偏转上限', 'final.tvcLimitDeg'))),
    ('Final 制动', 'm/s²', (('请求横向', 'final.requestedLateralMps2'), ('实际横向推力', 'final.actualLateralMps2'),
                             ('请求向上', 'final.requestedUpMps2'), ('实际向上推力', 'final.actualUpMps2'))),
    ('气流角', '°', (('迎角 AoA', 'panel.angleOfAttack'), ('侧滑角', 'panel.angleOfSideslip'))),
    ('质量', 't', (('当前质量', 'regular.mass'), ('干质量', 'panel.dryMass'))),
    ('发动机推力', 'kN', (('实际总推力', 'parts.totalThrust'),)),
    ('主油门', '%', (('主油门', 'derived.throttlePercent'),)),
    ('载荷', 'g', (('过载', 'fast.geeForce'),)),
    ('大气压力', 'kPa', (('动压', 'fast.dynamicPressureKpa'), ('静压', 'regular.staticPressureKpa'))),
    ('马赫数', 'Ma', (('马赫数', 'regular.mach'),)),
    ('物理与时间加速', '倍', (('时间倍率', 'status.warp'),)),
    ('载具与发动机', '个', (('零件数', 'status.partCount'), ('产推发动机数', 'parts.enginesFiring'),
                             ('分级', 'regular.currentStage'))),
)


def number(value):
    return isinstance(value, (int, float)) and not isinstance(value, bool) and math.isfinite(value)


def capture(folder, stop, notify, read):
    """Capture until Stop, retaining gaps when the chosen vessel is unavailable."""
    began = time.monotonic()
    bound = None
    segment = 0
    last_ut = None
    pending_break = False
    waiting = None
    count = 0
    latest = {}
    due = dict.fromkeys(INTERVALS, 0.0)

    with (folder / 'telemetry.jsonl').open('x', encoding='utf-8', buffering=1) as stream:
        def write(kind, **fields):
            stream.write(json.dumps({'kind': kind, 'wall_s': round(time.monotonic() - began, 3),
                                     **fields}, ensure_ascii=False) + '\n')

        write('begin', utc=datetime.now(timezone.utc).isoformat(), unix_ms=time.time_ns() // 1_000_000)
        while not stop.is_set():
            now = time.monotonic()
            channel = min(due, key=due.get)
            cycle = ('status',) if bound is None else ('fast', channel) if due[channel] <= now else ('fast',)
            for kind in cycle:
                if stop.is_set():
                    break
                try:
                    if kind == 'status':
                        reply = read('status')
                    elif kind == 'parts':
                        reply = read('parts', **bound)
                    else:
                        reply = read('telemetry', kind=kind, **bound)

                    if stop.is_set():
                        break

                    if not reply.get('ok') or not reply.get('flightReady'):
                        raise RuntimeError(reply.get('error') or '等待 KSP 进入载具飞行界面')
                    identity = {key: reply[key] for key in ('save', 'vesselId')}
                    if bound is None:
                        bound = identity
                        latest['vessel'] = reply.get('vesselName') or bound['vesselId']
                        write('vessel', name=latest['vessel'], **bound)
                    elif identity != bound:
                        raise RuntimeError('正在等待本次采集的载具')

                    if kind == 'status':
                        data = {key: reply.get(key) for key in STATUS_FIELDS}
                    elif kind == 'parts':
                        data = [{'id': part['id'], 'name': part['name'], 'engines': part['engines']}
                                for part in reply.get('parts', [])]
                    else:
                        data = json.loads(reply['response'])
                        if not isinstance(data, dict) or data.get('vesselId') != bound['vesselId']:
                            continue

                    source_ut = data.get('ut') if isinstance(data, dict) else None
                    if kind == 'fast' and number(source_ut):
                        if last_ut is not None and (pending_break or source_ut < last_ut - .01):
                            segment += 1
                        pending_break = False
                        waiting = None
                        if last_ut == source_ut and count:
                            continue
                        last_ut = source_ut
                        count += 1
                        latest.update({key: data.get(key) for key in ('pitch', 'heading', 'roll')})
                    elif kind == 'panel':
                        latest['aoa'] = data.get('angleOfAttack')
                    elif kind == 'regular':
                        latest['mass'] = data.get('mass')
                    elif kind == 'parts':
                        latest['thrust'] = sum(max(0, e['thrust']) for p in data for e in p['engines'])
                    write(kind, data=data, segment=segment, ut=source_ut if number(source_ut) else last_ut,
                          ut_estimated=not number(source_ut))
                    notify('state', {**latest, 'count': count, 'wall_s': time.monotonic() - began})
                except (OSError, RuntimeError, ValueError, TimeoutError, TypeError, KeyError) as error:
                    if kind in ('fast', 'status'):
                        message = str(error)
                        if message != waiting:
                            write('gap', detail=message)
                            waiting = message
                        pending_break = last_ut is not None
                        notify('waiting', '等待 KSP 飞行遥测' if isinstance(error, (OSError, TimeoutError)) else message)
                        stop.wait(.6)
                finally:
                    if kind != 'fast':
                        due[kind] = time.monotonic() + INTERVALS[kind]
            stop.wait(.035)
        write('end', reason='manual_stop', unix_ms=getattr(stop, 'unix_ms', None) or time.time_ns() // 1_000_000)


def scalars(data, path):
    """Arrays such as predicted path geometry remain in the raw log."""
    for key, value in data.items():
        channel = f'{path}.{key}'
        if key in ('protocol', 'sequence', 'ut', 'unixMs'):
            continue
        if number(value) or isinstance(value, bool):
            yield channel, int(value) if isinstance(value, bool) else value
        elif isinstance(value, dict):
            yield from scalars(value, channel)


def final_scalars(data):
    inactive = set()
    if not data.get('attitudeLimited'):
        inactive.update(('tiltLimitDeg', 'aimRateLimitDegS', 'bodyRateLimitDegS', 'rollRateLimitDegS'))
    if not data.get('tvcLimited'):
        inactive.add('tvcLimitDeg')
    if not data.get('tvcMeasured'):
        inactive.add('tvcDeflectionDeg')
    yield from scalars({key: value for key, value in data.items() if key not in inactive}, 'final')
    for engine in data.get('engines', ()):
        name = f"final.engine.{engine['flightId']}.{engine['moduleIndex']}"
        yield from scalars(engine, name)
        for gimbal in engine.get('gimbals', ()):
            channel = f"{name}.tvc.{gimbal['moduleIndex']}.{gimbal['pivot']}"
            inactive = set()
            if not gimbal.get('hasActuation'):
                inactive.update(('xDeg', 'yDeg'))
            if not gimbal.get('hasDeflection'):
                inactive.add('deflectionDeg')
            yield from scalars({key: value for key, value in gimbal.items() if key not in inactive}, channel)


def export(folder):
    """Write numeric CSV and a self-contained chart from a finished capture."""
    samples = {}
    engine_labels = {}
    name = 'KSP 载具'
    with (folder / 'telemetry.jsonl').open(encoding='utf-8') as source, \
            (folder / 'telemetry.csv').open('w', encoding='utf-8-sig', newline='') as target:
        bounds = {}
        for line in source:
            row = json.loads(line)
            ut = row.get('ut')
            if number(ut):
                lo, hi = bounds.get(row['segment'], (ut, ut))
                bounds[row['segment']] = (min(lo, ut), max(hi, ut))
        offsets = {}
        duration = 0
        for segment, (lo, hi) in sorted(bounds.items()):
            offsets[segment] = duration
            duration += hi - lo
        source.seek(0)
        writer = csv.writer(target)
        writer.writerow(('segment', 'mission_s', 'game_ut', 'ut_estimated', 'wall_s', 'channel', 'value'))
        for line in source:
            row = json.loads(line)
            kind, ut = row['kind'], row.get('ut')
            if kind == 'vessel':
                name = row['name']
            if not number(ut):
                continue
            segment = row['segment']
            seconds = round(offsets[segment] + ut - bounds[segment][0], 4)
            data = row['data']
            if kind == 'parts':
                values = []
                thrusts = []
                for part in data:
                    for engine in part['engines']:
                        key = f"engine.{part['id']}.{engine['index']}"
                        engine_labels[key+'.thrust'] = f"{part['name']} · {part['id']}/{engine['index']}"
                        values.extend(scalars(engine, key))
                        thrusts.append(max(0, engine['thrust']))
                values.extend((('parts.totalThrust', sum(thrusts)), ('parts.enginesFiring', sum(t > 1 for t in thrusts))))
            elif kind == 'final':
                values = final_scalars(data)
            else:
                values = list(scalars(data, kind))
                if kind == 'fast' and number(data.get('throttle')):
                    values.append(('derived.throttlePercent', data['throttle'] * 100))
            for key, value in values:
                samples.setdefault(key, []).append((seconds, value, segment))
                writer.writerow((segment, seconds, ut, int(row['ut_estimated']), row['wall_s'], key, value))

    main = {key for _, _, series in GROUPS for _, key in series}
    engine_thrust = set(engine_labels)
    for points in samples.values():
        points.sort(key=lambda point: point[0])
    chart_data = {'name': name, 'duration': duration, 'groups': GROUPS, 'samples': samples,
                  'engineLabels': engine_labels, 'other': sorted(samples.keys() - main - engine_thrust)}
    packed = json.dumps(chart_data, ensure_ascii=False, separators=(',', ':'), allow_nan=False).replace('<', '\\u003c')
    chart = folder / 'telemetry.html'
    chart.write_text((HERE / 'chart.html').read_text(encoding='utf-8').replace('__TELEMETRY_DATA__', packed),
                     encoding='utf-8')
    return chart, len(samples.get('fast.altitude', []))
