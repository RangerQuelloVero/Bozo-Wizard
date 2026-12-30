"""
Prepares an MKW100 checkout to build any installed Riivolution mod of the European Mario Kart Wii. Run by Bozo Wizard
before every build, on a clean checkout, and once more by the build itself ("--convert").

MKW100 has a way of its own for every mod it knows. This is one for all the others. A mod's code gets into the game in one
of three ways:

  * a Pulsar pack has a Binaries/Code.pul, which MKW100 can read as it is;
  * a small loader, put in place by Riivolution, reads the code from a file to 0x808DD400 and runs it once to patch the
    game (Hide and Seek, Formula Kart Wii). MKW100's converter for Formula Kart Wii does the same, on this PC;
  * there is none: only files and values that Riivolution writes to memory. These become the patches of an empty module.

Anything else is refused with the reason, rather than making a game that lacks a part of the mod.

The mod is expected in PACK/mod. What was chosen of its options is written to PACK/mod/bozo.xml, the only Riivolution file
the game gets to see.
"""

import argparse
import hashlib
import json
import re
import shutil
import struct
import sys
import xml.etree.ElementTree as ET
from pathlib import Path

PROFILE = 'bozo-mod'
PAYLOAD_BASE = 0x808DD400
PAYLOAD_LIMIT = 0x809BD6E0  # where the game keeps its own data again
INIT_START = 0x80004000     # no code of the game: Riivolution loaders and their settings
INIT_END = 0x80005F34
SPARE = 0x2000              # room behind the mod's code for what the converter adds
OWN_XML = 'bozo.xml'
STAGED = 'PulsarPacks/completed/BozoMod/mod/Binaries'
CONVERTER = 'scripts/mkw100/bozo_to_kamek.py'
SCRIPT = 'scripts/mkw100/bozo_prepare.py'


class PrepareError(Exception):
    pass


def edit(path, pattern, replacement, count=1):
    """Replaces a regex, making sure it matches exactly as many times as expected"""
    data = path.read_bytes().decode('utf-8')
    crlf = '\r\n' in data
    text, found = re.subn(pattern, lambda m: replacement, data.replace('\r\n', '\n'), flags=re.M | re.S)
    if found != count:
        raise PrepareError(f'{path}: expected {count} match(es), found {found}. '
                           'This MKW100 version is not supported')
    path.write_bytes((text.replace('\n', '\r\n') if crlf else text).encode('utf-8'))


###############
# Riivolution #
###############

def number(text, what):
    try:
        return int(text, 16 if text.lower().startswith('0x') else 10)
    except ValueError:
        raise PrepareError(f'{what} is not a number: {text}')


