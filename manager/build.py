#!/usr/bin/env python3
"""Build Celeste NX Manager (standalone Switch homebrew .nro)."""
import argparse, os, subprocess, sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent

p = argparse.ArgumentParser()
p.add_argument('--output', type=Path, default=ROOT / 'artifacts/build/manager')
p.add_argument('--raw', action='store_true', help='Build raw .nro without embedded icon/nacp (for engine packaging)')
ARGS = p.parse_args()
OUT = ARGS.output.resolve()

def make_manager_icon(src: Path, dst: Path) -> bool:
    if not src.exists():
        return False
    try:
        from PIL import Image, ImageDraw, ImageFont
    except ImportError:
        return False
    img = Image.open(src).convert('RGBA').resize((256, 256), Image.Resampling.LANCZOS)
    draw = ImageDraw.Draw(img)
    font = None
    for cand in [
        '/usr/share/fonts/TTF/Roboto-Bold.ttf',
        '/usr/share/fonts/liberation/LiberationSans-Bold.ttf',
        '/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf',
    ]:
        if Path(cand).exists():
            font = ImageFont.truetype(cand, 36)
            break
    if font is None:
        font = ImageFont.load_default()
    label = 'MANAGER'
    bbox = draw.textbbox((0, 0), label, font=font, stroke_width=4)
    tw = bbox[2] - bbox[0]
    tx = (256 - tw) // 2 - bbox[0]
    ty = 166
    draw.text((tx, ty), label, font=font, fill=(235, 38, 52, 255), stroke_width=4, stroke_fill=(20, 10, 28, 255))
    dst.parent.mkdir(parents=True, exist_ok=True)
    img.convert('RGB').save(dst, 'JPEG', quality=92)
    return True

if not Path('/opt/devkitpro').exists():
    if not ARGS.raw:
        make_manager_icon(ROOT / 'local/icon.jpg', OUT / 'icon.jpg')
    cmd = ['docker', 'run', '--rm', '--init', '--platform', 'linux/amd64',
           '--user', f'{os.getuid()}:{os.getgid()}',
           '-v', f'{ROOT}:/work', '--entrypoint', 'python3',
           'celeste-switch-builder', '-B', '/work/manager/build.py',
           '--output', str(Path('/work') / OUT.relative_to(ROOT)),
           *(['--raw'] if ARGS.raw else [])]
    raise SystemExit(subprocess.run(cmd).returncode)

OUT.mkdir(parents=True, exist_ok=True)
dkp = Path(os.environ['DEVKITPRO'])
port = dkp / 'portlibs/switch'
cc = 'aarch64-none-elf-gcc'

certs = OUT / 'certificates.S'
certs.write_text(
    '.section .rodata\n.global manager_certificates, manager_certificates_size\n.balign 8\n'
    'manager_certificates_size: .quad 2f - 1f\n'
    'manager_certificates:\n1: .incbin "/etc/ssl/certs/ca-certificates.crt"\n.byte 0\n2:\n'
)

cflags = [
    '-O2', '-Wall', '-Wextra', '-Wno-format-truncation', '-march=armv8-a+crc+crypto', '-mtune=cortex-a57', '-mtp=soft', '-fPIE',
    '-D__SWITCH__', '-D_GNU_SOURCE',
    f'-I{HERE}', f'-I{dkp}/libnx/include', f'-I{port}/include', f'-I{port}/include/SDL2',
]
objs = []
for src in [*sorted(HERE.glob('*.c')), certs]:
    obj = OUT / (src.name + '.o')
    subprocess.run([cc, *cflags, '-c', str(src), '-o', str(obj)], check=True)
    objs.append(obj)

elf = OUT / 'celeste-nx-manager.elf'
ldflags = [
    '-specs=' + str(dkp / 'libnx/switch.specs'),
    '-march=armv8-a+crc+crypto', '-mtune=cortex-a57', '-mtp=soft', '-fPIE',
    f'-L{port}/lib', f'-L{dkp}/libnx/lib',
]
libs = [
    '-lSDL2_image', '-ljpeg', '-lwebp',
    '-lSDL2_ttf', '-lfreetype', '-lharfbuzz', '-lpng16', '-lbz2',
    '-lSDL2', '-lEGL', '-lGLESv2', '-lglapi', '-ldrm_nouveau',
    '-lcurl', '-lmbedtls', '-lmbedx509', '-lmbedcrypto',
    '-ljansson', '-lminizip', '-lz', '-lnx', '-lm', '-lpthread',
]
subprocess.run(['aarch64-none-elf-g++', *ldflags, *map(str, objs), '-o', str(elf), *libs], check=True)

nacp = OUT / 'celeste-nx-manager.nacp'
subprocess.run([str(dkp / 'tools/bin/nacptool'), '--create', 'Celeste NX Manager', 'Celeste NX', '1.0.0', str(nacp)], check=True)

nro = OUT / 'celeste-nx-manager.nro'
if ARGS.raw:
    subprocess.run([str(dkp / 'tools/bin/elf2nro'), str(elf), str(nro)], check=True)
else:
    icon = OUT / 'icon.jpg' if (OUT / 'icon.jpg').exists() else (ROOT / 'local/icon.jpg')
    elf2nro = [str(dkp / 'tools/bin/elf2nro'), str(elf), str(nro), f'--nacp={nacp}']
    if icon.exists():
        elf2nro.append(f'--icon={icon}')
    subprocess.run(elf2nro, check=True)
print(nro, nro.stat().st_size)
