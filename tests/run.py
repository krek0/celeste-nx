#!/usr/bin/env python3
"""Checks on the PC, with the files of the last build: run.py [sources] [hooks] [corners] [batches] [targets] [soft] [dictionary] [speeds] [memory] [shaders] [mods=FOLDER] [split=FOLDER] [files=FOLDER] [natives=FOLDER] [video=FOLDER] [shapes=FOLDER] [water] [saves]

  sources     a change of upstream commit is caught before any local edits can be lost
  hooks       the hooks of the built-in mod go on the real game, and its shortcuts give the same answers as the game
  pilot       the player fits through the doors, and a long update is counted in the step it belongs to
  corners     the pictures that the native code places are where FNA alone would put them
  batches     grouped draws give the same sequence as single ones
  targets     random drawing gives the same pictures whether or not the graphics engine skips the copies that change nothing
  soft        targets that hold something soft look the same when they are kept smaller, and those that hold something sharp are not
  dictionary  the dictionaries and the search by type of the modified base library behave like the original ones
  speeds      the speed chosen for a room is the lowest that is enough, without going back and forth
  memory      random reservations by four threads: what each holds stays as it was, and all of it is free at the end
  files       no more than 324 files are open on the card, and the banks inside archives read as if they were unpacked; files=FOLDER: the real banks of these mods too
  shaders     the translated effects kept on the card come back as they were, whatever is damaged, cut or full, and with several threads
  natives     every native function that the game asks for is in the program; natives=FOLDER: those of these mods too
  crypto      AES and MD5 of the console give the same bytes as those of the computer
  water       the surface of the water is the same on the screen, and wherever its height is asked for, as with Everest on a PC
  saves       the files of the mods hold the same as with Everest on a PC after every save, and those that did not change are not written
  mods        the zip files of FOLDER are prepared into the same files as with MonoMod before the changes of this port; only when asked for
  video       the videos in the zip files of FOLDER give the same pictures, sound and end when they are made ahead; only when asked for
  shapes      the methods whose inside is changed by the mods in the zip files of FOLDER still have the shape that Everest gives them on a PC; only when asked for
  split       the effects in the zip files of FOLDER look the same when their long formulas are drawn in smaller pictures; only when asked for
  scan        quick pre-flight audit of a pack folder: natives, shapes, everest.yaml versions, shaders, videos, huge sprite repeats and large banks; only when asked for

They say nothing about the console itself: tools/console does."""
import json, os, random, re, shutil, subprocess, sys, tempfile, zipfile
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
ROOT = Path(__file__).resolve().parents[1]
BUILD, NAMES = ROOT / 'artifacts/build', ['sources', 'hooks', 'corners', 'batches', 'targets', 'soft', 'dictionary', 'speeds', 'memory', 'files', 'shaders', 'natives', 'crypto', 'water', 'saves']


def plain_game():
    """The game changed by Everest without the changes of this port, to compare with. Takes a few minutes the first time."""
    kept, source = ROOT / 'artifacts/tests/plain', BUILD / 'sources/Everest'
    revision = subprocess.run(['git', '-C', source, 'rev-parse', 'refs/nx/base'], check=True, capture_output=True, text=True).stdout.strip()
    if (kept / 'game/Celeste.dll').exists() and (kept / 'everest.txt').exists() and (kept / 'everest.txt').read_text() == revision: return kept / 'game/Celeste.dll'
    kept.mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(dir=ROOT / 'artifacts/tests') as t:
        archive = subprocess.run(['git', '-C', source, 'archive', 'refs/nx/base'], check=True, capture_output=True).stdout
        subprocess.run(['tar', 'x', '-C', t], input=archive, check=True)
        for name in ('external/MonoMod', 'external/NLua', 'lib-ext'): shutil.copytree(source / name, Path(t) / name, dirs_exist_ok=True, ignore=shutil.ignore_patterns('.git', 'bin', 'obj'))
        cache = ROOT / 'artifacts/cache'
        code, log = container(t, 'dotnet publish Celeste.Mod.mm/Celeste.Mod.mm.csproj -c Release -o /o/out -p:ArtifactsPath=/o/a -p:RoslynVersion=5.0.0 -p:MMUseSdkCompiler=true -p:UseSharedCompilation=false -p:NuGetLockFilePath=packages.horizon.lock.json',
                              '-e', 'NUGET_PACKAGES=/cache/nuget', '-e', 'NUGET_HTTP_CACHE_PATH=/cache/nuget-http', '-e', 'NuGetAuditLevel=critical', '-v', f'{cache}:/cache', seconds=500)
        if code: raise SystemExit(log[-3000:])
        shutil.copytree(BUILD / 'celeste-nx/engine/installer', Path(t) / 'engine/installer'); shutil.copy2(Path(t) / 'out/Celeste.Mod.mm.dll', Path(t) / 'engine/installer')
        for other in (BUILD / 'celeste-nx/engine').iterdir():
            if other.name != 'installer': (shutil.copytree if other.is_dir() else shutil.copy2)(other, Path(t) / 'engine' / other.name)
        shutil.rmtree(kept / 'game', ignore_errors=True)
        code, log = container(t, '/b/celeste-nx/celeste-nx patch --game /game --engine /o/engine --output /o/game', '-v', f'{BUILD}:/b:ro', '-v', f'{ROOT.parent / "game"}:/game:ro')
        if code: raise SystemExit(log[-3000:])
        shutil.copytree(Path(t) / 'game', kept / 'game')
    (kept / 'everest.txt').write_text(revision)
    return kept / 'game/Celeste.dll'


