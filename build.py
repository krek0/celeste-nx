#!/usr/bin/env python3
"""Build Celeste NX. Needs Docker, Git and Python; everything else is in the container.

  build.py --fmod-android FMOD.tar.gz --game DIR         everything
  build.py ... --until host                              stop after a stage
  build.py ... --redo mesa                               forget that a stage was done

It gives artifacts/build/CelesteNX-x86_64.AppImage, the application that players use, with the engine inside, and artifacts/build/sd,
the files for the SD card that this application makes of this game.

Each stage runs again only when something it reads has changed: its recipe, its sources, or the result of another stage.
Edit the sources in artifacts/build/sources directly; the build writes the edits to patches/ (see eng/sources.py).
Nothing here is ever published, and the game never enters the engine. Unmodified FMOD runtime .so files are bundled in engine/fmod/ for releases (with permission from Firelight Technologies)."""
import argparse, hashlib, json, os, shutil, subprocess, sys, time, zipfile
from pathlib import Path
ROOT = Path(__file__).resolve().parent
sys.path.insert(0, str(ROOT / 'eng'))
sys.dont_write_bytecode = True
IMAGE = 'celeste-switch-builder'
FMOD = 'e374d9d4e189281d3a24b6459614df48a24b9816c829fded449ec14b7b0baccb'
STAGES = ['runtime', 'fna', 'everest', 'sdl', 'fna3d', 'mesa', 'lua', 'fmod', 'host', 'manager', 'app', 'engine', 'game', 'mod', 'sd', 'package']


def options():
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument('--fmod-android', type=Path, required=True, help='fmodstudioapi11014android.tar.gz, from fmod.com')
    p.add_argument('--game', type=Path, required=True, help='The folder of the game, for Linux or for Windows')
    p.add_argument('--output', type=Path, default=ROOT / 'artifacts/build', help='Inside this folder (default: artifacts/build)')
    p.add_argument('--jobs', type=int, default=max(1, (os.cpu_count() or 2) - 1))
    p.add_argument('--until', choices=STAGES)
    p.add_argument('--redo', nargs='+', choices=STAGES, default=[])
    a = p.parse_args()
    for key in ('fmod_android', 'game', 'output'):
        setattr(a, key, getattr(a, key).resolve())
    if not a.output.is_relative_to(ROOT): p.error('--output must be inside ' + str(ROOT))
    for file in (a.fmod_android, a.game / 'Celeste.exe'):
        if not file.is_file(): p.error('No such file: ' + str(file))
    return a


def enter(a):
    """Run this same file in the container."""
    if subprocess.run(['docker', 'image', 'inspect', IMAGE], capture_output=True).returncode:
        subprocess.run(['docker', 'build', '--platform', 'linux/amd64', '-t', IMAGE, ROOT], check=True)
    (ROOT / 'artifacts').mkdir(exist_ok=True)
    command = ['docker', 'run', '--rm', '--init', '--platform', 'linux/amd64', '--user', f'{os.getuid()}:{os.getgid()}', '--cap-drop', 'ALL',
               '--security-opt', 'no-new-privileges', '--name', 'celeste-nx-build', '--cpus', str(a.jobs), '--env', 'CELESTE_NX_BUILD=1', '--volume', f'{ROOT}:/work']
    inside = ['--jobs', a.jobs, '--output', Path('/work') / a.output.relative_to(ROOT)]
    for name in ('fmod-android', 'game'):
        file = getattr(a, name.replace('-', '_'))
        command += ['--volume', f'{file}:/inputs/{file.name}:ro']
        inside += ['--' + name, '/inputs/' + file.name]
    if a.until: inside += ['--until', a.until]
    if a.redo: inside += ['--redo', *a.redo]
    raise SystemExit(subprocess.run([*command, '--entrypoint', 'python3', IMAGE, '-B', '/work/build.py', *map(str, inside)]).returncode)


