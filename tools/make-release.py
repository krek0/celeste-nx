#!/usr/bin/env python3
"""Package release assets for Celeste NX (zero game/Nintendo files; unmodified FMOD runtime .so
libraries are bundled in the desktop installers with written permission from Firelight Technologies):
- celeste-nx-switch-update.zip  (OTA archive consumed by Celeste NX Manager)
- CelesteNX-win-x64.exe         (Standalone single-file Windows GUI installer)
- CelesteNX-x86_64.AppImage     (copied if already built by build.py package)
"""
import argparse, os, shutil, subprocess, zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent


def add_dir(z: zipfile.ZipFile, src: Path, prefix: str = '', skip_names=()):
    for f in sorted(src.rglob('*')):
        if f.is_file() and not (set(skip_names) & set(f.relative_to(src).parts)):
            arc = f'{prefix}/{f.relative_to(src).as_posix()}' if prefix else f.relative_to(src).as_posix()
            z.write(f, arc)


def make_switch_ota(eng: Path, out_zip: Path, version: str):
    out_zip.parent.mkdir(parents=True, exist_ok=True)
    with zipfile.ZipFile(out_zip, 'w', zipfile.ZIP_DEFLATED, compresslevel=6) as z:
        z.write(eng / 'celeste-nx.nro', 'celeste-nx.nro')
        if (eng / 'celeste-nx-manager.nro').is_file():
            z.write(eng / 'celeste-nx-manager.nro', 'celeste-nx-manager.nro')
        if (eng / 'Mods/000-CelesteNX.zip').is_file():
            z.write(eng / 'Mods/000-CelesteNX.zip', 'system/000-CelesteNX.zip')
        if (eng / 'everest-version.txt').is_file():
            z.write(eng / 'everest-version.txt', 'system/everest-version.txt')
        z.writestr('system/version.txt', version.strip() + '\n')
        add_dir(z, eng / 'managed', 'system')
        fna_aot = ROOT / 'artifacts/build/sd/switch/celeste-nx/system/FNA.dll'
        fna_il = eng / 'installer/everest-lib/FNA.dll'
        if fna_aot.is_file():
            z.write(fna_aot, 'system/FNA.dll')
        elif fna_il.is_file():
            z.write(fna_il, 'system/FNA.dll')
        if (eng / 'crossgen2').is_dir():
            add_dir(z, eng / 'crossgen2', 'system/crossgen2')
        if (eng / 'installer').is_dir():
            add_dir(z, eng / 'installer', 'system/update-installer')
    print(f'{out_zip} ({out_zip.stat().st_size / (1024 * 1024):.1f} MiB)')


def make_windows_exe(eng: Path, out_exe: Path):
    eng_zip = ROOT / 'artifacts/build/engine-win.zip'
    with zipfile.ZipFile(eng_zip, 'w', zipfile.ZIP_DEFLATED, compresslevel=6) as z:
        add_dir(z, eng, '', skip_names=('compiler',))
        z.write(ROOT / 'THIRD_PARTY.md', 'THIRD_PARTY.md')

    win_dir = ROOT / 'artifacts/build/celeste-nx-win-single'
    if win_dir.exists():
        shutil.rmtree(win_dir)
    cmd = [
        'docker', 'run', '--rm', '--platform', 'linux/amd64',
        '--user', f'{os.getuid()}:{os.getgid()}',
        '-v', f'{ROOT}:/work',
        '-e', 'HOME=/tmp', '-e', 'DOTNET_CLI_HOME=/tmp', '-e', 'DOTNET_NOLOGO=1',
        '-e', 'DOTNET_CLI_TELEMETRY_OPTOUT=1',
        '-e', 'NUGET_PACKAGES=/work/artifacts/cache/nuget',
        '-e', 'NUGET_HTTP_CACHE_PATH=/work/artifacts/cache/nuget-http',
        '--entrypoint', 'dotnet', 'celeste-switch-builder',
        'publish', '/work/app/CelesteNX.App.csproj', '-c', 'Release',
        '-r', 'win-x64', '--self-contained',
        '-p:PublishSingleFile=true',
        '-p:IncludeNativeLibrariesForSelfExtract=true',
        '-p:EnableCompressionInSingleFile=true',
        '-p:DebugType=none',
        '-p:EmbeddedEngineZip=/work/artifacts/build/engine-win.zip',
        '-p:ArtifactsPath=/work/artifacts/build/app-win',
        '-o', '/work/artifacts/build/celeste-nx-win-single',
    ]
    subprocess.run(cmd, check=True)
    out_exe.parent.mkdir(parents=True, exist_ok=True)
    shutil.copy2(win_dir / 'celeste-nx.exe', out_exe)
    eng_zip.unlink(missing_ok=True)
    print(f'{out_exe} ({out_exe.stat().st_size / (1024 * 1024):.1f} MiB)')


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument('--engine', type=Path, default=ROOT / 'artifacts/build/celeste-nx/engine')
    p.add_argument('--output-dir', type=Path, default=ROOT / 'artifacts/build/release')
    p.add_argument('--version', default='v1.0.0')
    p.add_argument('--windows', action='store_true', help='Also build standalone CelesteNX-win-x64.exe')
    a = p.parse_args()

    eng = a.engine.resolve()
    if not (eng / 'celeste-nx.nro').is_file():
        raise SystemExit(f'Missing engine files in {eng}')

    a.output_dir.mkdir(parents=True, exist_ok=True)
    make_switch_ota(eng, a.output_dir / 'celeste-nx-switch-update.zip', a.version)
    if a.windows:
        make_windows_exe(eng, a.output_dir / 'CelesteNX-win-x64.exe')
    appimage = ROOT / 'artifacts/build/CelesteNX-x86_64.AppImage'
    if appimage.is_file():
        dst = a.output_dir / appimage.name
        shutil.copy2(appimage, dst)
        print(f'{dst} ({dst.stat().st_size / (1024 * 1024):.1f} MiB)')


if __name__ == '__main__':
    main()