def container(folder, script, *more, seconds=170):
    r = subprocess.run(['timeout', str(seconds), 'docker', 'run', '--rm', '--cpus', '2', '--user', f'{os.getuid()}:{os.getgid()}', '-e', 'HOME=/tmp', '-e', 'DOTNET_NOLOGO=1', '-v', f'{folder}:/o', *more, '-w', '/o',
                        '--entrypoint', 'bash', 'celeste-switch-builder', '-ec', script], capture_output=True, text=True)
    return r.returncode, r.stdout + r.stderr


def project(name, more=''): return f'dotnet build -c Release -o /o/{name}out {name}.csproj 2>&1 | {{ grep -E " error " || true; }} | sort -u | head; {more}'


def plain_fna():
    """FNA without the changes of this port, to compare with."""
    target = ROOT / 'artifacts/tests/plain/FNA.dll'
    if target.exists(): return target
    source = BUILD / 'sources/FNA'
    with tempfile.TemporaryDirectory(dir=ROOT / 'artifacts/tests') as t:
        archive = subprocess.run(['git', '-C', source, 'archive', 'refs/nx/base'], check=True, capture_output=True).stdout
        subprocess.run(['tar', 'x', '-C', t], input=archive, check=True)
        for name in ('SDL2-CS', 'FAudio', 'Theorafile'): shutil.copytree(source / 'lib' / name, Path(t) / 'lib' / name, dirs_exist_ok=True)
        code, log = container(t, 'dotnet build FNA.Core.csproj -c Release -p:TargetFrameworks=net8.0 -p:ArtifactsPath=/o/a')
        if code: raise SystemExit(log[-3000:])
        target.parent.mkdir(exist_ok=True)
        shutil.copy2(Path(t) / 'a/bin/FNA.Core/release_net8.0/FNA.dll', target)
    return target


def plain_patcher():
    """MonoMod.Patcher without the changes of this port, to compare with."""
    target = ROOT / 'artifacts/tests/plain/MonoMod.Patcher.dll'
    if target.exists(): return target
    everest = BUILD / 'sources/Everest'
    with tempfile.TemporaryDirectory(dir=ROOT / 'artifacts/tests') as t:
        for name in ('external/MonoMod', 'NETCoreifier'):
            shutil.copytree(everest / name, Path(t) / name, ignore=shutil.ignore_patterns('.git', 'artifacts', 'bin', 'obj'), symlinks=True)
        shutil.rmtree(Path(t) / 'external/MonoMod/src/MonoMod.Patcher')
        archive = subprocess.run(['git', '-C', everest / 'external/MonoMod', 'archive', 'refs/nx/base', 'src/MonoMod.Patcher'], check=True, capture_output=True).stdout
        subprocess.run(['tar', 'x', '-C', Path(t) / 'external/MonoMod'], input=archive, check=True)
        code, log = container(t, 'dotnet build NETCoreifier/NETCoreifier.csproj -c Release -o /o/out -p:ArtifactsPath=/o/a -p:RoslynVersion=5.0.0 -p:MMUseSdkCompiler=true -p:UseSharedCompilation=false',
                              '-e', 'DOTNET_CLI_TELEMETRY_OPTOUT=1', '-e', 'NUGET_PACKAGES=/nuget', '-v', f'{ROOT / "artifacts/cache/nuget"}:/nuget')
        if code: raise SystemExit(log[-3000:])
        target.parent.mkdir(exist_ok=True)
        shutil.copy2(Path(t) / 'out/MonoMod.Patcher.dll', target)
    return target


def prepared(o, folder):
    """Both versions at the same time, with the memory settings of the console."""
    run = 'dotnet /o/vout/v.dll /{0} /mods /o/{0} > /o/{0}.txt 2>&1'
    code, log = container(o, project('v', f'cd /plain; {run.format("plain")} & first=$!; cd /ours; {run.format("ours")} || bad=1; wait $first || bad=1; tail -n 1 /o/plain.txt /o/ours.txt; exit ${{bad:-0}}'),
                          '-e', 'DOTNET_gcServer=1', '-e', 'DOTNET_GCHeapCount=2', '-e', 'DOTNET_GCgen0size=0x4000000', '-v', f'{Path(folder).resolve()}:/mods:ro', '-v', f'{BUILD / "game"}:/ours:ro',
                          '-v', f'{BUILD / "game"}:/plain:ro', '-v', f'{plain_patcher()}:/plain/MonoMod.Patcher.dll:ro')
    names = sorted({p.name for f in ('plain', 'ours') for p in (o / f).glob('*') if p.suffix in ('.dll', '.pdb')})
    other = [n for n in names if not ((o / 'plain' / n).exists() and (o / 'ours' / n).exists() and (o / 'plain' / n).read_bytes() == (o / 'ours' / n).read_bytes())]
    return code or bool(other) or not names, f'{log}\n{len(names) - len(other)} files of {len(names)} are the same' + (f'\nexit code {code}' if code else '') + ''.join('\ndifferent: ' + n for n in other)


