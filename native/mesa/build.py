#!/usr/bin/env python3
"""Build Mesa, the graphics driver, as one static library."""
import argparse, os, shutil, subprocess
from pathlib import Path
p = argparse.ArgumentParser(description=__doc__)
for name in ('source', 'libnx', 'output'): p.add_argument('--' + name, type=Path, required=True)
p.add_argument('--jobs', type=int, default=2)
a = p.parse_args()
dkp = Path(os.environ['DEVKITPRO'])
a.output.mkdir(parents=True, exist_ok=True)
cross = subprocess.check_output([dkp / 'meson-toolchain.sh', 'switch'], text=True).replace(str(dkp / 'libnx'), str(a.libnx))
(a.output / 'cross.ini').write_text(cross)
work = a.output / 'build'
if not (work / 'build.ninja').exists():
    if work.exists(): shutil.rmtree(work)
    subprocess.run(['meson', 'setup', '--buildtype=plain', f'--cross-file={a.output}/cross.ini', '--default-library=static',
                    f'--prefix={a.output}/install', '--libdir=lib', work, a.source, '-Db_ndebug=true'], check=True)
subprocess.run(['ninja', '-C', work, '-j', str(a.jobs), 'src/egl/libEGL.a'], check=True)
shutil.copy2(work / 'src/egl/libEGL.a', a.output / 'libEGL.a')