class Mod:
    """The chosen patches of a mod, with every path starting at the mod's folder"""

    def __init__(self, folder, xml_path, choices):
        self.folder = folder
        self.files = []     # (tag, attributes) for the game, in the order Riivolution applies them
        self.memory = []    # (address, bytes, original or None, comes from a file)
        root = ET.parse(xml_path).getroot()
        patches = {}
        for patch in root.findall('patch'):
            patches.setdefault(patch.get('id', '').lower(), []).append(patch)

        for section in root.findall('options/section'):
            for option in section.findall('option'):
                key = (section.get('name', '').strip(), option.get('name', '').strip())
                chosen = choices.get(key, 0)
                listed = option.findall('choice')
                if not 1 <= chosen <= len(listed):
                    continue
                choice = listed[chosen - 1]
                for reference in choice.findall('patch'):
                    names = {'$__gameid': 'RMC', '$__region': 'P', '$__maker': '01'}
                    for param in option.findall('param') + choice.findall('param') + reference.findall('param'):
                        names['$' + param.get('name', '')] = param.get('value', '')
                    for patch in patches.get(reference.get('id', '').lower(), []):
                        self.add(patch, root.get('root', ''), names)

    def add(self, patch, base, names):
        def text(node, name, default=''):
            return re.sub(r'\{(\$[^}]*)\}', lambda m: names.get(m[1], m[0]), node.get(name, default))

        def external(node, name):
            path = text(node, name).replace('\\', '/')
            for parent in (text(patch, 'root'), base):
                if parent and not path.startswith('/'):
                    path = parent.replace('\\', '/').rstrip('/') + '/' + path
            parts = [part for part in path.split('/') if part not in ('', '.')]
            if '..' in parts or any(':' in part for part in parts):
                raise PrepareError(f'The mod refers to a file outside of its folder: {path}')
            return '/'.join(parts)

        for node in patch:
            if node.tag in ('file', 'folder'):
                attributes = {name: text(node, name) for name in node.attrib}
                attributes['external'] = '/mod/' + external(node, 'external')
                self.files.append((node.tag, attributes, external(node, 'external')))
            elif node.tag == 'memory':
                if any(node.get(kind, '').lower() in ('true', 'yes', '1') for kind in ('search', 'ocarina')):
                    raise PrepareError('The mod looks for the places to patch while the game runs, '
                                       'which WiiCompiled cannot do')
                address = number(text(node, 'offset', '0'), 'A memory offset') | 0x80000000
                from_file = node.get('valuefile') is not None
                if from_file:
                    path = self.folder / external(node, 'valuefile')
                    if not path.is_file():
                        raise PrepareError(f'The mod lacks a file: {external(node, "valuefile")}')
                    value = path.read_bytes()
                else:
                    value = self.hex(text(node, 'value'))
                original = self.hex(text(node, 'original')) if node.get('original') else None
                self.memory.append((address, value, original, from_file))

    @staticmethod
    def hex(value):
        value = value[2:] if value.lower().startswith('0x') else value
        try:
            return bytes.fromhex(value)
        except ValueError:
            raise PrepareError(f'The mod writes something that is not a number: {value}')

    def write_xml(self):
        root = ET.Element('wiidisc', version='1')
        ET.SubElement(root, 'id', game='RMC')
        section = ET.SubElement(ET.SubElement(root, 'options'), 'section', name='Mod')
        choice = ET.SubElement(ET.SubElement(section, 'option', name='Mod', default='1'), 'choice', name='On')
        # The game applies the files of a patch before its folders, so every one is a patch of its own.
        for index, (tag, attributes, _) in enumerate(self.files):
            ET.SubElement(choice, 'patch', id=f'p{index}')
            ET.SubElement(ET.SubElement(root, 'patch', id=f'p{index}'), tag, attributes)
        if not self.files:
            ET.SubElement(choice, 'patch', id='none')
            ET.SubElement(root, 'patch', id='none')
        ET.ElementTree(root).write(self.folder / OWN_XML, encoding='utf-8', xml_declaration=True)

    def on_disc(self, disc):
        """The mod's own file the game would find at a path on the disc"""
        disc = disc.strip('/').lower()
        for tag, attributes, source in reversed(self.files):
            place = attributes.get('disc', '').strip('/').lower()
            if tag == 'file' and place == disc:
                found = self.folder / source
            elif tag == 'folder' and attributes.get('disc') and (not place or disc.startswith(place + '/')):
                found = self.folder / source / disc[len(place):].strip('/')
            else:
                continue
            if found.is_file():
                return found
        return None

    def pulsar_code(self):
        found = sorted(path for path in self.folder.rglob('*') if path.name.lower() == 'code.pul')
        used = {source.split('/')[0].lower() for _, _, source in self.files}
        found = [path for path in found if path.relative_to(self.folder).parts[0].lower() in used] or found
        if len(found) > 1:
            raise PrepareError('The mod has more than one Code.pul: '
                               + ', '.join(path.relative_to(self.folder).as_posix() for path in found))
        return found[0] if found else None

    def payload(self):
        """The code a loader reads to PAYLOAD_BASE, and the address range of that loader. Nothing for a mod without one."""
        for address, value, _, from_file in self.memory:
            if not from_file or not INIT_START <= address < INIT_END:
                continue
            for name in re.findall(rb'/[\x21-\x7e]{2,80}\.bin', value):
                name = name.decode('ascii')
                # Loaders put the letter of the region where the X is.
                for path in (re.sub(r'X(\.bin)$', r'P\1', name), name):
                    file = self.on_disc(path)
                    if file is None:
                        continue
                    data = file.read_bytes()
                    if len(data) >= 8 and PAYLOAD_BASE < struct.unpack_from('>I', data)[0] < PAYLOAD_BASE + len(data):
                        return data, (address, address + len(value))
            raise PrepareError('The mod loads its code in a way WiiCompiled does not know')
        return None, None