def videos(o, folder):
    names = []
    for archive in sorted(Path(folder).glob('*.zip')):
        with zipfile.ZipFile(archive) as z:
            for info in sorted((i for i in z.infolist() if i.filename.endswith('.ogv')), key=lambda i: i.file_size)[:30]:
                (o / f'{len(names)}.ogv').write_bytes(z.read(info)); names.append(f'{len(names)}.ogv')
    if not names: return 1, 'no video there'
    shutil.copy2(ROOT / 'host/video.c', o)
    folders = ' '.join(f'-I /t{f}' for f in ('', '/lib', '/lib/ogg', '/lib/vorbis', '/lib/theora'))
    build = f'gcc -O2 -g -w {{}} {folders} v.c p.c video.c /t/lib/ogg/{{{{bitwise,framing}}}}.c $(ls /t/lib/vorbis/*.c | grep -v "barkmel\\|tone\\|psytune\\|vorbisenc\\|vorbisfile") ' \
            f'/t/lib/theora/{{{{apiwrapper,bitpack,decapiwrapper,decinfo,decode,dequant,fragment,huffdec,idct,tinfo,internal,quant,state}}}}.c -o {{}} -lm -lpthread'
    build = build.replace('{{', '{').replace('}}', '}')
    return container(o, build.replace('{}', '', 1).replace('{}', 'v', 1) + ' & ' + build.replace('{}', '-fsanitize=thread', 1).replace('{}', 'w', 1) + f' & wait; ./v 20 {" ".join(names)}; ./w 20 {" ".join(names)}',
                     '-v', f'{BUILD / "sources/FNA/lib/Theorafile"}:/t:ro')


def natives(o, folder):
    names = json.loads((BUILD / 'host/natives.json').read_text())
    game = BUILD / 'sd/switch/celeste-nx'
    for library in ('fmod', 'fmodstudio'):
        out = subprocess.run(['nm', '-D', '--defined-only', game / f'system/lib/lib{library}.so'], capture_output=True, text=True, check=True).stdout
        names[library] = [line.split()[-1].partition('@')[0] for line in out.splitlines()]
    names['__Internal'] = re.findall(r'EXPORT\((\w+)\)', (ROOT / 'host/imports.c').read_text())
    (o / 'natives.json').write_text(json.dumps(names))
    return container(o, 'python3 -B n.py /game /mods 2> errors.txt', '-v', f'{game}:/game:ro', *(('-v', f'{Path(folder).resolve()}:/mods:ro') if folder else ()))


def scan_pack(folder):
    """Fast static audit of a mod pack folder before putting it on the console."""
    root = Path(folder)
    zips = sorted(root.glob('*.zip'))
    bad, newer, repeats, shaders, videos_list, big_banks = [], [], [], [], [], []
    map_count = 0
    everest_ver = 6823
    evs = BUILD / 'sources/Everest/Celeste.Mod.mm/Mod/Everest/Everest.cs'
    if evs.exists():
        m = re.search(r'VersionString\s*=\s*"1\.(\d+)', evs.read_text(errors='replace'))
        if m: everest_ver = int(m.group(1))
    for zp in zips:
        try:
            with zipfile.ZipFile(zp) as z:
                for info in z.infolist():
                    n, low = info.filename, info.filename.lower()
                    if low.startswith('maps/') and low.endswith('.bin'): map_count += 1
                    elif low.endswith(('.cso', '.fx')): shaders.append(f'{zp.name}:{n}')
                    elif low.endswith('.ogv'): videos_list.append(f'{zp.name}:{n}')
                    elif low.endswith('.bank') and info.file_size > 50 << 20: big_banks.append(f'{zp.name}:{n} ({info.file_size >> 20} MB)')
                    elif low in ('everest.yaml', 'everest.yml'):
                        txt = z.read(n).decode('utf-8', errors='replace')
                        for m in re.finditer(r'Name:\s*(?:Everest|EverestCore)\s*\n\s*Version:\s*1\.(\d+)', txt):
                            if int(m.group(1)) > everest_ver: newer.append(f'{zp.name} (Everest 1.{m.group(1)})')
                    elif low.endswith('.xml') and 'sprite' in low and info.file_size < 512 << 10:
                        txt = z.read(n).decode('utf-8', errors='replace')
                        for m in re.finditer(r'frames="([^"]*\*(\d+)[^"]*)"', txt):
                            if int(m.group(2)) >= 1000: repeats.append(f'{zp.name}:{n} ({m.group(1)[:40]})')
        except Exception as e:
            bad.append(f'{zp.name}: {e}')
    lines = [f'{len(zips)} zips, {map_count} maps, {len(shaders)} shaders, {len(videos_list)} videos, {len(big_banks)} banks >50 MB, {len(repeats)} sprite repeats >=1000']
    if bad: lines.append('bad zips: ' + ', '.join(bad[:10]))
    if newer: lines.append(f'needs Everest >1.{everest_ver}: ' + ', '.join(newer[:10]))
    if repeats: lines.append('sprite repeats: ' + ', '.join(repeats[:6]))
    if big_banks: lines.append('large banks: ' + ', '.join(big_banks[:6]))
    code_n, log_n = check('natives=' + str(root))
    code_s, log_s = check('shapes=' + str(root))
    lines.append(f'natives: {"FAILED" if code_n else "good"} ({log_n.splitlines()[0] if log_n else ""})')
    lines.append(f'shapes: {"FAILED" if code_s else "good"} ({log_s.splitlines()[0] if log_s else ""})')
    return (1 if (bad or newer or code_n or code_s) else 0), '\n'.join(lines)


