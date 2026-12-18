#!/usr/bin/env python3
"""Build Lua 5.4 for the console, for the KeraLua library of Everest."""
import argparse, json, shutil, subprocess
from pathlib import Path
import dnfile
p = argparse.ArgumentParser(description=__doc__)
for name in ('source', 'keralua', 'libnx', 'output'): p.add_argument('--' + name, type=Path, required=True)
a = p.parse_args()
if a.output.exists(): shutil.rmtree(a.output)
a.output.mkdir(parents=True)
flags = ['-O2', '-g', '-fexceptions', '-fno-omit-frame-pointer', '-ffunction-sections', '-fdata-sections', '-march=armv8-a+crc+crypto', '-mtune=cortex-a57',
         '-mtp=soft', '-fPIE', '-D__SWITCH__', f'-I{a.source}/include', f'-I{a.libnx}/include']
objects = []
for source in sorted((a.source / 'src').glob('*.c')):
    # Two command line programs, and a file only for Android.
    if source.name in ('lua.c', 'luac.c', 'android_strpcpy.c'): continue
    obj = a.output / (source.stem + '.o')
    subprocess.run(['aarch64-none-elf-gcc', *flags, '-c', source, '-o', obj], check=True)
    objects.append(obj)
archive = a.output / 'liblua54.a'
subprocess.run(['aarch64-none-elf-ar', 'rcs', archive, *objects], check=True)
symbols = [line.split()[-1] for line in subprocess.check_output(['aarch64-none-elf-nm', '-g', '--defined-only', archive], text=True).splitlines() if len(line.split()) == 3]
exports = sorted({s for s in symbols if s.startswith(('lua_', 'luaL_', 'luaopen_'))})
pe = dnfile.dnPE(str(a.keralua))
missing = {str(row.ImportName) for row in pe.net.mdtables.ImplMap.rows} - set(exports)
pe.close()
if missing: raise SystemExit('KeraLua asks for functions this Lua does not have: ' + ', '.join(sorted(missing)))
(a.output / 'exports.json').write_text(json.dumps(exports) + '\n')
print(archive, len(exports), 'functions')
