#!/usr/bin/env python3
"""Read-only health scan of an Emby media library.

Usage:
  emby_scan.py scan ROOT --out DIR [--only TEXT] [--limit N] [--workers N]
                    [--step-mib N] [--quiet-hours 17-24]
  emby_scan.py report --out DIR

Never writes inside ROOT. Results go to DIR/results.jsonl (resumable) and
DIR/report.md. Checks: probe errors, missing video, zero-byte, zeroed regions
(sampled every --step-mib), decode errors at start/end, truncation, aspect
(container vs bitstream SAR, odd SAR/DAR), NFO year vs folder year, NFO
runtime vs file duration, tiny/low-bitrate files.
"""
import argparse, json, os, re, subprocess, sys, time, threading, datetime
import xml.etree.ElementTree as ET
from concurrent.futures import ThreadPoolExecutor
from fractions import Fraction

VIDEO_EXT = {'.mkv', '.mp4', '.m4v', '.avi', '.ts', '.m2ts', '.mov', '.wmv',
             '.mpg', '.mpeg', '.webm', '.flv', '.vob', '.divx', '.ogm'}
SKIP_DIRS = {'@Recycle', '@Recently-Snapshot', '.@__thumb', '@eaDir', '.streams',
             'metadata', '.trickplay', '#recycle'}
CHUNK = 64 * 1024
MIB = 1024 * 1024
ZERO_FLAG_MIB = 4      # one zero run at least this long is reported
ZERO_TOTAL_MIB = 4     # or this much zero data in total, in any number of runs
ZERO_RUNS = 3          # or this many separate zero runs


def run(cmd, timeout):
    try:
        p = subprocess.run(cmd, capture_output=True, text=True, timeout=timeout,
                           errors='replace')
        return p.returncode, p.stdout, p.stderr
    except subprocess.TimeoutExpired:
        return -9, '', 'TIMEOUT'


def frac(s):
    try:
        if not s or s in ('0:1', 'N/A', '0/0'):
            return None
        a, b = re.split('[:/]', s)
        return Fraction(int(a), int(b)) if int(b) else None
    except Exception:
        return None


def is_zero(b):
    return not b.strip(b'\0')


def zero_scan(path, size, step):
    """Sample CHUNK bytes every `step`; widen each zero hit at 1 MiB grain."""
    regions = []
    with open(path, 'rb', buffering=0) as f:
        def zero_at(off):
            f.seek(off)
            b = f.read(CHUNK)
            return bool(b) and is_zero(b)
        offs = list(range(0, max(size - CHUNK, 0), step))
        if size > CHUNK:
            offs.append(size - CHUNK)
        last_end = -1
        for off in offs:
            if off <= last_end or not zero_at(off):
                continue
            lo = off
            while lo - MIB >= 0 and zero_at(lo - MIB):
                lo -= MIB
            hi = off
            while hi + MIB < size and zero_at(hi + MIB):
                hi += MIB
            hi = min(hi + CHUNK, size)
            last_end = hi
            regions.append([lo, hi])
    return regions


def decode_test(path, start, secs=6):
    cmd = ['ffmpeg', '-nostdin', '-hide_banner', '-loglevel', 'error',
           '-ss', '%.2f' % max(start, 0), '-i', path, '-t', str(secs),
           '-map', '0:v:0', '-map', '0:a:0?', '-f', 'null', '-progress', 'pipe:1', '-']
    rc, out, err = run(cmd, 180)
    frames = 0
    for m in re.finditer(r'^frame=(\d+)', out, re.M):
        frames = int(m.group(1))
    benign = re.compile(r'co located POCs|reference picture|non-existing PPS|'
                        r'no frame!|missing picture|Could not find ref|'
                        r'mmco: unref|decode_slice_header|concealing|'
                        r'Last message repeated|Invalid NAL unit size|'
                        r'error while decoding MB|top block unavailable|'
                        r'left block unavailable|SEI type|Application provided invalid')
    errs = [l for l in err.splitlines() if l.strip() and not benign.search(l)]
    return rc, frames, errs[:5]


