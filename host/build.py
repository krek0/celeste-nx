#!/usr/bin/env python3
"""Link celeste-pc.nro: the runtime, the graphics and sound libraries, and the C files of this folder.

It holds no file of the game and no FMOD library: only the FMOD headers are read here. The name and the icon
shown by the console are put at the end of the file by the application (app/), from the player's own game."""
import argparse, hashlib, json, os, shutil, subprocess, sys
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
import dnfile
HERE = Path(__file__).resolve().parent
ROOT = HERE.parent
sys.path.insert(0, str(ROOT / 'eng'))
from support import digest

# Memory, in MiB: what .NET may use, how much of it is for the objects of the game, and what the graphics driver sends at once.
MANAGED_POOL, GC_REGION, NV_TRANSFER = 1536, 1280, 32
# One of the sound library's own threads runs C# callbacks, which need more than a small stack.
FMOD_STACK = 1572864
RUNTIME_EXPORTS = (
    'coreclr_libnx_get_jit coreclr_libnx_jit_get_compile_callback coreclr_libnx_jit_set_compile_callback '
    'coreclr_libnx_memory_granularity coreclr_libnx_memory_allocate coreclr_libnx_memory_free '
    'coreclr_libnx_memory_readable coreclr_libnx_memory_patch monomod_libnx_exception_helper '
    'AllocException FreeException GetExceptionMessage GetJitHost JitCompileMethod '
    'JitGetProcessorFeatures JitProcessShutdownWork JitSetOs'
).split()
WRAPPED = ['malloc', 'calloc', 'realloc', 'free', 'memalign', 'aligned_alloc', 'malloc_usable_size',  # memory.c
           'fsdevPread',                                 # bootcache.c
           'nouveau_bo_new', 'nouveau_bo_ref',           # gpumemory.c
           'sin', 'cos', 'fmod', 'fmodf']                # fastmath.c
# gpumemory.c knows the inside of this exact library.
DRM = '2ee6a72d62c9ef28510572c897afd55f71f505309b58adeb2a94fd67176195e6'

p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
for name in ('runtime', 'fmod', 'fna', 'fna3d', 'sdl', 'mesa', 'lua', 'monomod', 'libraries', 'output'):
    p.add_argument('--' + name, type=Path, required=True)
p.add_argument('--jobs', type=int, default=2)
p.add_argument('--nxlink-stdio', action='store_true', help='Tests only: send what the program prints to nxlink instead of the SD card')
a = p.parse_args()
for key, value in vars(a).items():
    if isinstance(value, Path): setattr(a, key, value.resolve())
if a.output.exists(): shutil.rmtree(a.output)
a.output.mkdir(parents=True)
dkp = Path(os.environ['DEVKITPRO'])
port = dkp / 'portlibs/switch'
java = Path(os.environ['JAVA_HOME'])   # jni.h, for the Android library
cc = 'aarch64-none-elf-gcc'
if digest(port / 'lib/libdrm_nouveau.a') != DRM: raise SystemExit('Different libdrm_nouveau: check host/gpumemory.c')

# What shaders.c keeps is thrown away with another driver.
driver = hashlib.sha256((digest(a.mesa / 'libEGL.a') + digest(HERE / 'shaders.c')).encode()).hexdigest()

# Those that a computer trusts, for tls.c: the list of Mozilla, as the system of the builder has it.
certificates = a.output / 'certificates.S'
certificates.write_text('.section .rodata\n.global celeste_certificates, celeste_certificates_size\n.balign 8\nceleste_certificates_size: .quad 2f - 1f\n'
                        'celeste_certificates:\n1: .incbin "/etc/ssl/certs/ca-certificates.crt"\n.byte 0\n2:\n')