##############
# Conversion #
##############

def dol_sections(dol):
    for index in range(18):
        offset, address, size = (struct.unpack_from('>I', dol, base + 4 * index)[0] for base in (0, 0x48, 0x90))
        if size:
            yield address, dol[offset:offset + size]


def rel_sections(rel, load):
    count, table = struct.unpack_from('>II', rel, 0xC)
    for index in range(count):
        offset, size = struct.unpack_from('>II', rel, table + 8 * index)
        offset &= ~1
        if offset and size:
            yield load + offset, rel[offset:offset + size]


def fill_memory(memory, mod, loader, dol, rel):
    """Called by the converter: the game as the mod finds it, then what Riivolution writes"""
    images = [*dol_sections(dol), *rel_sections(rel, 0x805102E0)]
    for address, data in images:
        memory.add_image(address, data)

    for address, value, original, from_file in mod.memory:
        if original is not None and any(memory.read8(address + i) != byte for i, byte in enumerate(original)):
            continue
        if loader and address == loader[0] and from_file:
            put = memory.overlay.__setitem__  # to be read, but no part of the finished game
        elif loader and len(value) == 4 and jumps_into(address, value, loader):
            continue  # what starts the loader
        elif INIT_START <= address < INIT_END:
            put = memory.overlay.__setitem__  # settings, which the game itself puts there
        elif (from_file or len(value) > 8) and not any(start <= address < start + len(data) for start, data in images):
            # Most likely code, in a place the game itself has none.
            raise PrepareError(f'The mod puts something at 0x{address:08X}, which WiiCompiled does not know')
        else:
            put = memory.write8
        for index, byte in enumerate(value):
            put(address + index, byte)


def jumps_into(address, value, target):
    word, = struct.unpack('>I', value)
    if word >> 26 != 18:
        return False
    distance = word & 0x03FFFFFC
    if distance & 0x02000000:
        distance -= 0x04000000
    return target[0] <= (distance if word & 2 else address + distance) & 0xFFFFFFFF < target[1]


def settings(mod, loader):
    """What Riivolution writes for the mod to read later"""
    found = {}
    for address, value, _, _ in mod.memory:
        if INIT_START <= address < INIT_END and not (loader and address == loader[0]):
            found.update({address + index: byte for index, byte in enumerate(value)})
    return found


def write_converter(repo):
    """MKW100's converter for Formula Kart Wii, without what only that mod has"""
    path = repo / CONVERTER
    shutil.copyfile(repo / 'scripts/mkw100/fkw_to_kamek.py', path)
    # Its header holds only where the code begins; the file ends where the code ends.
    edit(path, r'^    entry, end = struct\.unpack.*?        return 1\n',
         '    entry, = struct.unpack(">I", payload[:4])\n'
         f'    used = (len(payload) + 3) & ~3\n    payload = payload.ljust(used + {SPARE:#x}, b"\\0")\n')
    edit(path, r'^    choices = \{\}\n.*?settings\.get\(a, 0\)\n',
         '    settings = {}\n    MOD_MEMORY(mem, args.dol.read_bytes(), args.rel.read_bytes())\n')
    edit(path, r'^    free = \[\[a, a \+ n\][^\n]*\n',
         '    free = [[PAYLOAD_BASE + used, PAYLOAD_BASE + len(payload)]]\n')


def convert(repo, pack, dol, rel, out):
    import importlib.util
    mod = load(pack)
    pulsar = mod.pulsar_code()
    if pulsar:
        out.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(pulsar, out)
        print(f'Pulsar pack: {pulsar.relative_to(mod.folder).as_posix()}')
        return
    payload, loader = mod.payload()
    if payload is None:
        payload = struct.pack('>II', PAYLOAD_BASE + 4, 0x4E800020)  # code that does nothing
        print(f'No code of its own, {len(mod.memory)} value(s) in memory')
    if PAYLOAD_BASE + len(payload) + SPARE > PAYLOAD_LIMIT:
        raise PrepareError('The code of the mod is too large for WiiCompiled')
    source = out.with_name('payload.bin')
    source.parent.mkdir(parents=True, exist_ok=True)
    source.write_bytes(payload)

    spec = importlib.util.spec_from_file_location('bozo_to_kamek', repo / CONVERTER)
    converter = importlib.util.module_from_spec(spec)
    sys.modules[spec.name] = converter
    spec.loader.exec_module(converter)
    converter.MOD_MEMORY = lambda memory, dol, rel: fill_memory(memory, mod, loader, dol, rel)
    sys.argv = ['bozo_to_kamek.py', '--payload', str(source), '--xml', str(mod.folder / OWN_XML), '--dol', str(dol),
                '--rel', str(rel), '--out', str(out),
                '--max-racers', '12']
    try:
        failed = converter.main()
    except RuntimeError as e:
        raise PrepareError(f'The code of the mod could not be converted: {e}')
    if failed:
        raise PrepareError('The code of the mod could not be converted')