class Build:
    def __init__(self, a):
        self.a, self.out, self.record = a, a.output, a.output / 'stages.json'
        self.done = json.loads(self.record.read_text()) if self.record.exists() else {}
        for name in a.redo: self.done.pop(name, None)

    def print(self, things):
        """One hash for files, folders, texts and Git checkouts."""
        from sources import git
        from support import digest
        h = hashlib.sha256()
        for thing in things:
            if isinstance(thing, Path) and (thing / '.git').exists(): value = git(thing, 'rev-parse', 'HEAD').decode()
            elif isinstance(thing, Path) and thing.is_dir():
                value = ''.join(f'{f.relative_to(thing)} {digest(f)}\n' for f in sorted(thing.rglob('*')) if f.is_file() and not {'bin', 'obj', '__pycache__'} & set(f.relative_to(thing).parts))
            elif isinstance(thing, Path): value = digest(thing)
            else: value = str(thing)
            h.update(f'{thing if not isinstance(thing, Path) else thing.name}\0{value}\0'.encode())
        return h.hexdigest()

    def stage(self, name, reads, gives, work):
        gives = [self.out / g for g in gives]
        key = self.print(reads)
        last = self.done.get(name)
        if last and last['reads'] == key and all(g.exists() for g in gives) and last['gives'] == self.print(gives):
            print(f'{name}: up to date', flush=True)
        else:
            print(f'\n== {name}', flush=True)
            start = time.monotonic()
            self.done.pop(name, None)
            work()
            self.done[name] = {'reads': key, 'gives': self.print(gives)}
            self.record.write_text(json.dumps(self.done, indent=2) + '\n')
            print(f'== {name}: {time.monotonic() - start:.0f} s', flush=True)
        if name == self.a.until: raise SystemExit(0)