SAR_IDC = {1: (1, 1), 2: (12, 11), 3: (10, 11), 4: (16, 11), 5: (40, 33),
           6: (24, 11), 7: (20, 11), 8: (32, 11), 9: (80, 33), 10: (18, 11),
           11: (15, 11), 12: (64, 33), 13: (160, 99), 14: (4, 3), 15: (3, 2),
           16: (2, 1)}


def bitstream_sar(path, codec):
    """SAR written inside the H.264/HEVC SPS (ffprobe only shows the container's)."""
    if codec not in ('h264', 'hevc'):
        return None
    rc, out, err = run(['ffmpeg', '-nostdin', '-hide_banner', '-i', path, '-map', '0:v:0',
                        '-c', 'copy', '-bsf:v', 'trace_headers', '-frames:v', '1',
                        '-f', 'null', '-'], 120)
    vals = {}
    for m in re.finditer(r'\b(aspect_ratio_info_present_flag|aspect_ratio_idc|'
                         r'sar_width|sar_height)\s+[01]+ = (\d+)', err):
        vals.setdefault(m.group(1), int(m.group(2)))
    if not vals.get('aspect_ratio_info_present_flag'):
        return None
    idc = vals.get('aspect_ratio_idc')
    if idc == 255:
        w, h = vals.get('sar_width', 0), vals.get('sar_height', 0)
    else:
        w, h = SAR_IDC.get(idc, (0, 0))
    return Fraction(w, h) if w and h else None


def nfo_info(p):
    try:
        root = ET.parse(p).getroot()
    except Exception as e:
        return {'nfo': p, 'nfo_error': str(e)[:120]}
    g = lambda t: (root.findtext(t) or '').strip()
    year = g('year') or g('premiered')[:4] or g('aired')[:4] or g('releasedate')[:4]
    ids = {}
    for u in root.findall('uniqueid'):
        if u.text:
            ids[(u.get('type') or '').lower()] = u.text.strip()
    for t in ('imdbid', 'tmdbid', 'tvdbid'):
        if g(t):
            ids.setdefault(t[:-2], g(t))
    return {'nfo': p, 'kind': root.tag, 'title': g('title'),
            'year': int(year) if year.isdigit() else None,
            'runtime': int(g('runtime')) if g('runtime').isdigit() else None,
            'ids': ids}


def find_nfo(path):
    d, base = os.path.dirname(path), os.path.splitext(os.path.basename(path))[0]
    for c in (os.path.join(d, base + '.nfo'), os.path.join(d, 'movie.nfo')):
        if os.path.isfile(c):
            return nfo_info(c)
    return None


_show_cache = {}


def show_nfo(path, root):
    d = os.path.dirname(path)
    while len(d) > len(root):
        c = os.path.join(d, 'tvshow.nfo')
        if c not in _show_cache:
            _show_cache[c] = nfo_info(c) if os.path.isfile(c) else None
        if _show_cache[c]:
            return _show_cache[c], os.path.basename(d)
        d = os.path.dirname(d)
    return None, None


def folder_year(path, root):
    rel = os.path.relpath(os.path.dirname(path), root)
    for part in reversed(rel.split(os.sep)):
        m = re.search(r'\((19\d\d|20\d\d)\)', part)
        if m:
            return int(m.group(1)), part
    return None, None