############
# Checkout #
############

def load(pack):
    plan = json.loads((pack / 'choices.json').read_text(encoding='utf-8-sig'))
    choices = {(item['section'].strip(), item['option'].strip()): item['choice'] for item in plan['options']}
    xml = pack / 'mod' / plan['xml']
    return Mod(pack / 'mod', xml, choices)


def patch_checkout(repo, name, program, is_pulsar, values):
    base, link = ('0x81800000', '0x803992E0') if is_pulsar else (f'{PAYLOAD_BASE:#x}',) * 2
    project = repo / 'projects/mkwii/recomp.yml'
    text = project.read_text(encoding='utf-8')
    dol_hash = re.search(r'requires_dol_sha256: ([0-9a-f]{64})', text)[1]
    project.write_text(text.rstrip('\n') + f'''
  {PROFILE}:
    enabled: true
    requires_game_id: RMCP01
    requires_dol_sha256: {dol_hash}
    code_pul: {STAGED}/Code.pul
    mod_root: PulsarPacks/completed/BozoMod/mod
    region: P
    module_guest_base: {base}
    module_link_base: {link}
    output: build/mods/bozo_mod_full_cpp
    riivolution:
      xml: {OWN_XML}
      options:
        - section: Mod
          option: Mod
          choice: 1
''', encoding='utf-8', newline='\n')

    # MKW100's way for Formula Kart Wii, for a mod in the folder "mod"
    build = repo / 'Build-MKW100.ps1'
    edit(build, r"^    \$ModPack = Join-Path \$FormulaKart 'fkw';.*?formula_kart_full_cpp'$",
         f"    $ModPack = Join-Path $FormulaKart 'mod'; $ModProfile = '{PROFILE}'; $ModName = '{name}'\n"
         f"    $ModStagedPul = '{STAGED}'; $ModOut = 'build\\mods\\bozo_mod_full_cpp'")
    edit(build, r"^            \$fkwPayload = Join-Path.*?throw 'fkw_to_kamek\.py failed' \}$",
         "            $python = Get-Command python.exe -ErrorAction SilentlyContinue\n"
         "            if (-not $python) { throw 'python.exe is needed on PATH to convert the mod.' }\n"
         "            $converted = @(& $python.Source -I (Join-Path $Repo 'scripts\\mkw100\\bozo_prepare.py') --convert $stagedPul `\n"
         "                --mkw100 $Repo --pack ([IO.Path]::GetFullPath($FormulaKart)) --dol $dol --rel $rel)\n"
         "            $failed = $LASTEXITCODE -ne 0\n"
         "            foreach ($line in $converted) { Record $line }\n"
         "            if ($failed) { throw ([string]($converted | Select-Object -Last 1)) }")

    install = repo / 'Install-MKW100.ps1'
    edit(install, r"^        if \(\$candidate -and \(Test-Path -LiteralPath \(Join-Path \$candidate 'fkw\\fkw\\FormulaKartWiiP\.bin'\)\) -and\n"
                  r"[^\n]*\) \{$",
         f"        if ($candidate -and (Test-Path -LiteralPath (Join-Path $candidate 'mod\\{OWN_XML}'))) {{")
    edit(install, r"^    \$stageFkw = Join-Path \$Repo 'play-fkw'\n.*?riivolution\\fkw\.xml'\)[^\n]*$",
         f"    Install-ModProduct -Name '{name}' -Stage (Join-Path $Repo 'play-mod') -Pack (Join-Path $FormulaKart 'mod') "
         f"-Players 12 -ConfigKey '' -ExeName '{program}'")

    # The game's code does not touch these, so there is nothing to patch: they are written when the mod is loaded.
    lines = ''.join(f' *Memory::GetPointer({address:#x}u, 1) = {value:#x};' for address, value in sorted(values.items()))
    edit(repo / 'runtime/src/hle/formula_kart.cpp', r'^    if \(!ModBuild::IsKnownFormulaKart\(\)\) return;$',
         f'    if (!ModBuild::IsKnownFormulaKart()) {{{lines} return; }}')

    write_converter(repo)
    shutil.copyfile(__file__, repo / SCRIPT)