archives = [a.fna3d / 'libFNA3D.a', a.fna3d / 'libmojoshader.a', a.sdl / 'libSDL2.a', a.mesa / 'libEGL.a',
            port / 'lib/libglapi.a', port / 'lib/libdrm_nouveau.a', *(port / 'lib' / f'libmbed{n}.a' for n in ('tls', 'x509', 'crypto')), a.lua / 'liblua54.a',
            Path(subprocess.check_output([cc, '-print-file-name=libpthread.a'], text=True).strip()).resolve()]
arm = ['-march=armv8-a+crc+crypto', '-mtune=cortex-a57', '-mtp=soft', '-fPIE', '-D__SWITCH__', '-D_GNU_SOURCE']
flags = ['-O2', '-g', '-fexceptions', '-fno-omit-frame-pointer', *arm, '-DFMOD_PROBE_RELEASE', f'-DFMOD_ADAPTER_MIN_STACK={FMOD_STACK}',
         '-Werror=incompatible-pointer-types', '-Werror=implicit-function-declaration', '-DCELESTE_FMOD_LIBRARY_DIR="sdmc:/switch/celeste-nx/system/lib"',
         *(f'-I{folder}' for folder in (HERE, ROOT / 'native/fmod', a.fmod, a.fmod / 'sdk/inc', dkp / 'libnx/include', port / 'include',
                                        java / 'include', java / 'include/linux', a.runtime / 'src/coreclr/hosts/inc', a.runtime / 'src/native/libs/Common')),
         f'-DCELESTE_DRIVER="{driver}"', f'-DCELESTE_MANAGED_POOL_MIB={MANAGED_POOL}', f'-DCELESTE_GC_REGION_MIB={GC_REGION}', f'-DCELESTE_NV_TRANSFER_MIB={NV_TRANSFER}']
if a.nxlink_stdio: flags.append('-DCELESTE_NXLINK_STDIO')
arm64 = a.monomod / 'src/MonoMod.Core/Platforms/Architectures/arm64'
sources = [*sorted(HERE.glob('*.c')), certificates, *(ROOT / 'native/fmod' / f'{n}.c' for n in ('android', 'jni', 'runtime', 'output')), a.fmod / 'so_util.c',
           a.runtime / 'src/native/libs/Common/nxvm.c', a.monomod / 'native/libnx/exception-helper.c', arm64 / 'exhelper_linux_macos_arm64.S']

# Theorafile with the libraries it brings, and FAudio, as in their own build files. video.c includes theorafile.c.
video, sound = a.libraries / 'Theorafile', a.libraries / 'FAudio'
theora = video / 'lib/theora'
videos = [HERE / 'video.c', *(video / 'lib/ogg' / f'{n}.c' for n in ('bitwise', 'framing')),
          *(video / 'lib/vorbis' / f'{n}.c' for n in 'analysis bitrate block codebook envelope floor0 floor1 vinfo lookup lpc lsp mapping0 mdct psy registry res0 sharedbook smallft synthesis window'.split()),
          *(theora / f'{n}.c' for n in 'apiwrapper bitpack decapiwrapper decinfo decode dequant fragment huffdec idct tinfo internal quant state'.split()),
          *(theora / 'arm-intrinsics' / f'{n}.c' for n in ('armcpu', 'armfrag', 'armidct', 'armloop', 'armstate'))]
video_flags = ['-O3', '-g', *arm, '-w', '-DOC_ARM_ASM', '-DOC_ARM_ASM_EDSP', '-DOC_ARM_ASM_MEDIA', '-DOC_ARM_ASM_NEON',
               *(f'-I{folder}' for folder in (video, video / 'lib', video / 'lib/ogg', video / 'lib/vorbis', theora, dkp / 'libnx/include'))]
sounds = [f for f in sorted((sound / 'src').glob('*.c')) if f.name != 'FAudio_platform_win32.c']
sound_flags = ['-O3', '-g', *arm, '-w', '-DFAUDIO_DISABLE_DEBUGCONFIGURATION',
               *(f'-I{folder}' for folder in (sound / 'include', sound / 'src', a.sdl / 'include-config-relwithdebinfo/SDL2', a.sdl / 'include/SDL2'))]