def check(path, root, step):
    st = os.stat(path)
    r = {'path': path, 'size': st.st_size, 'mtime': int(st.st_mtime), 'issues': []}
    add = lambda kind, detail: r['issues'].append({'kind': kind, 'detail': detail})
    if st.st_size == 0:
        add('zero_byte', 'file is empty')
        return r
    rc, out, err = run(['ffprobe', '-v', 'error', '-show_format', '-show_streams',
                        '-of', 'json', path], 180)
    try:
        info = json.loads(out or '{}')
    except Exception:
        info = {}
    fmt = info.get('format', {})
    streams = info.get('streams', [])
    if rc != 0 or not fmt:
        add('unreadable', (err.strip().splitlines() or ['ffprobe failed'])[-1][:200])
    v = next((s for s in streams if s.get('codec_type') == 'video'
              and not (s.get('disposition') or {}).get('attached_pic')), None)
    try:
        dur = float(fmt.get('duration') or (v or {}).get('duration') or 0)
    except ValueError:
        dur = 0.0
    r['duration'] = round(dur, 1)
    r['format'] = fmt.get('format_name')
    if fmt and not v:
        add('no_video', 'no video stream')
    if v:
        w, h = v.get('width') or 0, v.get('height') or 0
        r['video'] = '%s %dx%d' % (v.get('codec_name'), w, h)
        ssar = frac(v.get('sample_aspect_ratio'))
        fsar = bitstream_sar(path, v.get('codec_name'))
        r['sar_stream'] = str(ssar) if ssar else None
        r['sar_frame'] = str(fsar) if fsar else None
        es, ef = ssar or Fraction(1), fsar or Fraction(1)
        if fsar is not None and es != ef:
            add('sar_mismatch', 'container SAR %s vs video bitstream SAR %s (%.2f%% off)'
                % (es, ef, abs(float(es / ef) - 1) * 100))
        for which, x in (('container', es), ('bitstream', ef)):
            if x != 1 and abs(float(x) - 1) < 0.01:
                add('sar_odd', '%s SAR %s is almost but not exactly 1:1' % (which, x))
        if w and h:
            dar = w * float(es) / h
            r['dar'] = round(dar, 3)
            if dar < 1.2 or dar > 2.8:
                add('dar_odd', 'display aspect %.3f (%dx%d, SAR %s)' % (dar, w, h, es))
    if dur and v:
        kbps = st.st_size * 8 / dur / 1000
        r['kbps'] = int(kbps)
        if kbps < 250:
            add('low_bitrate', '%d kbit/s overall' % kbps)
    zr = zero_scan(path, st.st_size, step)
    total = sum(hi - lo for lo, hi in zr)
    longest = max((hi - lo for lo, hi in zr), default=0)
    if zr and (longest >= ZERO_FLAG_MIB * MIB or total >= ZERO_TOTAL_MIB * MIB
               or len(zr) >= ZERO_RUNS):
        where = ', '.join('%.1f%%' % (lo * 100 / st.st_size) for lo, hi in zr[:6])
        add('zeroed', 'zeros found in %d places (sampled), at least %.1f MiB, longest %.1f MiB; at %s%s'
            % (len(zr), total / MIB, longest / MIB, where, ' ...' if len(zr) > 6 else ''))
    if v and fmt:
        rc3, fr3, e3 = decode_test(path, 0)
        if fr3 == 0 or rc3 != 0:
            add('decode_start', 'start: %d frames, rc %d %s' % (fr3, rc3, '; '.join(e3))[:300])
        elif len(e3) >= 3:
            add('decode_errors', 'start: ' + '; '.join(e3)[:300])
        if dur > 60:
            rc4, fr4, e4 = decode_test(path, dur - 20)
            if fr4 == 0 or rc4 != 0:
                add('truncated_end', 'last 20 s: %d frames, rc %d %s'
                    % (fr4, rc4, '; '.join(e4))[:300])
            elif len(e4) >= 3:
                add('decode_errors', 'end: ' + '; '.join(e4)[:300])
    # metadata
    nfo = find_nfo(path)
    fy, fpart = folder_year(path, root)
    r['folder_year'] = fy
    if nfo:
        r['nfo'] = {k: nfo.get(k) for k in ('title', 'year', 'runtime', 'ids', 'kind')}
        if nfo.get('nfo_error'):
            add('nfo_broken', nfo['nfo_error'])
        is_movie = nfo.get('kind') == 'movie'
        if is_movie and fy and nfo.get('year') and abs(nfo['year'] - fy) > 1:
            add('year_mismatch', 'folder "%s" but metadata says %s (%d) ids %s'
                % (fpart, nfo.get('title'), nfo['year'], nfo.get('ids')))
        rt = nfo.get('runtime')
        if is_movie and rt and dur:
            diff = abs(rt - dur / 60)
            if diff > max(15, rt * 0.2):
                add('runtime_mismatch', 'file %d min vs metadata %d min (%s)'
                    % (dur / 60, rt, nfo.get('title')))
    if not nfo or nfo.get('kind') != 'movie':
        sn, sdir = show_nfo(path, root)
        m = re.search(r'\((19\d\d|20\d\d)\)', sdir or '')
        if sn and m and sn.get('year') and abs(sn['year'] - int(m.group(1))) > 1:
            add('year_mismatch', 'show folder "%s" but metadata says %s (%d) ids %s'
                % (sdir, sn.get('title'), sn['year'], sn.get('ids')))
    if v and dur and dur < 120 and not re.search(r'sample|trailer|extra|featurette',
                                                 path, re.I):
        add('very_short', '%.0f s long' % dur)
    return r


