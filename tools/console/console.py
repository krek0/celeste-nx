#!/usr/bin/env python3
"""Everything that is done on a real console, from the PC. The console shows sphaira, with its FTP server on.

  console.py measure NAME [--plan FILE]   start the game, let SwitchPilot play the plan, bring the results back
  console.py review NAME...               one line for each map of these measurements
  console.py profile NAME [FROM TO]       where the main thread spent its time (measure --sample 5)
  console.py install                      put artifacts/build/sd on the console, saves copied before
  console.py saves                        compare the save slots 1 and 2 with the copies on the PC
  console.py clean [--yes]                remove what the measurements left

Its address is in CELESTE_NX_CONSOLE, or in local/console.txt. Results go to artifacts/measures, copies of the saves to
artifacts/saves. Nothing outside switch/celeste-pc is ever written, and the save slots never are."""
import argparse, bisect, collections, contextlib, datetime, fcntl, ftplib, hashlib, io, json, os, re, struct, subprocess, sys, time
from pathlib import Path
ROOT = Path(__file__).resolve().parents[2]
BUILD, MEASURES, SAVES = ROOT / 'artifacts/build', ROOT / 'artifacts/measures', ROOT / 'artifacts/saves'
GAME = '/switch/celeste-nx'
PROBE = 'pilot-run.nro'
TITLE = '05446530ACA7E000'   # what starts sphaira again when the game ends: see host/unattended.c
WAITING = ('pilot.txt', 'relaunch.txt', 'sample.txt')
LEFT = re.compile(r'pilot-.*\.(rgba|txt)|heap-\d+\.txt|samples\.bin|relaunch-result\.txt|jit\.txt|threads\.txt|splash\.rgba|performance(-methods\.txt)?')


def address():
    file = ROOT / 'local/console.txt'
    value = os.environ.get('CELESTE_NX_CONSOLE') or (file.read_text().strip() if file.exists() else '')
    if not value: raise SystemExit('Write the address of the console in local/console.txt')
    return value


@contextlib.contextmanager
def ftp(timeout=20):
    """One connection at a time, from one program at a time."""
    MEASURES.mkdir(parents=True, exist_ok=True)
    f = ftplib.FTP(timeout=timeout)
    with (MEASURES / '.lock').open('a') as lock:
        fcntl.flock(lock, fcntl.LOCK_EX)
        try:
            f.connect(address(), 5000); f.login(); f.cwd(GAME); f.voidcmd('TYPE I')
            yield f
        finally: f.close()


def ls(f, folder=''):
    lines = []
    f.retrlines(('LIST ' + folder).rstrip(), lines.append)
    return {p[8]: (p[0][0] == 'd', int(p[4])) for p in (l.split(None, 8) for l in lines) if p[8] not in ('.', '..')}


def get(f, name):
    data = io.BytesIO()
    f.retrbinary('RETR ' + name, data.write, 1 << 18)
    return data.getvalue()


# Reading a large file back takes as long as sending it, and never found anything: its size tells whether it is whole.
LARGE = 4 << 20

def put(f, name, data):
    if name.startswith(('Saves', '/', '.')) or '..' in name: raise ValueError(name)
    f.storbinary('STOR ' + name, io.BytesIO(data), 1 << 18)
    if len(data) < LARGE and get(f, name) != data: raise RuntimeError('Not the same once read back: ' + name)


# --- measurements