def main():
    a = options()
    if not os.environ.get('CELESTE_NX_BUILD'): enter(a)
    from support import digest, download, run
    import sources
    out, jobs, py = a.output, a.jobs, sys.executable
    cache = ROOT / 'artifacts/cache'
    os.environ.update(HOME='/tmp', DOTNET_CLI_HOME='/tmp', DOTNET_NOLOGO='1', DOTNET_CLI_TELEMETRY_OPTOUT='1', NuGetAuditLevel='critical',
                      NUGET_PACKAGES=str(cache / 'nuget'), NUGET_HTTP_CACHE_PATH=str(cache / 'nuget-http'))
    if digest(a.fmod_android) != FMOD: raise SystemExit('Wrong FMOD file: this port needs fmodstudioapi11014android.tar.gz, version 1.10.14 for Android')
    out.mkdir(parents=True, exist_ok=True)
    b = Build(a)
    src = out / 'sources'
    lock = sources.prepare(src)

    runtime = src / 'coreclr'
    built = 'sources/coreclr/artifacts/'
    aot = 'sources/coreclr/artifacts/obj/coreclr/linux.x64.Release/aotjit'
    jit = aot + '/jit/libclrjit_universal_arm64_x64.so'
    corelib = built + 'bin/coreclr/libnx.arm64.Release/IL/System.Private.CoreLib.dll'
    framework = built + 'bin/runtime/net10.0-libnx-Release-arm64'
    native = runtime / 'artifacts/obj/coreclr/libnx.arm64.Release/coreclr-probe'

    def make_runtime():
        run([py, runtime / 'eng/libnx/build.py', '--flavor', 'coreclr', '--jobs', jobs], cwd=runtime)
        env = os.environ | json.loads((runtime / 'artifacts/horizon/environment.json').read_text())
        run(['cmake', '--build', native, '--target', 'coreclr_static', 'System.Native-Static', '--parallel', jobs], env=env)
        # The compiler that prepares files for the console on a PC: ordinary, except that long loops let the garbage collector stop them.
        if not (out / aot / 'CMakeCache.txt').exists():
            run(['bash', 'src/coreclr/build-runtime.sh', 'x64', 'release', '-os', 'linux', '-configureonly', '-subdir', 'aotjit',
                 '-cmakeargs', '-DLIBNX_AOT_POLLS=ON -DFEATURE_EVENT_TRACE=OFF -DFEATURE_PERFTRACING=OFF'], cwd=runtime)
        run(['cmake', '--build', out / aot, '--target', 'clrjit_universal_arm64_x64', '--parallel', jobs])
    b.stage('runtime', [runtime], [corelib, framework, jit, built + 'horizon/environment.json',
            *(f'{built}obj/coreclr/libnx.arm64.Release/coreclr-probe/{f}' for f in ('dlls/mscoree/coreclr/libcoreclr_static.a', 'libs-native/System.Native/libSystem.Native.a'))], make_runtime)
    # From here everything uses the console SDK of the runtime.
    os.environ.update(json.loads((runtime / 'artifacts/horizon/environment.json').read_text()))
    os.environ['PATH'] = f'{os.environ["DEVKITA64"]}/bin:{os.environ["DEVKITPRO"]}/tools/bin:' + os.environ['PATH']
    sdk = Path(os.environ['DEVKITPRO']) / 'libnx'

    fna = 'fna/bin/FNA.Core/release_net8.0/FNA.dll'
    b.stage('fna', [src / 'FNA'], [fna], lambda: run(['dotnet', 'build', src / 'FNA/FNA.Core.csproj', '-c', 'Release', '-p:TargetFrameworks=net8.0', f'-p:ArtifactsPath={out}/fna']))

    def make_everest():
        for project, folder in (('Celeste.Mod.mm', 'everest'), ('MiniInstaller', 'installer')):
            if (out / 'everest' / folder).exists(): shutil.rmtree(out / 'everest' / folder)
            run(['dotnet', 'publish', src / f'Everest/{project}/{project}.csproj', '-c', 'Release', '-o', out / 'everest' / folder,
                 f'-p:ArtifactsPath={out}/everest/build', '-p:RoslynVersion=5.0.0', '-p:MMUseSdkCompiler=true', '-p:UseSharedCompilation=false',
                 '-p:NuGetLockFilePath=packages.horizon.lock.json'], cwd=src / 'Everest')
    b.stage('everest', [src / 'Everest'], ['everest/everest', 'everest/installer'], make_everest)

    for name, folder, gives in (('sdl', 'SDL', ['libSDL2.a']), ('fna3d', 'FNA/lib/FNA3D', ['libFNA3D.a', 'libmojoshader.a'])):
        b.stage(name, [src / folder, sdk / 'lib/libnx.a'], [f'{name}/{g}' for g in gives],
                lambda: run([py, src / folder / 'build-horizon.py', '--libnx', sdk, '--output', out / name, '--jobs', jobs]))
    b.stage('mesa', [ROOT / 'native/mesa/build.py', src / 'mesa', sdk / 'lib/libnx.a'], ['mesa/libEGL.a'],
            lambda: run([py, ROOT / 'native/mesa/build.py', '--source', src / 'mesa', '--libnx', sdk, '--output', out / 'mesa', '--jobs', jobs]))
    b.stage('lua', [ROOT / 'native/lua/build.py', src / 'lua', out / 'everest/everest/KeraLua.dll'], ['lua/liblua54.a', 'lua/exports.json'],
            lambda: run([py, ROOT / 'native/lua/build.py', '--source', src / 'lua', '--keralua', out / 'everest/everest/KeraLua.dll', '--libnx', sdk, '--output', out / 'lua']))
    b.stage('fmod', [ROOT / 'native/fmod/prepare.py', ROOT / 'native/fmod/fmod_imports.py', src / 'hl2_nx', FMOD], ['fmod/so_util.c', 'fmod/imports.inc', 'fmod/sdk'],
            lambda: run([py, ROOT / 'native/fmod/prepare.py', '--archive', a.fmod_android, '--loader', src / 'hl2_nx', '--output', out / 'fmod']))
    b.stage('host', [ROOT / 'host', ROOT / 'native/fmod', runtime, native / 'dlls/mscoree/coreclr/libcoreclr_static.a', out / fna, src / 'FNA/lib/Theorafile', src / 'FNA/lib/FAudio', src / 'Everest/external/MonoMod',
                     *(out / f for f in ('fna3d/libFNA3D.a', 'fna3d/libmojoshader.a', 'sdl/libSDL2.a', 'mesa/libEGL.a', 'lua/liblua54.a', 'fmod/so_util.c', 'fmod/imports.inc'))],
            ['host/celeste-nx.nro', 'host/celeste-nx.nacp', 'host/celeste-nx.elf', 'host/natives.json'],
            lambda: run([py, ROOT / 'host/build.py', '--runtime', runtime, '--fna', out / fna, '--monomod', src / 'Everest/external/MonoMod', '--libraries', src / 'FNA/lib',
                         *(x for n in ('fmod', 'fna3d', 'sdl', 'mesa', 'lua') for x in ('--' + n, out / n)), '--output', out / 'host', '--jobs', jobs]))
    b.stage('manager', [ROOT / 'manager', sdk / 'lib/libnx.a'],
            ['manager/celeste-nx-manager.nro', 'manager/celeste-nx-manager.nacp', 'manager/celeste-nx-manager.elf'],
            lambda: run([py, ROOT / 'manager/build.py', '--output', out / 'manager', '--raw']))

    # The application, then the engine that goes with it. build.py uses the same program as the players.
    app, engine = out / 'celeste-nx', out / 'celeste-nx/engine'
    program = app / 'celeste-nx'

    def make_app():
        for old in app.glob('*') if app.exists() else ():
            if old != engine: shutil.rmtree(old) if old.is_dir() else old.unlink()
        run(['dotnet', 'publish', ROOT / 'app/CelesteNX.App.csproj', '-c', 'Release', '-r', 'linux-x64', '--self-contained', f'-p:ArtifactsPath={out}/app', '-o', app])
    b.stage('app', [ROOT / 'app'], ['celeste-nx/celeste-nx', 'celeste-nx/celeste-nx.dll'], make_app)

    def make_engine():
        if engine.exists():
            for old in engine.iterdir():
                if old.name == 'Mods': continue
                shutil.rmtree(old) if old.is_dir() else old.unlink()
        # Everest and its installer, with this FNA. Not what is only for a PC: other systems, the .NET that Everest downloads, its splash screen.
        useless = shutil.ignore_patterns('.git', '*.pdb', 'runtimes', 'EverestSplash', 'piton', 'piton-runtime.yaml', 'MiniInstaller-*', 'lib64-osx', 'lib64-win-*', 'osx', 'win.*', '*.so', '*.so.*')
        for name in ('everest', 'installer'): shutil.copytree(out / 'everest' / name, engine / 'installer', ignore=useless, dirs_exist_ok=True)
        shutil.copy2(out / fna, engine / 'installer/everest-lib/FNA.dll')
        # What answers in the place of Steam, for the game bought there.
        run(['dotnet', 'build', ROOT / 'src/Steamworks/Steamworks.NET.csproj', '-c', 'Release', f'-p:ArtifactsPath={out}/steamworks/build', '-o', out / 'steamworks'])
        steam = out / 'steamworks/Steamworks.NET.dll'
        shutil.copy2(steam, engine / 'installer/everest-lib/lib64-linux')
        # On-Switch Everest updater (runs MiniInstaller + managed crossgen2 on Celeste.dll when update-everest.flag is set).
        run(['dotnet', 'build', ROOT / 'src/SwitchUpdater/SwitchUpdater.csproj', '-c', 'Release', f'-p:ArtifactsPath={out}/updater/build', '-o', out / 'updater'])
        updater_dll = out / 'updater/SwitchUpdater.dll'
        # Managed crossgen2 for on-Switch AOT compilation of Celeste.dll during Everest updates.
        cg_out = out / 'crossgen2-managed'
        if cg_out.exists(): shutil.rmtree(cg_out)
        run(['dotnet', 'publish', runtime / 'src/coreclr/tools/aot/crossgen2/crossgen2.csproj', '-c', 'Release',
             '-o', cg_out, '-p:TargetOS=linux', '-p:TargetArchitecture=arm64', '-p:RuntimeIdentifier=',
             '-p:PublishSingleFile=false', '-p:SkipNativeJitCopy=true', '--no-self-contained'], cwd=runtime)
        (engine / 'crossgen2').mkdir()
        for dll in cg_out.glob('*.dll'):
            shutil.copy2(dll, engine / 'crossgen2' / dll.name)
        (engine / 'everest-version.txt').write_text(b.print([src / 'Everest'])[:12] + '\n')
        # The compiler, with the code generator made for this runtime.
        package = download(lock['crossgen2'], src / 'downloads/crossgen2.zip')
        (engine / 'compiler').mkdir()
        with zipfile.ZipFile(package) as z:
            for name in ('crossgen2', 'libjitinterface_x64.so'): (engine / 'compiler' / name).write_bytes(z.read('tools/' + name))
        (engine / 'compiler/crossgen2').chmod(0o755)
        shutil.copy2(out / jit, engine / 'compiler')
        # The runtime and every library that Everest has on a PC: a mod may ask for any of them.
        plain = out / 'managed'
        if plain.exists(): shutil.rmtree(plain)
        plain.mkdir()
        for file in (out / 'everest/everest').glob('*.dll'): shutil.copy2(file, plain)
        for file in (*(out / framework).glob('*.dll'), out / corelib, steam, updater_dll): shutil.copy2(file, plain)
        run([program, 'precompile', '--compiler', engine / 'compiler', '--input', plain, '--output', engine / 'managed'])
        for name in ('celeste-nx.nro', 'celeste-nx.nacp'): shutil.copy2(out / 'host' / name, engine)
        for name in ('celeste-nx-manager.nro', 'celeste-nx-manager.nacp'): shutil.copy2(out / 'manager' / name, engine)
        (engine / 'fmod').mkdir()
        for name in ('libfmod.so', 'libfmodstudio.so'):
            shutil.copy2(out / 'fmod/sdk/android' / name, engine / 'fmod' / name)
    b.stage('engine', [program.with_suffix('.dll'), ROOT / 'src/Steamworks', ROOT / 'src/SwitchUpdater', runtime / 'src/coreclr/tools/aot/crossgen2', runtime / 'src/coreclr/tools/Common/JitInterface/JitConfigProvider.cs', out / 'everest/everest', out / 'everest/installer', out / fna, json.dumps(lock['crossgen2']), out / jit, out / framework, out / corelib, out / 'host/celeste-nx.nro', out / 'manager/celeste-nx-manager.nro', out / 'fmod/sdk/android/libfmod.so', out / 'fmod/sdk/android/libfmodstudio.so'],
            [f'celeste-nx/engine/{f}' for f in ('installer', 'managed', 'compiler', 'crossgen2', 'everest-version.txt', 'celeste-nx.nro', 'celeste-nx.nacp', 'celeste-nx-manager.nro', 'celeste-nx-manager.nacp', 'fmod')], make_engine)

    # The mod needs the game to be compiled. It holds nothing of it.
    b.stage('game', [a.game / 'Celeste.exe', program.with_suffix('.dll'), engine / 'installer'], ['game'], lambda: run([program, 'patch', '--game', a.game, '--engine', engine, '--output', out / 'game']))

    def make_mod():
        (engine / 'Mods').mkdir(exist_ok=True)   # the name of the mod puts it before every other one
        target = engine / 'Mods/000-CelesteNX.zip'
        run(['dotnet', 'build', ROOT / 'src/CelesteNX/CelesteNX.csproj', '-c', 'Release', f'-p:PreparedInstall={out}/game', f'-p:ArtifactsPath={out}/mod/build', '-o', out / 'mod/CelesteNX'])
        with zipfile.ZipFile(target, 'w', zipfile.ZIP_DEFLATED) as z:
            z.write(ROOT / 'src/CelesteNX/everest.yaml', 'everest.yaml')
            z.write(out / 'mod/CelesteNX/CelesteNX.dll', 'CelesteNX.dll')
    b.stage('mod', [ROOT / 'src/CelesteNX', out / 'game/Celeste.dll'], ['celeste-nx/engine/Mods/000-CelesteNX.zip'], make_mod)

    icon = ROOT / 'local/icon.jpg'
    b.stage('sd', [a.game / 'Celeste.exe', FMOD, icon if icon.exists() else '', program.with_suffix('.dll'), engine],
            ['sd/switch/celeste-nx/celeste-nx.nro', 'sd/switch/celeste-nx/Celeste.dll', 'sd/switch/celeste-nx/system/orig/Celeste.exe', 'sd/switch/celeste-nx/system/000-CelesteNX.zip', 'sd/switch/celeste-nx-manager/celeste-nx-manager.nro'],
            lambda: run([program, 'build', '--game', a.game, '--output', out / 'sd', *(['--icon', icon] if icon.exists() else [])]))

    def make_package():
        folder, image = out / 'package', out / 'CelesteNX-x86_64.AppImage'
        if folder.exists(): shutil.rmtree(folder)
        shutil.copytree(app, folder, copy_function=os.link)
        (folder / 'AppRun').symlink_to('celeste-nx')
        shutil.copy2(ROOT / 'app/Assets/icon.png', folder / 'celeste-nx.png')
        shutil.copy2(ROOT / 'THIRD_PARTY.md', folder / 'THIRD_PARTY.md')
        (folder / 'celeste-nx.desktop').write_text('[Desktop Entry]\nType=Application\nName=Celeste NX\nExec=celeste-nx\nIcon=celeste-nx\nCategories=Utility;\n')
        run(['mksquashfs', folder, out / 'package.squashfs', '-noappend', '-root-owned', '-comp', 'zstd', '-quiet', '-no-progress', '-mkfs-time', '0', '-all-time', '0'])
        # Under another name first: this application may be open right now.
        new = image.with_suffix('.new')
        with new.open('wb') as file:
            for part in (download(lock['appimage_runtime'], src / 'downloads/appimage-runtime'), out / 'package.squashfs'):
                with part.open('rb') as source: shutil.copyfileobj(source, file)
        new.chmod(0o755); new.replace(image)
        (out / 'package.squashfs').unlink(); shutil.rmtree(folder)
    b.stage('package', [app, ROOT / 'THIRD_PARTY.md', json.dumps(lock['appimage_runtime'])], ['CelesteNX-x86_64.AppImage'], make_package)


if __name__ == '__main__':
    main()