def walk(root, only):
    for d, dirs, files in os.walk(root):
        dirs[:] = sorted(x for x in dirs if x not in SKIP_DIRS and not x.startswith('@'))
        for f in sorted(files):
            if os.path.splitext(f)[1].lower() in VIDEO_EXT:
                p = os.path.join(d, f)
                if not only or only.lower() in p.lower():
                    yield p


def in_quiet(qh):
    if not qh:
        return False
    a, b = (int(x) for x in qh.split('-'))
    h = datetime.datetime.now().hour
    return a <= h < b if a < b else (h >= a or h < b)


class Governor:
    """Pause new files while the NAS CPU is busy (Brad: keep it under 80%).

    Every --check-secs, runs --cpu-cmd, which must print two /proc/stat 'cpu'
    lines a few seconds apart (taken on the NAS). Busy = not idle and not
    iowait. Pause at >= max, resume below max-10. Logs to DIR/governor.log.
    """
    def __init__(self, a):
        self.a, self.ok = a, threading.Event()
        self.ok.set()
        self.log = os.path.join(a.out, 'governor.log')
        self.detail = ''
        if a.cpu_cmd or a.disk_cmd:
            self.ok.clear()          # wait for the first reading
            self.first = True
            threading.Thread(target=self.loop, daemon=True).start()

    def busy(self):
        if self.a.disk_cmd:
            return self.disk_busy()
        rc, out, err = run(['bash', '-c', self.a.cpu_cmd], 60)
        rows = [l.split()[1:] for l in out.splitlines() if l.startswith('cpu ')]
        if rc != 0 or len(rows) < 2:
            return None
        x, y = [list(map(int, r)) for r in rows[:2]]
        d = [b - c for b, c in zip(y, x)]
        tot = sum(d[:8]) or 1
        return 100.0 * (tot - d[3] - d[4]) / tot, 100.0 * d[4] / tot

    def disk_busy(self):
        """%util of the busiest disk matching --disks, from two snapshots of
        '/proc/uptime' + '/proc/diskstats' printed by --disk-cmd."""
        rc, out, err = run(['bash', '-c', self.a.disk_cmd], 60)
        snaps, cur = [], None
        for line in out.splitlines():
            f = line.split()
            if len(f) == 2 and '.' in f[0]:
                cur = {'t': float(f[0]), 'd': {}}
                snaps.append(cur)
            elif cur is not None and len(f) >= 13 and re.fullmatch(self.a.disks, f[2]):
                cur['d'][f[2]] = int(f[12])
        if rc != 0 or len(snaps) < 2 or not snaps[0]['d']:
            return None
        a, b = snaps[0], snaps[1]
        ms = (b['t'] - a['t']) * 1000 or 1
        utils = {k: 100.0 * (b['d'].get(k, v) - v) / ms for k, v in a['d'].items()}
        top = max(utils, key=utils.get)
        self.detail = ' '.join('%s %.0f%%' % (k, utils[k]) for k in sorted(utils))
        return min(utils[top], 100.0), 0.0

    def loop(self):
        fails = 0
        while True:
            b = self.busy()
            now = datetime.datetime.now().strftime('%Y-%m-%d %H:%M:%S')
            if b is None:
                fails += 1
                if fails >= 3 and self.ok.is_set():
                    self.ok.clear()
                    self.note('%s PAUSE: cannot read NAS CPU' % now)
            else:
                fails = 0
                cpu, iow = b
                what = ('busiest disk %.0f%% (%s)' % (cpu, self.detail) if self.a.disk_cmd
                        else 'cpu %.0f%% iowait %.0f%%' % (cpu, iow))
                if getattr(self, 'first', False):
                    self.first = False
                    if cpu < self.a.max_cpu:
                        self.ok.set()
                        self.note('%s START %s' % (now, what))
                    else:
                        self.note('%s PAUSE %s' % (now, what))
                elif cpu >= self.a.max_cpu and self.ok.is_set():
                    self.ok.clear()
                    self.note('%s PAUSE %s' % (now, what))
                elif cpu < self.a.max_cpu - 10 and not self.ok.is_set():
                    self.ok.set()
                    self.note('%s RESUME %s' % (now, what))
                with open(self.log + '.last', 'w') as f:
                    f.write('%s %s %s\n' % (now, what, 'running' if self.ok.is_set() else 'paused'))
            time.sleep(self.a.check_secs)

    def note(self, msg):
        print(msg, flush=True)
        with open(self.log, 'a') as f:
            f.write(msg + '\n')

    def wait(self):
        self.ok.wait()