def check(name):
    name, _, folder = name.partition('=')
    if name == 'scan': return scan_pack(folder)
    with tempfile.TemporaryDirectory(dir=ROOT / 'artifacts/tests') as t:
        o = Path(t)
        shutil.copytree(ROOT / 'tests' / name, o, dirs_exist_ok=True)
        if name == 'sources':
            r = subprocess.run([sys.executable, '-B', 'verify.py', ROOT / 'eng'], cwd=o, capture_output=True, text=True)
            return r.returncode, r.stdout + r.stderr
        if name == 'hooks':
            for folder in ('dll', 'dll2'):
                (o / folder).mkdir()
                for file in (*(BUILD / 'game').glob('*.dll'), BUILD / 'mod/CelesteNX/CelesteNX.dll'): shutil.copy2(file, o / folder)
            shutil.copy2(ROOT / 'host/ahead.c', o)
            # Without, then with the native code of the launcher, and hooks linked as on the console.
            return container(o, project('v', 'cp -r vout vout2; gcc -O2 -shared -fPIC -o vout2/__Internal.so ahead.c; cp vout2/__Internal.so dll2/\n'
                                        'dotnet vout/v.dll /o/dll > one.txt 2>&1 & first=$!; MONOMOD_DirectHooks=1 dotnet vout2/v.dll /o/dll2 > two.txt 2>&1 || bad=1; wait $first || bad=1; cut -c1-260 one.txt two.txt; exit ${bad:-0}'))
        if name == 'corners':
            for folder, file in (('ancien', plain_fna()), ('neuf', BUILD / 'game/FNA.dll')): (o / folder).mkdir(); shutil.copy2(file, o / folder)
            shutil.copy2(ROOT / 'host/sprites.c', o)
            return container(o, 'gcc -O2 -shared -fPIC -o sprites.so sprites.c -lm\ndotnet build -c Release -o dout d 2>&1 | { grep " error " || true; } | head\ndotnet build -c Release -o mout m 2>&1 | { grep " error " || true; } | head\ndotnet mout/m.dll')
        if name == 'batches':
            (o / 'dll').mkdir()
            for file in (BUILD / 'game').glob('*.dll'):
                if file.name.startswith(('FNA', 'MonoMod', 'Mono.Cecil')): shutil.copy2(file, o / 'dll')
            return container(o, 'gcc -O2 -shared -fPIC -o libFNA3D.so fna3d.c\n' + project('s', 'cp dll/*.dll sout/; LD_LIBRARY_PATH=/o DOTNET_TC_CallCounting=0 DOTNET_TC_OnStackReplacement=0 DOTNET_TieredPGO=0 dotnet sout/s.dll'))
        if name == 'mods': return prepared(o, folder)
        if name == 'crypto':
            for file in ('AesCipher.Libnx.cs', 'BasicSymmetricCipher.cs', 'ILiteSymmetricCipher.cs'):
                shutil.copy2(BUILD / 'sources/coreclr/src/libraries/System.Security.Cryptography/src/System/Security/Cryptography' / file, o)
            return container(o, project('v', 'dotnet vout/v.dll'))
        if name == 'targets': return targets(o)
        if name == 'natives': return natives(o, folder)
        if name == 'video': return videos(o, folder)
        if name == 'shapes':
            (o / 'dll').mkdir(); shutil.copy2(BUILD / 'game/Mono.Cecil.dll', o / 'dll'); shutil.copy2(plain_game(), o / 'plain.dll'); shutil.copy2(BUILD / 'game/Celeste.dll', o / 'ours.dll')
            return container(o, project('v', 'dotnet vout/v.dll plain.dll ours.dll /m'), '-v', f'{Path(folder).resolve()}:/m:ro')
        if name in ('water', 'saves'):
            plain = plain_game().parent
            (o / 'dll').mkdir()
            for file in ('Celeste.dll', 'FNA.dll'): shutil.copy2(BUILD / 'game' / file, o / 'dll')
            return container(o, project('v', 'dotnet vout/v.dll /plain /ours'), '-v', f'{plain}:/plain:ro', '-v', f'{BUILD / "game"}:/ours:ro')
        if name == 'soft': return soft(o)
        if name == 'split': return split(o, folder)
        if name == 'speeds':
            for file in ('SpeedChooser.cs', 'ChipChooser.cs'): shutil.copy2(ROOT / 'src/CelesteNX' / file, o)
            return container(o, project('v', 'dotnet vout/v.dll'))
        if name == 'memory':
            for folder in ('a/b', 'host'): (o / folder).mkdir(parents=True)
            shutil.copy2(ROOT / 'host/memory.c', o / 'host')
            return container(o, 'cp m.c a/b; gcc -O2 -g -Wall -Wno-unused -Wno-deprecated-declarations -Wno-misleading-indentation -fno-builtin-malloc -I console a/b/m.c -o m -lpthread; ./m')
        if name == 'shaders':
            for file in ('shaders.c', 'shaders.h'): shutil.copy2(ROOT / 'host' / file, o)
            return container(o, 'mkdir -p "a/sdmc:/switch/celeste-nx" "b/sdmc:/switch/celeste-nx"; for s in address,undefined thread; do gcc -g -O1 -Wall -Wextra -fsanitize=$s \'-DCELESTE_DRIVER="0123456789abcdef0123"\' -I console s.c shaders.c -o s-$s -lz -lpthread & done; wait\n'
                                '(cd a; ../s-address,undefined > out.txt 2>&1) & a=$!; (cd b; ../s-thread > out.txt 2>&1) & b=$!; bad=0; wait $a || bad=1; wait $b || bad=1; grep -h -v "^HOST" a/out.txt b/out.txt | sort | uniq -c | cut -c1-200 | head -40; exit $bad',
                             '-v', f'{ROOT / "tests/files/console"}:/o/console:ro')
        if name == 'files':
            return files(o, folder)
        library = base_library()
        return container(o, project('v', 'dotnet vout/v.dll'), '-e', 'DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1', '-v', f'{library}:/n/c.dll:ro', '-v', f'{library}:/usr/share/dotnet/shared/Microsoft.NETCore.App/10.0.12/System.Private.CoreLib.dll:ro',
                         '-v', f'{BUILD / "sources/coreclr/artifacts/bin/System.Linq/Release/net10.0/System.Linq.dll"}:/usr/share/dotnet/shared/Microsoft.NETCore.App/10.0.12/System.Linq.dll:ro')