def use_all_cores(repo):
    """Lets the compiler use the whole CPU: MKW100 stops at 16 jobs, and at 4 for the translated game code"""
    build = repo / 'Build-MKW100.ps1'
    data = build.read_bytes().decode('utf-8')
    line = re.search(r'^( *)\$cmake = Join-Path \$Toolkit [^\r\n]*', data, flags=re.M)
    if not line:
        raise PrepareError('This MKW100 version is not supported')
    edit(build, re.escape(line[0]) + '$',
         f"{line[0]}\n"
         f"{line[1]}$cores = [Environment]::ProcessorCount\n"
         f"{line[1]}# Memory limits the jobs for translated code. With 14 GB or more, at least 8 and at most 12: a job peaked\n"
         f"{line[1]}# at 145 MB when measured, and with little memory free 16 jobs were slower than 12\n"
         f"{line[1]}$system = Get-CimInstance Win32_OperatingSystem\n"
         f"{line[1]}$freeGiB = $system.FreePhysicalMemory / 1MB\n"
         f"{line[1]}$translatedJobs = [Math]::Min($cores, [Math]::Max(4, [Math]::Floor($freeGiB / 0.4)))\n"
         f"{line[1]}if ($system.TotalVisibleMemorySize / 1MB -ge 14) {{\n"
         f"{line[1]}    $translatedJobs = [Math]::Min($cores, [Math]::Min(12, [Math]::Max(8, [Math]::Floor($freeGiB / 0.2))))\n"
         f"{line[1]}}}\n"
         f"{line[1]}Record \"Compile jobs: $cores, translated code: $translatedJobs\"")
    edit(build, r"'-DMKW_TRANSLATED_COMPILE_JOBS=4'", '"-DMKW_TRANSLATED_COMPILE_JOBS=$translatedJobs"')
    edit(build, r"@\('--parallel',\"\$threads\"", "@('--parallel',\"$cores\"")


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument('--mkw100', required=True, type=Path)
    parser.add_argument('--pack', required=True, type=Path, help='folder with mod/ and choices.json')
    parser.add_argument('--name', help='what the window is called')
    parser.add_argument('--program', help='file name of the finished game')
    parser.add_argument('--convert', type=Path, help=argparse.SUPPRESS)
    parser.add_argument('--dol', type=Path, help=argparse.SUPPRESS)
    parser.add_argument('--rel', type=Path, help=argparse.SUPPRESS)
    args = parser.parse_args()
    repo, pack = args.mkw100.resolve(), args.pack.resolve()
    if args.convert:
        convert(repo, pack, args.dol, args.rel, args.convert)
        return
    if args.name is None or not re.fullmatch(r'[\w-]+\.exe', args.program or '', re.A):
        parser.error('--name and --program are required')

    mod = load(pack)
    mod.write_xml()
    pulsar = mod.pulsar_code()
    _, loader = (None, None) if pulsar else mod.payload()
    values = {} if pulsar else settings(mod, loader)
    # The name ends up inside of scripts.
    patch_checkout(repo, re.sub(r"[^\w .+&()-]", '', args.name, flags=re.A).strip() or 'Mod', args.program, bool(pulsar), values)
    use_all_cores(repo)
    print('Pulsar pack' if pulsar else 'Own loader' if loader else 'No code of its own')


if __name__ == '__main__':
    try:
        main()
    except (PrepareError, OSError, ET.ParseError, json.JSONDecodeError) as e:
        # The first is what a failed "--convert" shows, the second what the launcher reads.
        print(e)
        sys.exit(f'Error: {e}')