def scan(a):
    os.makedirs(a.out, exist_ok=True)
    res = os.path.join(a.out, 'results.jsonl')
    done = {}
    if os.path.exists(res):
        for line in open(res):
            try:
                j = json.loads(line)
                done[j['path']] = (j.get('size'), j.get('mtime'))
            except Exception:
                pass
    todo = []
    for p in walk(a.root, a.only):
        try:
            st = os.stat(p)
        except OSError:
            continue
        if done.get(p) != (st.st_size, int(st.st_mtime)):
            todo.append(p)
        if a.limit and len(todo) >= a.limit:
            break
    print('%d files to scan (%d already done)' % (len(todo), len(done)), flush=True)
    gov = Governor(a)
    lock = threading.Lock()
    n = [0]
    t0 = time.time()

    def one(p):
        while in_quiet(a.quiet_hours):
            time.sleep(300)
        gov.wait()
        try:
            r = check(p, a.root, a.step_mib * MIB)
        except Exception as e:
            r = {'path': p, 'issues': [{'kind': 'scan_error', 'detail': repr(e)[:200]}]}
        with lock:
            with open(res, 'a') as f:
                f.write(json.dumps(r) + '\n')
            n[0] += 1
            if n[0] % 25 == 0 or r['issues']:
                print('[%d/%d %.0fs] %s %s' % (n[0], len(todo), time.time() - t0, p,
                      ','.join(i['kind'] for i in r['issues'])), flush=True)
    with ThreadPoolExecutor(a.workers) as ex:
        list(ex.map(one, todo))
    report(a)