def files(o, folder):
    """The file layer of the launcher on a made-up card, then banks read inside archives: made here, and those of a folder of mods."""
    (o / 'host').mkdir()
    for name in ('bootcache.c', 'packed.c', 'packed.h'): shutil.copy2(ROOT / 'host' / name, o / 'host')
    pal = ROOT / 'artifacts/build/sources/coreclr/src/native/libs'
    for name in ('System.Native/pal_io_libnx.h', 'Common/nxvm.h'): (o / 'pal' / name).parent.mkdir(parents=True); shutil.copy2(pal / name, o / 'pal' / name)
    mods, raw = o / 'b/sdmc:/switch/celeste-nx/Mods', o / 'b/raw'
    mods.mkdir(parents=True); raw.mkdir()
    dice, lines = random.Random(3), []
    noise = lambda n: dice.randbytes(n)
    text = lambda n: b''.join(b'%d %x;' % (k * 7919 % 1000, k) for k in range(n // 8))[:n]
    mixed = b''.join(noise(dice.randrange(1, 90000)) if k % 3 else text(dice.randrange(1, 200000)) for k in range(260))
    kinds = {'noise.bank': noise(9 << 20), 'text.bank': text(20 << 20), 'mixed.bank': mixed, 'tiny.bank': b'', 'zero.bank': bytes(13 << 20), 'other.bank': None}
    for level in (0, 1, 6, 9):
        with zipfile.ZipFile(mods / f'made{level}.zip', 'w', zipfile.ZIP_DEFLATED if level else zipfile.ZIP_STORED, compresslevel=level or None) as z:
            z.comment = b'a comment at the end'
            for name, data in kinds.items():
                z.writestr('Maps/' + name + '.bin', b'not a bank')
                whole = b'nothing' if data is None else b'RIFF' + data
                z.writestr('Audio/' + name, whole); (raw / f'{level}{name}').write_bytes(whole); lines.append(f'/switch/celeste-nx/Mods/made{level}.zip/Audio/{name}\traw/{level}{name}')
    (o / 'b/banks.txt').write_text('\n'.join(lines) + '\n')
    more = ''
    if folder:   # the largest banks of each mod, 700 MB at most
        real, room = o / 'c', 700 << 20
        (real / 'sdmc:/switch/celeste-nx/Mods').mkdir(parents=True); (real / 'raw').mkdir(); lines = []
        for archive in sorted(Path(folder).glob('*.zip')):
            with zipfile.ZipFile(archive) as z:
                for info in sorted((i for i in z.infolist() if i.filename.endswith('.bank')), key=lambda i: -i.file_size)[:3]:
                    if info.file_size > room: continue
                    room -= info.file_size; kept = real / 'sdmc:/switch/celeste-nx/Mods' / archive.name
                    if not kept.is_symlink(): kept.symlink_to(Path('/mods') / archive.name)
                    (real / 'raw' / str(len(lines))).write_bytes(z.read(info)); lines.append(f'/switch/celeste-nx/Mods/{archive.name}/{info.filename}\traw/{len(lines)}')
        (real / 'banks.txt').write_text('\n'.join(lines) + '\n')
        more = ' && (cd c; ../f banks 20)'
    return container(o, 'set -e; gcc -O2 -g -Wall -I console -I . -I host f.c host/packed.c -o f -lz -lpthread; mkdir p q; '
                     'for n in p q; do gcc $([ $n = q ] && echo -DHOST) -O2 -Wall -Wno-unused-function -I console -I . p.c -Wl,--wrap=read -o $n/run -lpthread; done; '
                     '(./f && ./f) & a=$!; (cd b; ../f banks) & b=$!; (cd p; ./run) & c=$!; (cd q; ./run) & d=$!; for n in $a $b $c $d; do wait $n; done' + more,
                     *(('-v', f'{Path(folder).resolve()}:/mods:ro') if folder else ()))


def engine(o):
    """The real graphics engine with the graphics chip of this PC (off screen, SDL2 and OpenGL needed). Gives what runs a test and its settings, or what went wrong."""
    kept, source = ROOT / 'artifacts/tests', BUILD / 'sources/FNA/lib/FNA3D'
    (o / 'dll').mkdir()
    shutil.copy2(BUILD / 'game/FNA.dll', o / 'dll')
    code, log = container(o, project('v'))
    if code or not (o / 'vout/v.dll').exists(): return None, log
    if not (kept / 'dotnet/dotnet').exists():
        code, more = container(kept, 'mkdir -p dotnet/shared/Microsoft.NETCore.App; cp -r /usr/share/dotnet/{dotnet,host} dotnet/; cp -r /usr/share/dotnet/shared/Microsoft.NETCore.App/10.* dotnet/shared/Microsoft.NETCore.App/')
        if code: return None, more
    for command in (['cmake', '-S', source, '-B', kept / 'fna3d', '-DBUILD_SDL3=OFF', '-DBUILD_VULKAN=OFF', '-DCMAKE_POLICY_VERSION_MINIMUM=3.5', '-DCMAKE_BUILD_TYPE=Release'], ['make', '-C', kept / 'fna3d', '-j2']):
        r = subprocess.run(command, capture_output=True, text=True)
        if r.returncode: return None, (r.stdout + r.stderr)[-3000:]
    return (kept / 'dotnet/dotnet', o / 'vout/v.dll', kept / 'fna3d/libFNA3D.so'), {**os.environ, 'SDL_VIDEODRIVER': 'offscreen', 'SDL_AUDIODRIVER': 'dummy', 'FNA3D_FORCE_DRIVER': 'OpenGL', 'FNA_PLATFORM_BACKEND': 'SDL2', 'DOTNET_ROOT': str(kept / 'dotnet'), 'HOME': str(o)}


def split(o, folder):
    """Every effect whole, then in two parts: all the work in the second one (0, and 100 for the early cut), chosen by looking (-2), and too small on purpose (30), which has to be seen."""
    tools, base = engine(o)
    if not tools: return 1, base
    dotnet, test, library = tools
    (o / 'effects').mkdir()
    seen = set()
    for path in sorted(Path(folder).glob('*.zip')):
        with zipfile.ZipFile(path) as z:
            for name in z.namelist():
                if not name.lower().endswith(('.cso', '.fxb')): continue
                data = z.read(name)
                if data not in seen: (o / 'effects' / f'{path.stem}__{Path(name).name}').write_bytes(data)
                seen.add(data)

    def play(run):
        name, more = run
        r = subprocess.run(['timeout', '170', dotnet, test, o / 'effects', library, o / name], env={**base, **more}, capture_output=True, text=True)
        return r.returncode, r.stdout + r.stderr

    def grainy(text):
        """The effects that the driver drew with the looser rule, for fine grain."""
        name, found = '', set()
        for line in text.splitlines():
            if line.startswith('EFFECT '): name = line[7:]
            elif line.endswith(', loosely'): found.add(name)
        return {'LOOSE': '|'.join(sorted(found))}

    log, bad = '', not seen
    for profile, more in (('OpenGL', {}), ('OpenGL ES', {'FNA3D_OPENGL_FORCE_ES3': '1'})):
        runs = [('whole', {'FNA3D_WHOLE_EFFECTS': '1'}), ('second', {'FNA3D_SPLIT_SCALE': '0'}), ('second early', {'FNA3D_SPLIT_SCALE': '100'}), ('chosen', {'FNA3D_SPLIT_SCALE': '-2'}), ('coarse', {'FNA3D_SPLIT_SCALE': '30'})]
        with ThreadPoolExecutor(2) as pool: results = dict(zip((name for name, _ in runs), pool.map(play, [(name, {**more, **extra}) for name, extra in runs])))
        for name, (code, text) in results.items():
            lines = text.splitlines()
            chosen = sorted(line.split(': ')[-1].split(' of ')[0] for line in lines if 'operations: 1/' in line and ' of ' in line.split(': ')[-1])
            log += f'\n        {profile}, {name}: ' + ' '.join(line.strip() for line in lines if 'pictures, ' in line or 'in two parts' in line) + ''.join(f' {k} x{chosen.count(k)}' for k in dict.fromkeys(chosen))
            log += ''.join('\n          ' + line[:300] for line in lines if 'drawn whole' in line or 'xception' in line or 'rror' in line)
            bad |= bool(code) or 'drawn whole' in text
        for name, allowed in (('second', 1), ('second early', 1), ('chosen', 4), ('coarse', 4)):
            r = subprocess.run([dotnet, test, 'compare', o / 'whole', o / name, str(allowed)], env={**base, **(grainy(results[name][1]) if name == 'chosen' else {})}, capture_output=True, text=True)
            log += f'\n        {name}, over {allowed} of 255:\n' + (r.stdout + r.stderr[-1000:]).rstrip()
            if name == 'coarse' and not r.returncode and not re.search(r'in two parts: [1-9]', results[name][1]): log += '\n        no effect is drawn in two parts: nothing to see here, check another folder too'
            else: bad |= bool(r.returncode) != (name == 'coarse')
        # What moves, 64 pictures in a row: small pictures drawn in advance, then badly on purpose
        runs = [('moves whole', {'FNA3D_WHOLE_EFFECTS': '1'}), ('moves', {'FNA3D_SPLIT_SCALE': '-3'}), ('moves badly', {'FNA3D_SPLIT_SCALE': '-3', 'FNA3D_SPLIT_REUSE': '2'})]
        with ThreadPoolExecutor(3) as pool: results = dict(zip((name for name, _ in runs), pool.map(play, [(name, {**more, 'MOVES': '1', **extra}) for name, extra in runs])))
        for name, (code, text) in results.items():
            log += f'\n        {profile}, {name}: ' + ' '.join(line.strip() for line in text.splitlines() if 'pictures, ' in line or 'in two parts' in line)
            bad |= bool(code) or 'drawn whole' in text or (name == 'moves' and re.search(r'in two parts: \d+ times, 0 ', text) is not None)
        for name in ('moves', 'moves badly'):
            r = subprocess.run([dotnet, test, 'compare', o / 'moves whole', o / name, '4', '4'], env={**base, **grainy(results['moves'][1])}, capture_output=True, text=True)
            log += f'\n        {name}, over 4 of 255:\n' + (r.stdout + r.stderr[-1000:]).rstrip()
            # A folder with next to nothing that moves cannot show what goes wrong: a larger one has to.
            cut = {part.split('\n')[0] for part in results['moves'][1].split('EFFECT ')[1:] if 'operations: 1/' in part}
            if name == 'moves badly' and not r.returncode and len(cut) < 5: log += f'\n        only {len(cut)} effects that move: nothing to see here, check another folder too'
            else: bad |= bool(r.returncode) != (name == 'moves badly')
        if os.environ.get('KEEP'): shutil.copytree(o, Path(os.environ['KEEP']) / profile, dirs_exist_ok=True)
        bad |= blurs([dotnet, test, 'blur', o / 'effects', library], {**base, **more}, lines := [])
        log += f'\n        {profile}, blurs with four reads:' + ''.join('\n          ' + line for line in lines)
    return bad, log


def soft(o):
    """Targets that hold something soft are kept smaller: looks the same, also when what is drawn into them changes, and never for something sharp. Then for all of them, which has to be seen."""
    tools, base = engine(o)
    if not tools: return 1, base
    dotnet, test, library = tools
    log, bad = '', False
    runs = [(profile + name, {**more, **extra}) for profile, more in (('', {}), ('ES ', {'FNA3D_OPENGL_FORCE_ES3': '1'}))
            for name, extra in (('whole', {'FNA3D_WHOLE_TARGETS': '1'}), ('soft', {}), ('always', {'FNA3D_SOFT': '3'}))]
    def play(run): return subprocess.run(['timeout', '100', dotnet, test, library, o / run[0]], env={**base, **run[1]}, capture_output=True, text=True)
    with ThreadPoolExecutor(3) as pool: results = dict(zip((name for name, _ in runs), pool.map(play, runs)))
    for name, r in results.items():
        text = r.stdout + r.stderr
        bad |= bool(r.returncode) or 'xception' in text or 'stay whole' in text
        log += ''.join('\n          ' + line[:300] for line in text.splitlines() if 'xception' in line or 'stay whole' in line)
        if name.endswith('whole'): bad |= 'Target of' in text; continue
        scene, seen = '', {}
        for line in text.splitlines():
            if line.startswith('SCENE '): scene = line[6:]
            elif line.startswith('Target of'): seen.setdefault(scene, []).append(line.partition(': ')[2])
        log += f'\n        {name}: ' + '; '.join(f"{scene}: {', '.join(lines)}" for scene, lines in seen.items())
        if name.endswith('soft'):
            small = {scene for scene, lines in seen.items() if any(line.startswith('1/') for line in lines)}
            bad |= small != {'light', 'sharp later', 'sharp target later', 'more later', 'read later', 'repeated', 'swapped', 'alpha'}
        r = subprocess.run([dotnet, test, 'compare', o / name.replace('soft', 'whole').replace('always', 'whole'), o / name, '4'], env=base, capture_output=True, text=True)
        log += '\n' + (r.stdout + r.stderr[-1000:]).rstrip()
        bad |= bool(r.returncode) != name.endswith('always')
    return bad, log


def blurs(command, env, log):
    """Four reads have the average and the strength of grain of the original, and are only used where they do."""
    runs = [subprocess.run(['timeout', '60', *command], env={**env, **more}, capture_output=True, text=True) for more in ({'FNA3D_WHOLE_EFFECTS': '1'}, {})]
    if any('no such blur' in r.stdout for r in runs): log.append('none in this folder'); return 0
    before, after = ([re.match(r'BLUR (.*): (\S+) from the average, grain (\S+), over a row (\S+), strength (\S+), sum (\d+)', line).groups() for line in r.stdout.splitlines() if line.startswith('BLUR ')] for r in runs)
    bad = any(r.returncode for r in runs) or not before or len(before) != len(after) or 'pixels: 4 reads' not in runs[1].stdout + runs[1].stderr or 'pixels: 4 reads' in runs[0].stdout + runs[0].stderr
    for (name, mean, grain, row, strong, bits), (_, mean2, grain2, row2, strong2, bits2) in zip(before, after):
        short = not name.endswith(('more than a pixel', 'another size'))
        good = (bits != bits2 and abs(float(mean2)) < 0.05 and abs(float(strong2) - 1) < 0.01 and abs(float(grain2) / float(grain) - 1) < 0.02 and float(row2) < float(row) * 1.05) if short else bits == bits2
        log.append(f"{'' if good else 'WRONG '}{name}: {mean} then {mean2} from the average, blur {strong} then {strong2}, grain {grain} then {grain2}, over a row {row} then {row2}" + ('' if short else ', the same to the bit' if bits == bits2 else ', not the same'))
        bad |= not good
    if bad: log.append((runs[0].stderr + runs[1].stderr)[-600:])
    return bad


def targets(o):
    """Random drawing: with every copy, then without those that change nothing."""
    tools, base = engine(o)
    if not tools: return 1, base
    dotnet, test, library = tools

    def play(run):
        name, more, episodes = run
        r = subprocess.run(['timeout', '120', dotnet, test, str(episodes), '-1', library, o / name], env={**base, **more}, capture_output=True, text=True)
        return r.returncode, r.stdout + r.stderr[-1500:]

    # Then broken on purpose: this has to be seen.
    runs = [('every', {'FNA3D_EVERY_COPY': '1'}, 1500), ('fewer', {'PARTS': '1'}, 1500), *((kind, {'SPOIL': kind}, 150) for kind in ('screen', 'view', 'clear', 'filled', 'depth')),
            ('whole', {'FNA3D_WHOLE_TARGETS': '1'}, 'margins'), ('seen', {}, 'margins'), ('margin', {'SPOIL': 'margin'}, 'margins'),
            ('layers', {'SPOIL': 'layers'}, 0)]
    with ThreadPoolExecutor(2) as pool: results = list(pool.map(play, runs))
    read = {name: (o / name).read_text().splitlines() if (o / name).exists() else [] for name, *_ in runs}
    wrong = sum(a != b for a, b in zip(read['every'], read['fewer'])) + abs(len(read['every']) - len(read['fewer']))
    missed = [kind for kind in ('screen', 'view', 'clear', 'filled', 'depth', 'layers') if read[kind] == read['every'][:len(read[kind])]]
    log = '\n'.join(line[:260] for line in results[1][1].splitlines() if line.startswith('      ') or 'xception' in line)
    steady = [(a, b, c) for a, b, c in zip(read['whole'], read['seen'], read['margin']) if not a.startswith('~')]
    other = [a for a, b, _ in steady if a != b]
    log += '\n' + '\n'.join(l for l in results[8][1].splitlines() if 'margins:' in l) + f", {len(other)} of {len(steady)} wrong" + (f": {other[:6]}" if other else '')
    if all(a == c for a, _, c in steady): missed.append('margin')
    wrong += len(other) + (len(steady) < 3000)
    if wrong:
        episode = 'layers'
        shown = 0
        for expected, actual in zip(read['every'], read['fewer']):
            if expected.startswith('episode '): episode = expected
            if expected != actual:
                log += f'\n        {episode}: expected {expected}, got {actual}'
                shown += 1
                if shown >= 5: break
    log += f"\n        {len(read['every'])} lines, {wrong} different" + (f", not seen when broken: {missed}" if missed else ', broken on purpose: seen')
    good = not wrong and not missed and len(read['every']) > 10000 and not results[0][0] and not results[1][0]
    return 0 if good else 1, log


def base_library():
    """The modified base library of .NET, but for this PC."""
    source = BUILD / 'sources/coreclr'
    library = source / 'artifacts/bin/coreclr/linux.x64.Release/IL/System.Private.CoreLib.dll'
    if library.exists() and library.stat().st_mtime > (source / 'artifacts/bin/coreclr/libnx.arm64.Release/IL/System.Private.CoreLib.dll').stat().st_mtime: return library
    r = subprocess.run(['docker', 'run', '--rm', '--cpus', '3', '--user', f'{os.getuid()}:{os.getgid()}', '-e', 'HOME=/tmp', '-e', 'DOTNET_CLI_HOME=/tmp', '-e', 'DOTNET_CLI_TELEMETRY_OPTOUT=1', '-e', 'NuGetAuditLevel=critical',
                        '-e', 'NUGET_PACKAGES=/work/artifacts/cache/nuget', '-v', f'{ROOT}:/work', '-w', f'/work/{source.relative_to(ROOT)}', '--entrypoint', 'bash', 'celeste-switch-builder',
                        'build.sh', 'clr.corelib', '-os', 'linux', '-arch', 'x64', '-c', 'Release', '/p:PublicSign=true'], capture_output=True, text=True)
    if r.returncode: raise SystemExit((r.stdout + r.stderr)[-3000:])
    return library


def main():
    names = sys.argv[1:] or NAMES
    if {n for n in names if not (n.startswith(('mods=', 'split=', 'files=', 'natives=', 'video=', 'shapes=', 'scan=')) and Path(n.partition('=')[2]).is_dir())} - set(NAMES): raise SystemExit(__doc__)
    (ROOT / 'artifacts/tests').mkdir(parents=True, exist_ok=True)
    failed = 0
    with ThreadPoolExecutor(2) as pool:
        for name, (code, log) in zip(names, pool.map(check, names)):
            print(f'== {name}: {"FAILED" if code else "good"}\n{log.rstrip()}\n', flush=True)
            failed |= code
    raise SystemExit(bool(failed))


if __name__ == '__main__': main()