def measure(a):
    if not re.fullmatch('[a-zA-Z0-9._-]+', a.name): raise SystemExit('Letters, digits, dots and dashes only')
    plan = a.plan.read_text()
    out = MEASURES / a.name
    if out.exists(): raise SystemExit(f'{out} exists')
    files = {'relaunch.txt': f'{TITLE} {a.timer}\n'.encode(), 'pilot.txt': plan.encode()}
    if a.sample: files['sample.txt'] = f'{a.sample}{" all" if a.threads else ""}\n'.encode()
    settings = ('\n'.join(a.env) + '\n').encode()
    with ftp() as f:
        there = ls(f)
        if any(n in there for n in WAITING): raise SystemExit('Another measurement is waiting on the console')
        if PROBE in there and get(f, PROBE) != a.nro.read_bytes(): raise SystemExit('A different ' + PROBE + ' is still on the console')
        if 'SwitchPilot.zip' not in ls(f, 'Mods') and '002-SwitchPilot.zip' not in ls(f, 'Mods'): raise SystemExit('SwitchPilot is not installed: console.py install --pilot')
        usual = get(f, 'dotnet-env.txt') if 'dotnet-env.txt' in there else b'\n'
        out.mkdir(parents=True)
        (out / 'plan.txt').write_text(plan)
        (out / 'env.txt').write_bytes(settings)
        if usual != settings: put(f, 'dotnet-env.txt', settings)
        if a.profile: put(f, 'profile.txt', (a.profile + '\n').encode())
        for name, data in files.items(): put(f, name, data)
    sent = subprocess.run(['timeout', '65', 'docker', 'run', '--rm', '--network', 'host', '-v', f'{a.nro.resolve().parent}:/a:ro', '--entrypoint', '/opt/devkitpro/tools/bin/nxlink',
                           'celeste-switch-builder', '-a', address(), '-r', '3', '-p', GAME + '/' + PROBE, '/a/' + a.nro.name], capture_output=True)
    print(a.name, 'started' if not sent.returncode else 'not started: ' + sent.stdout.decode(errors='replace')[-300:], time.strftime('%T'), flush=True)
    start = time.monotonic()
    time.sleep(12 if not sent.returncode else 2)
    while True:
        try:
            with ftp(4) as f: there = ls(f)
            break
        except ftplib.all_errors:
            if time.monotonic() - start > a.timer + 70: raise
            time.sleep(2)
    with ftp(45) as f:
        if usual != settings: put(f, 'dotnet-env.txt', usual)
        # nxlink otherwise puts a second copy next to the other homebrew applications.
        if there.get(PROBE, (True, 0))[1] == a.nro.stat().st_size and get(f, PROBE) == a.nro.read_bytes(): f.delete(PROBE)
        unread = [n for n in files if n in there]
        for name in unread: f.delete(name)
        if 'relaunch.txt' in unread: raise SystemExit('The game did not start: the console may be asleep')
        if unread:
            for name in ('log.txt', 'errorLog.txt', 'host-stdout.txt', 'host-stderr.txt', 'relaunch-result.txt'):
                if name in there: (out / name).write_bytes(get(f, name))
            raise SystemExit(f'The game stopped before the plan began, see {out.relative_to(ROOT)}/errorLog.txt')
        for name in ('relaunch-result.txt', 'pilot-result.txt', 'log.txt', 'threads.txt', 'host-probe.txt', 'host-stdout.txt', 'host-stderr.txt'):
            if name in there: (out / name).write_bytes(get(f, name))
        end, result = (out / 'relaunch-result.txt').read_text().strip(), (out / 'pilot-result.txt').read_text(errors='replace')
        # After a crash the samples on the card are those of the previous game.
        if a.sample and end.startswith('exit restart '): (out / 'samples.bin').write_bytes(get(f, 'samples.bin'))
        for name in {*(f'heap-{n}.txt' for n in re.findall(r'heap (\d+): ', result)), *re.findall(r'picture (pilot-\d+-\d+x\d+\.rgba)', result)}: (out / name).write_bytes(get(f, name))
    print(time.strftime('%T'), end, f'after {time.monotonic() - start:.0f} s\n{result}', flush=True)
    if not end.startswith('exit restart ') or not end.endswith('result=00000000') or 'finished, quitting' not in result or re.search('ERROR|TIMEOUT|UNKNOWN MAP|no picture', result):
        raise SystemExit('Incomplete measurement: ' + a.name)


