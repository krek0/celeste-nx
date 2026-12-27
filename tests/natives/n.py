"""Every native function that the game and the mods ask for, and whether the program of the console has it."""
import hashlib, json, re, sys, zipfile
from collections import defaultdict
from multiprocessing import Pool
from pathlib import Path
import dnfile

# Windows, Linux and macOS themselves, and libraries that this port does not have.
ELSEWHERE = re.compile(r'^(kernel32|kernelbase|user32|ole32|shlwapi)(\.dll)?$|^lib(c|System|dl\.so\.2)$|^/System/|^__Native$|^(discord_game_sdk|cimgui|fmod_SDL)$', re.I)
OTHER_SYSTEMS = re.compile('Android|iPhone|UIKit|WinRT|GDK|D3D|WindowsMessage|Chromebook|DeXMode')


def asked(name, data):
    try: pe = dnfile.dnPE(data=data)
    except Exception: return
    tables = getattr(getattr(pe, 'net', None), 'mdtables', None)
    if tables is None or tables.ImplMap is None: return
    for row in tables.ImplMap.rows:
        yield str(row.ImportScope.row.Name), str(row.ImportName)


def programs(folder):
    for path in sorted(Path(folder).glob('*')):
        if path.suffix == '.dll': yield path.name, path.read_bytes()
        elif path.suffix == '.zip':
            with zipfile.ZipFile(path) as z:
                for n in z.namelist():
                    if n.lower().endswith('.dll'): yield f'{path.name}/{n}', z.read(n)


def one(job):
    name, data = job
    return name, sorted(set(asked(name, data)))


def jobs(folders):
    # The same program is in several packs, and the files of .NET itself have their functions inside the runtime.
    seen = set()
    for folder in folders:
        for name, data in programs(folder):
            key = hashlib.sha1(data).digest()
            if key in seen or re.match(r'(System|Microsoft)\.|mscorlib|netstandard', name.split('/')[-1]): continue
            seen.add(key)
            yield name, data


if __name__ == '__main__':
    found = defaultdict(set)
    with Pool(4) as pool:
        for name, entries in pool.imap_unordered(one, jobs(sys.argv[1:]), 4):
            for entry in entries: found[entry].add(name)
    provided = {(library, entry) for library, entries in json.loads(Path('/o/natives.json').read_text()).items() for entry in entries}

    def known(library, entry):
        library = re.split(r'\.(?:dll|so|dylib)\b', library.removeprefix('lib'))[0]
        return (library, entry) in provided or library == 'theorafilebun' and ('theorafile', entry) in provided

    missing = {key: names for key, names in found.items() if not known(*key)}
    # The game and .NET never call these ones here. A mod that does gets the error of a computer that does not have the library.
    others = {key for key in missing if ELSEWHERE.search(key[0]) or key[0] == 'SDL2' and OTHER_SYSTEMS.search(key[1])}
    for key in sorted(set(missing) - others): print('MISSING', *key, 'for', ', '.join(sorted(missing[key])))
    asking = defaultdict(set)
    for key in others: asking[key[0]] |= {n for n in missing[key] if '/' in n}
    print(f'{len(found)} functions, {len(found) - len(missing)} in the program, {len(others)} of other systems, {len(missing) - len(others)} missing')
    for library, names in sorted(asking.items()):
        if names: print(f'only on a computer: {library}, for', ', '.join(sorted(names)))
    raise SystemExit(len(missing) > len(others))
