"""Join native Final physics frames to the desktop capture window."""

from bisect import bisect_left
import heapq
import json
import math


def read_records(path):
    with path.open(encoding='utf-8-sig') as stream:
        for line in stream:
            yield json.loads(line)


def vessel_key(value):
    return str(value).replace('-', '').casefold()


def attach_final_samples(folder, directory):
    source = folder / 'telemetry.jsonl'
    begin = end = identity = None
    anchors = []
    for row in read_records(source):
        if row['kind'] == 'begin':
            begin = row.get('unix_ms')
        elif row['kind'] == 'end':
            end = row.get('unix_ms')
        elif row['kind'] == 'vessel':
            identity = (row['save'].casefold(), vessel_key(row['vesselId']))
        elif row['kind'] == 'fast' and not row['ut_estimated']:
            anchors.append((row['wall_s'], row['ut'], row['segment']))
    if begin is None or end is None or identity is None or not anchors:
        return 0

    times = [wall for wall, _, _ in anchors]
    samples = []
    for path in directory.glob('flight-final-*.jsonl'):
        try:
            if path.stat().st_mtime_ns // 1_000_000 < begin:
                continue
            with path.open('rb') as trace:
                for line in trace:
                    if not line.endswith(b'\n'):
                        continue
                    try:
                        data = json.loads(line)
                        when = data['unixMs']
                        ut = data['ut']
                        if (not begin <= when <= end or not math.isfinite(ut) or
                                (data['save'].casefold(), vessel_key(data['vesselId'])) != identity):
                            continue
                    except (ValueError, AttributeError, TypeError, KeyError):
                        continue
                    wall = (when - begin) / 1000
                    position = bisect_left(times, wall)
                    adjacent = anchors[max(0, position - 1):position + 1]
                    # UT can repeat after a quickload. Use the neighbouring IPC
                    # samples in wall time, with their UT to resolve the boundary.
                    _, _, segment = min(adjacent, key=lambda anchor: (abs(anchor[1] - ut), abs(anchor[0] - wall)))
                    samples.append(dict(kind='final', wall_s=wall, segment=segment, ut=ut,
                                        ut_estimated=False, data=data))
        except OSError:
            continue
    if not samples:
        return 0

    def order(row):
        return row['wall_s']

    samples.sort(key=order)
    merged = source.with_suffix('.merge')
    with merged.open('w', encoding='utf-8') as target:
        for row in heapq.merge(read_records(source), samples, key=order):
            target.write(json.dumps(row, ensure_ascii=False) + '\n')
    merged.replace(source)
    return len(samples)