def review(a):
    maps = []
    for name in a.names:
        now = None
        for line in (MEASURES / name / 'pilot-result.txt').open(errors='replace'):
            if m := re.search(r'loaded (\S+) in ([\d.]+) s, room (\S+), (\d+) entities', line): maps.append(now := {'map': m[1], 'load': float(m[2]), 'room': m[3], 'entities': int(m[4]), 'windows': [], 'errors': 0})
            elif now and (m := re.search(r'([\d.]+) fps, frame [\d.]+ ms = ([\d.]+) updates ([\d.]+) \+ draw ([\d.]+) \+ rest [\d.-]+, worst (\d+)', line)):
                now['windows'].append((float(m[1]), float(m[3]) / max(float(m[2]), 1), float(m[4]), int(m[5])))
            elif now and (m := re.search(r'(\d+) errors raised', line)): now['errors'] = int(m[1])
            elif re.search('TIMEOUT|UNKNOWN|ERROR', line): print(line.strip()[:160])
    maps = sorted((m for m in maps if m['windows']), key=lambda m: m['windows'][-1][0])
    for m in maps:
        first, (fps, update, draw, worst) = m['windows'][0][0], m['windows'][-1]
        print(f"{fps:5.1f} fps (at first {first:4.1f})  update {update:4.1f}  draw {draw:4.1f}  worst {worst:4} ms  loaded in {m['load']:4.1f} s  {m['entities']:4} entities  {m['errors']:4} errors  {m['map']} [{m['room']}]")
    print(sum(m['windows'][-1][0] >= 57 for m in maps), 'of', len(maps), 'maps at 57 or more')