jitif = a.runtime / 'src/coreclr/tools/aot/jitinterface'
jitif_sources = [jitif / f'{n}.cpp' for n in ('corinfoexception', 'jithost', 'jitinterface', 'jitwrapper')]
jitif_flags = ['-std=c++17', '-O2', '-g', '-fexceptions', '-fno-omit-frame-pointer', *arm,
               '-DTARGET_ARM64', '-DHOST_ARM64', '-DHOST_64BIT', '-DHOST_UNIX', '-DCROSS_COMPILE', '-DPAL_STDCPP_COMPAT',
               *(f'-I{folder}' for folder in (jitif, a.runtime / 'src/coreclr/inc', a.runtime / 'src/coreclr/pal/inc',
                                              a.runtime / 'src/coreclr/pal/inc/rt', a.runtime / 'src/native/minipal',
                                              a.runtime / 'src/native', dkp / 'libnx/include'))]


def compile(job):
    kind, source, options = job
    obj = a.output / f'{kind}{source.name}.o'
    compiler = 'aarch64-none-elf-g++' if source.suffix == '.cpp' else cc
    subprocess.run([compiler, *options, '-c', source, '-o', obj], check=True)
    return obj


with ThreadPoolExecutor(a.jobs) as pool:
    objects = list(pool.map(compile, [('', f, flags) for f in sources if f not in videos] + [('video-', f, video_flags) for f in videos] + [('sound-', f, sound_flags) for f in sounds] + [('jitif-', f, jitif_flags) for f in jitif_sources]))

# C# asks for these functions by name: they must stay in the program. The list also serves tests/natives.
wanted, provided = {}, set()
pe = dnfile.dnPE(str(a.fna))
for row in pe.net.mdtables.ImplMap.rows: wanted.setdefault(str(row.ImportScope.row.Name).removeprefix('lib'), set()).add(str(row.ImportName))
pe.close()
wanted['theorafile'] |= {'tf_gettheorasize', 'tf_granpos_dec', 'tf_readvideo2', 'tf_readaudio2'}
for file in (*archives[:3], *objects):
    for line in subprocess.check_output(['aarch64-none-elf-nm', '-g', '--defined-only', file], text=True).splitlines():
        if len(line.split()) == 3: provided.add(line.split()[-1])
names = {library: sorted(wanted[library] & provided) for library in ('SDL2', 'FNA3D', 'FAudio', 'theorafile')} | {'lua54': json.loads((a.lua / 'exports.json').read_text())}
(a.output / 'natives.json').write_text(json.dumps(names))
exports = sum(names.values(), []) + RUNTIME_EXPORTS
command = [sys.executable, a.runtime / 'src/coreclr/pal/tests/libnx/host/build.py', '--native-only', '--probe', 'bcl', '--output', a.output / 'link',
           '--application-entry', 'Celeste.dll', '--watchdog-seconds', '0', '--managed-directory', '/switch/celeste-nx', '--log-prefix', '/switch/celeste-nx/system/host']
for obj in objects: command += ['--native-object', obj]
for symbol in WRAPPED: command += ['--wrap-symbol', symbol]
for archive in archives: command += ['--native-library', archive]
for symbol in exports: command += ['--export-symbol', symbol]
subprocess.run(list(map(str, command)), check=True)
shutil.copy2(a.output / 'link/coreclr-host-probe.elf', a.output / 'celeste-nx.elf')   # for the profiles
subprocess.run([dkp / 'tools/bin/nacptool', '--create', 'Celeste NX', 'Maddy Makes Games', '1.4.0.0', a.output / 'celeste-nx.nacp'], check=True)
subprocess.run([dkp / 'tools/bin/elf2nro', a.output / 'celeste-nx.elf', a.output / 'celeste-nx.nro'], check=True)
print(a.output / 'celeste-nx.nro', (a.output / 'celeste-nx.nro').stat().st_size)