FIX = {
 'zeroed': 'Damaged copy (blocks of zeros). Replace the file with a new copy.',
 'unreadable': 'Emby/ffmpeg cannot open it. Replace the file (or remux if only the header is bad).',
 'zero_byte': 'Empty file. Delete and re-download.',
 'no_video': 'No video stream. Replace the file.',
 'decode_start': 'Start will not play. Replace, or try a remux (ffmpeg -c copy).',
 'truncated_end': 'End is missing or broken (incomplete download). Replace the file.',
 'decode_errors': 'Picture errors near start/end. Watch the spot; replace if it glitches.',
 'sar_mismatch': 'Container and video disagree on pixel shape (the Kranks problem). Remux and set the SAR (h264_metadata/hevc_metadata bsf), no re-encode.',
 'sar_odd': 'Pixel shape almost 1:1 but not quite (can squish on Roku). Remux with SAR 1:1, no re-encode.',
 'dar_odd': 'Unusual display shape. Check it plays the right shape; fix SAR by remux if not.',
 'year_mismatch': 'Emby likely matched the wrong title (the SpaceCamp problem). Use Identify in Emby with the right year/ids.',
 'runtime_mismatch': 'File length differs a lot from the matched title. Check for wrong match, wrong cut, or partial file.',
 'very_short': 'Very short for a movie/episode. Likely a sample or partial file.',
 'low_bitrate': 'Very low bitrate. Poor quality or partial; consider replacing.',
 'nfo_broken': 'Metadata file cannot be read. Refresh metadata in Emby.',
 'scan_error': 'Scanner could not check it (file vanished or permissions). Re-run for this file.',
}
ORDER = list(FIX)


def report(a):
    res = os.path.join(a.out, 'results.jsonl')
    rows = {}
    for line in open(res):
        try:
            j = json.loads(line)
            rows[j['path']] = j
        except Exception:
            pass
    groups, seen = {}, set()
    for r in sorted(rows.values(), key=lambda x: x['path']):
        for i in r.get('issues', []):
            if i['detail'].startswith('show folder'):
                if i['detail'] in seen:
                    continue
                seen.add(i['detail'])
            groups.setdefault(i['kind'], []).append((r, i['detail']))
    out = ['# Emby library scan report', '',
           'Generated %s. Files checked: %d. Files with at least one finding: %d.' % (
               datetime.datetime.now().strftime('%Y-%m-%d %H:%M'), len(rows),
               sum(1 for r in rows.values() if r.get('issues'))), '',
           '| Problem | Files | Suggested fix |', '|---|---|---|']
    for k in ORDER:
        if k in groups:
            out.append('| %s | %d | %s |' % (k, len(groups[k]), FIX[k]))
    for k in ORDER:
        if k not in groups:
            continue
        out += ['', '## %s (%d)' % (k, len(groups[k])), '', FIX[k], '']
        for r, d in groups[k]:
            gib = (r.get('size') or 0) / 1024 ** 3
            out.append('- `%s` (%.1f GiB) - %s' % (r['path'], gib, d))
    with open(os.path.join(a.out, 'report.md'), 'w') as f:
        f.write('\n'.join(out) + '\n')
    print('report: %s (%d files, %d with findings)' % (
        os.path.join(a.out, 'report.md'), len(rows),
        sum(1 for r in rows.values() if r.get('issues'))))


if __name__ == '__main__':
    ap = argparse.ArgumentParser()
    sub = ap.add_subparsers(dest='cmd', required=True)
    s = sub.add_parser('scan')
    s.add_argument('root')
    s.add_argument('--out', required=True)
    s.add_argument('--only')
    s.add_argument('--limit', type=int, default=0)
    s.add_argument('--workers', type=int, default=2)
    s.add_argument('--step-mib', type=int, default=16)
    s.add_argument('--quiet-hours', default='')
    s.add_argument('--cpu-cmd', default='', help="e.g. ssh qnap 'grep \"^cpu \" /proc/stat; sleep 5; grep \"^cpu \" /proc/stat'")
    s.add_argument('--disk-cmd', default='', help="prints /proc/uptime + /proc/diskstats twice, a few s apart")
    s.add_argument('--disks', default='sd[a-z]', help='regex of whole-disk names to watch (pool members)')
    s.add_argument('--max-cpu', type=float, default=80, help='pause threshold, %% CPU or %% busiest disk')
    s.add_argument('--check-secs', type=int, default=30)
    r = sub.add_parser('report')
    r.add_argument('--out', required=True)
    a = ap.parse_args()
    if a.cmd == 'scan':
        a.root = os.path.abspath(a.root)
        scan(a)
    else:
        report(a)