def profile(a):
    data = (MEASURES / a.name / 'samples.bin').read_bytes()
    reference, used, unique = struct.unpack_from('<3Q', data)
    words, samples, i = struct.unpack_from(f'<{used}Q', data, 24), [], 0
    while i < used:
        count = words[i + 1]
        samples.append((words[i] & 0xffffffff, words[i + 2:i + 2 + count], words[i] >> 32)); i += count + 2
    managed = {}
    for line in data[24 + 8 * used + 48 * unique:].decode('utf8', 'replace').splitlines():
        if len(p := line.split(' ', 1)) == 2: managed[int(p[0], 16)] = p[1]
    symbols = sorted((int(p[0], 16), p[2]) for p in (l.split(' ', 2) for l in subprocess.run(['nm', '-C', a.elf], capture_output=True, text=True, check=True).stdout.splitlines()) if len(p) == 3 and p[1] in 'tTwW')
    starts = [s[0] for s in symbols]
    base, names = reference - next(at for at, n in symbols if n == 'DescribeThreads'), {}

    def name(at):
        if at not in names:
            inside = 0 <= at - base < starts[-1] + 4096
            names[at] = managed.get(at) or ('native ' + symbols[bisect.bisect(starts, at - base) - 1][1].split('(')[0] if inside else '?')
        return names[at]
    low, high = (a.period[0] * 1000, a.period[1] * 1000) if a.period else (0, float('inf'))
    if a.threads:
        by, times = collections.defaultdict(list), len({t for t, _, _ in samples if low <= t < high})
        for t, stack, thread in samples:
            if low <= t < high: by[thread].append(stack)
        for thread, stacks in sorted(by.items(), key=lambda x: -len(x[1])):
            common = collections.Counter(name(s[k]) for s in stacks for k in range(max(0, len(s) - 14), len(s)))
            print(f'{thread:x} busy {100 * len(stacks) / times:.0f} %  ' + ' | '.join(n[:60] for n, _ in common.most_common(9)))
        return
    thread = int(a.thread, 16) if a.thread else 0
    rows = [(t, [name(x) for x in stack]) for t, stack, owner in samples if owner == thread and low <= t < high]
    if len(rows) < 2: raise SystemExit('No sample there')
    each = (rows[-1][0] - rows[0][0]) / 1000 / len(rows)
    if a.filter: rows = [r for r in rows if any(a.filter in n for n in r[1])]
    if a.without: rows = [r for r in rows if not any(w in n for w in a.without for n in r[1])]
    print(f'{len(rows)} samples, {len(rows) * each:.1f} s')
    own, whole = collections.Counter(s[0] for _, s in rows), collections.Counter(n for _, s in rows for n in set(s))
    for title, counter, count in (('with what it calls', whole, a.lines), ('alone', own, a.lines // 2)):
        print('---', title)
        for n, c in counter.most_common(count): print(f'{c * each:7.2f} s  {n[:150]}')


# --- installation

def copy_saves(f, label):
    out = SAVES / f'{datetime.datetime.now():%Y-%m-%d-%H%M%S}-{label}'

    def folder(name):
        (out / name).mkdir(parents=True)
        for child, (is_folder, size) in ls(f, name).items():
            if is_folder: folder(f'{name}/{child}')
            else:
                data = get(f, f'{name}/{child}')
                if len(data) != size: raise RuntimeError(f'Incomplete: {name}/{child}')
                (out / name / child).write_bytes(data)
    if 'Saves' in ls(f):
        folder('Saves')
        print(sum(p.is_file() for p in out.rglob('*')), 'files of saves copied to', out, flush=True)


def install(a):
    """Every file is sent under another name and checked before anything is replaced: read back, or its size for the large ones."""
    source = a.source.resolve()
    files = {str(p.relative_to(source)): p for p in source.rglob('*') if p.is_file()}
    if 'celeste-nx.nro' not in files: raise SystemExit(f'No installation in {source}')
    if a.pilot: files['Mods/SwitchPilot.zip'] = BUILD / 'mod/SwitchPilot.zip'
    with ftp(90) as f:
        if any(n in ls(f) for n in WAITING): raise SystemExit('A measurement is waiting on the console')
        if not a.dry_run: copy_saves(f, 'before-install')
        folders = {}

        def listing(folder):
            """What a folder of the console holds; makes it when it is missing."""
            if folder not in folders:
                parent, _, name = folder.rpartition('/')
                if folder and name not in listing(parent):
                    if not a.dry_run: f.mkd(folder)
                    folders[folder], folders[parent][name] = {}, (True, 0)
                else: folders[folder] = ls(f, folder)
            return folders[folder]
        changes = []
        for name, path in sorted(files.items()):
            folder, _, child = name.rpartition('/')
            old = listing(folder).get(child)
            # The content of the game never changes, and another version of a large mod has another size. The rest is read.
            sure = name.startswith('Content/') or name.startswith('Mods/') and path.stat().st_size >= LARGE
            same = old and old[1] == path.stat().st_size and (sure or get(f, name) == path.read_bytes())
            if not same: changes.append((name, path, bool(old)))
        print(len(changes), 'files to change,', sum(p.stat().st_size for _, p, _ in changes) // 1000, 'KB', flush=True)
        if a.dry_run:
            for name, _, old in changes: print('  ' if old else '+ ', name)
            return
        # What is replaced or removed is kept: install --source takes it back.
        kept = ROOT / 'artifacts/replaced' / time.strftime('%Y-%m-%d-%H%M%S')
        gone = [n for n in a.remove or () if n.rpartition('/')[2] in listing(n.rpartition('/')[0])]
        for name in [n for n, _, old in changes if old] + gone:
            (kept / name).parent.mkdir(parents=True, exist_ok=True)
            (kept / name).write_bytes(get(f, name))
        print('Replaced files kept in', kept.relative_to(ROOT), flush=True)
        def sizes(large):
            folders = {folder: ls(f, folder) for folder in {name.rpartition('/')[0] for name in large}}
            return {name: folders[name.rpartition('/')[0]].get(name.rpartition('/')[2] + '.new', (False, -1))[1] for name in large}
        large = {name: path.stat().st_size for name, path, _ in changes if path.stat().st_size >= LARGE}
        # What an interrupted installation already sent
        there = sizes(large)
        for name, path, _ in changes:
            if there.get(name) != path.stat().st_size: put(f, name + '.new', path.read_bytes())
        short = [name for name, size in sizes(large).items() if size != large[name]]
        if short: raise RuntimeError('Not whole: ' + ', '.join(short))
        for name, _, old in changes:
            if old: f.delete(name)
            f.rename(name + '.new', name)
        for name in gone: f.delete(name); print('removed', name)
    print('Installed')


def saves(_):
    known = collections.defaultdict(set)
    for root in (SAVES, ROOT.parent / 'sauvegardes'):
        for p in sorted(root.glob('*/**/[01]*.celeste')): known[p.name].add(hashlib.sha256(p.read_bytes()).hexdigest())
    with ftp(60) as f:
        names = sorted(n for n in ls(f, 'Saves') if n[:2] in ('0.', '1.', '0-', '1-'))
        missing = [n for n in names if hashlib.sha256(get(f, 'Saves/' + n)).hexdigest() not in known[n]]
    print(len(names), 'files in the slots 1 and 2,', len(names) - len(missing), 'have an identical copy on the PC')
    for name in missing: print('NO IDENTICAL COPY:', name)


def clean(a):
    with ftp(60) as f:
        def remove(name, is_folder):
            if is_folder:
                for child, (inner, _) in ls(f, name).items(): remove(f'{name}/{child}', inner)
            (f.rmd if is_folder else f.delete)(name)
        for name, (is_folder, size) in ls(f).items():
            if not LEFT.fullmatch(name): continue
            print(f'{size // 1000:8} KB  {name}')
            if a.yes: remove(name, is_folder)
    if not a.yes: print('Nothing removed: add --yes')


def main():
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    verbs = p.add_subparsers(required=True)

    def verb(name, work):
        v = verbs.add_parser(name); v.set_defaults(work=work); return v
    v = verb('measure', measure)
    v.add_argument('name')
    v.add_argument('--plan', type=Path, default=Path(__file__).parent / 'plans/heavy.txt', help='see src/SwitchPilot/PilotModule.cs')
    v.add_argument('--timer', type=int, default=280, help='seconds before the console stops the game by itself')
    v.add_argument('--sample', type=int, default=0, help='milliseconds between two looks at the main thread')
    v.add_argument('--threads', action='store_true', help='look at every busy thread')
    v.add_argument('--env', action='append', default=[], help='a setting of .NET, NAME=VALUE')
    v.add_argument('--profile', '--pack', dest='profile', help='mod profile name to select in profile.txt')
    v.add_argument('--nro', type=Path, default=BUILD / 'sd/switch/celeste-nx/celeste-nx.nro')
    v = verb('review', review); v.add_argument('names', nargs='+')
    v = verb('profile', profile)
    v.add_argument('name'); v.add_argument('period', nargs='*', type=float, help='seconds since the start')
    v.add_argument('--filter', help='only the samples with this text'); v.add_argument('--thread', help='another thread'); v.add_argument('--threads', action='store_true', help='what each thread does')
    v.add_argument('--without', nargs='+', help='not the samples with one of these texts')
    v.add_argument('--lines', type=int, default=90); v.add_argument('--elf', type=Path, default=BUILD / 'host/celeste-nx.elf')
    v = verb('install', install)
    v.add_argument('--source', type=Path, default=BUILD / 'sd/switch/celeste-nx'); v.add_argument('--pilot', action='store_true', help='also the mod that plays the plans')
    v.add_argument('--remove', nargs='+', help='files of an older version'); v.add_argument('--dry-run', action='store_true', help='only say what would change')
    verb('saves', saves)
    v = verb('clean', clean); v.add_argument('--yes', action='store_true')
    a = p.parse_args()
    a.work(a)


if __name__ == '__main__': main()
