"""
Prepares an MKW100 checkout to build the Formula Kart Wii of an installed mod. Run by Bozo Wizard before every build,
on a clean checkout.

MKW100 only knows the official Formula Kart Wii: it holds addresses inside of its code and recognizes it by its hash.
The official version needs nothing. For any other one, the addresses are looked up and the hash is registered during the
build, as it also depends on the game's own files.

From build/PC/prepare_mkw100.py of Formula Kart Wii.
"""

import argparse
import hashlib
import re
import shutil
import struct
import sys
from pathlib import Path

# The version MKW100 was made for
OFFICIAL_SHA1 = 'ea5f4b57966ff7366487047ce78edd4def4853d7'

# MAX_PLAYERS in src/include/players.h of Formula Kart Wii 2.0: its item code has no room for more
MAX_PLAYERS = 24

PAYLOAD_BASE = 0x808DD400
PLAYER_SIZE = 0xF0
REGISTER_SCRIPT = 'scripts/mkw100/fkw_register.py'

# lbz r11, 0x6C(r3); rlwinm r11, r11, 2, 22, 29 (AirFIBs reading the driver of the FIB's owner)
AIR_FIBS = struct.pack('>II', 0x8963006C, 0x556B15BA)


class PrepareError(Exception):
    pass


################
# Text patches #
################

def edit(path, pattern, replacement, count=1):
    """Replaces a regex, making sure it matches exactly as many times as expected"""
    data = path.read_bytes().decode('utf-8')
    crlf = '\r\n' in data
    text, found = re.subn(pattern, lambda m: m.expand(replacement) if isinstance(replacement, str) else replacement(m),
                          data.replace('\r\n', '\n'), flags=re.M)
    if found != count:
        raise PrepareError(f'{path}: expected {count} match(es), found {found}. '
                           'This MKW100 version is not supported')
    path.write_bytes((text.replace('\n', '\r\n') if crlf else text).encode('utf-8'))


def find_sites(payload):
    slots = []
    for i in range(0, len(payload) - 3, 4):
        word, = struct.unpack_from('>I', payload, i)
        if word >> 26 == 7 and word & 0xFFFF == PLAYER_SIZE:
            slots.append(PAYLOAD_BASE + i)
    if not slots:
        raise PrepareError('No player accesses found in the payload')

    if payload.count(AIR_FIBS) != 1:
        raise PrepareError('AirFIBs not found in the payload')
    return slots, PAYLOAD_BASE + payload.index(AIR_FIBS) + 4


def add_event_options(repo):
    """Adds the random events to the options shown by MKW100 (F10)"""
    config = repo / 'runtime/include/runtime_config.h'
    options = repo / 'runtime/src/hle/formula_kart.cpp'
    if 'formulaKartRaceEvents' in config.read_text(encoding='utf-8'):
        return

    edit(config, r'^( *std::optional<std::string> formulaKartRaceMusic;.*)$',
         r'\1' '\n'
         r'    std::optional<std::string> formulaKartRaceEvents;    // "off", "1", "2", "3"' '\n'
         r'    std::optional<bool> formulaKartFogEvent;' '\n'
         r'    std::optional<std::string> formulaKartEventLaps;')
    edit(config, r'^( *config\.formulaKartRaceMusic = .*)$',
         r'\1' '\n'
         r'    config.formulaKartRaceEvents = FindConfigValue<std::string>(document, "formula_kart", "race_events");' '\n'
         r'    config.formulaKartFogEvent = FindConfigValue<bool>(document, "formula_kart", "fog_event");' '\n'
         r'    config.formulaKartEventLaps = FindConfigValue<std::string>(document, "formula_kart", "event_laps");')

    edit(options, r'^(constexpr uint32_t kDriftKarts = .*)$',
         r'\1' '\n' 'constexpr uint32_t kRaceEvents = 0x80004033;\nconstexpr uint32_t kFogEvent = 0x80004034;\nconstexpr uint32_t kEventLaps = 0x80004035;')
    edit(options, r'^(struct Choice .*)$',
         r'\1' '\n' r'constexpr Choice kRaceEventChoices[] = {{"off", "Off", 0}, {"1", "1", 1}, {"2", "2", 2}, {"3", "3", 3}};' '\n'
         r'constexpr Choice kEventLapsChoices[] = {{"1", "1 lap", 1}, {"2", "2 laps", 2}, {"3", "3 laps", 3}};')
    edit(options, r'^(std::atomic<int> g_driftKarts.*)$',
         r'\1' '\n' 'std::atomic<int> g_raceEvents{1};\nstd::atomic<bool> g_fogEvent{true};\nstd::atomic<int> g_eventLaps{1};')
    edit(options, r'^( *Poke\(kDriftKarts,.*)$',
         r'\1' '\n'
         '    Poke(kRaceEvents, kRaceEventChoices[g_raceEvents.load()].value);\n'
         '    Poke(kFogEvent, g_fogEvent.load() ? 1 : 0);\n'
         '    Poke(kEventLaps, kEventLapsChoices[g_eventLaps.load()].value);')
    edit(options, r'^( *g_driftKarts = ChoiceIndex.*)$',
         r'\1' '\n'
         '    g_raceEvents = ChoiceIndex(kRaceEventChoices, c.formulaKartRaceEvents, 1);\n'
         '    g_fogEvent = c.formulaKartFogEvent.value_or(true);\n'
         '    g_eventLaps = ChoiceIndex(kEventLapsChoices, c.formulaKartEventLaps, 1);')
    edit(options, r'^( *Combo\("Kart drift".*)$',
         r'\1' '\n'
         '    Combo("Random events per race (from the next race)", kRaceEventChoices, g_raceEvents, "race_events");\n'
         '    Combo("Random event length (from the next race)", kEventLapsChoices, g_eventLaps, "event_laps");\n'
         '    Check("Random event: fog", g_fogEvent, "fog_event");')


def patch_checkout(repo, payload, max_players):
    slots, air_fibs = find_sites(payload)
    sites = repo / 'projects/mkwii/mkw100'
    hle = repo / 'runtime/src/hle'

    # Player accesses (the previous ones are replaced as a block)
    new = ''.join(f'0x{a:08X}  profile=formula-kart  # race (added by prepare_fkw.py)\n' for a in slots)
    edit(sites / 'player-slot-sites.txt', r'(?:^0x[0-9A-F]{8}  profile=formula-kart .*\n)+', new)
    edit(sites / 'array-sites.txt', r'^0x[0-9A-F]{8}(  8  scale  4  0x0  profile=formula-kart)', rf'0x{air_fibs:08X}\1')

    # Payload range, racer limit and option name
    end = PAYLOAD_BASE + len(payload)
    edit(hle / 'formula_kart.cpp', r'(kPayloadEnd = )0x[0-9A-F]+;', rf'\g<1>0x{end:08X};')
    edit(hle / 'formula_kart.cpp', r'"(?:Green shell becomes|Extra item when lapped)"', '"Extra item when lapped"')
    add_event_options(repo)
    edit(hle / 'local_vs.cpp', r'(kFormulaKartMaxRacers = )\d+;', rf'\g<1>{max_players};')
    edit(repo / 'Install-MKW100.ps1', r"(-Name 'Formula Kart Wii' .* -Players )\d+", rf'\g<1>{max_players}')

    # Keep our own item amounts table, which already has room for everyone, then register the hash
    build = repo / 'Build-MKW100.ps1'
    if 'fkw_register.py' not in build.read_text(encoding='utf-8-sig'):
        edit(build, r"(--out \$stagedPul --report \(Join-Path \$Logs 'fkw_patches\.json'\)) \|", r'\1 --max-racers 12 |')
        edit(build, r"^( *)(if \(\$LASTEXITCODE -ne 0\) \{ throw 'fkw_to_kamek\.py failed' \})$",
             r"\1\2" "\n"
             r"\1& $python.Source -I (Join-Path $Repo 'scripts\\mkw100\\fkw_register.py') --register $stagedPul --mkw100 $Repo |" "\n"
             r"\1    ForEach-Object { Record $_ }" "\n"
             r"\1if ($LASTEXITCODE -ne 0) { throw 'fkw_register.py failed' }")
    shutil.copyfile(__file__, repo / REGISTER_SCRIPT)
    return slots, air_fibs


def use_all_cores(repo):
    """Lets the compiler use the whole CPU: MKW100 stops at 16 jobs, and at 4 for the translated game code.
    Works on a copy, because MKW100 recognizes who has the same game by its unchanged build script."""
    build = repo / 'Build-MKW100.ps1'
    copy = repo / 'Build-MKW100-all-cores.ps1'
    shutil.copyfile(build, copy)
    edit(copy, r"^( *)(\$cmake = Join-Path \$Toolkit .*)$",
         r"\1\2" "\n"
         r"\1$cores = [Environment]::ProcessorCount" "\n"
         r"\1# Memory limits the jobs for translated code. With 14 GB or more, at least 8 and at most 12: a job peaked" "\n"
         r"\1# at 145 MB when measured, and with little memory free 16 jobs were slower than 12" "\n"
         r"\1$system = Get-CimInstance Win32_OperatingSystem" "\n"
         r"\1$freeGiB = $system.FreePhysicalMemory / 1MB" "\n"
         r"\1$translatedJobs = [Math]::Min($cores, [Math]::Max(4, [Math]::Floor($freeGiB / 0.4)))" "\n"
         r"\1if ($system.TotalVisibleMemorySize / 1MB -ge 14) {" "\n"
         r"\1    $translatedJobs = [Math]::Min($cores, [Math]::Min(12, [Math]::Max(8, [Math]::Floor($freeGiB / 0.2))))" "\n"
         r"\1}" "\n"
         r'\1Record "Compile jobs: $cores, translated code: $translatedJobs"')
    edit(copy, r"'-DMKW_TRANSLATED_COMPILE_JOBS=4'", r'"-DMKW_TRANSLATED_COMPILE_JOBS=$translatedJobs"')
    edit(copy, r"(@\('--parallel',)\"\$threads\"", r'\1"$cores"')
    edit(repo / 'Install-MKW100.ps1', r"(& \(Join-Path \$Repo ')Build-MKW100\.ps1'", rf"\g<1>{copy.name}'")


def register(repo, chunk_path):
    """Called by MKW100's own build, as the hash depends on the user's game files"""
    chunk = chunk_path.read_bytes()
    if chunk[:4] != b'Kame':
        raise PrepareError(f'{chunk_path} is not a Kamek file')
    size, = struct.unpack_from('>I', chunk, 0xC)
    digest = hashlib.sha1(chunk[0x20:0x20 + size]).digest()

    edit(repo / 'projects/mkwii/mkw100/mod-builds.txt', r'^formula-kart  [0-9a-f]{40}', f'formula-kart  {digest.hex()}')
    edit(repo / 'runtime/src/hle/mod_build.cpp',
         r'(\{ModBuild::Kind::FormulaKart,\n(?: *//.*\n)*) *\{0x[^}]*\}',
         lambda m: m[1] + '     {' + ', '.join(f'0x{b:02X}' for b in digest) + '}')
    print(f'registered Formula Kart Wii build {digest.hex()}')


########
# Main #
########

def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument('--mkw100', required=True, type=Path)
    parser.add_argument('--pack', type=Path, help='folder with fkw/ and riivolution/')
    parser.add_argument('--register', type=Path, help=argparse.SUPPRESS)
    args = parser.parse_args()
    repo = args.mkw100.resolve()
    if args.register:
        register(repo, args.register)
        return
    if not args.pack:
        parser.error('--pack is required')

    payload = (args.pack / 'fkw/fkw/FormulaKartWiiP.bin').read_bytes()
    if hashlib.sha1(payload).hexdigest() == OFFICIAL_SHA1:
        print('Official Formula Kart Wii: nothing to prepare')
        use_all_cores(repo)
        return
    slots, air_fibs = patch_checkout(repo, payload, MAX_PLAYERS)
    use_all_cores(repo)
    print('Player accesses: ' + ', '.join(f'0x{a:08X}' for a in slots) + f', AirFIBs: 0x{air_fibs:08X}')


if __name__ == '__main__':
    try:
        main()
    except (PrepareError, OSError) as e:
        sys.exit(f'Error: {e}')
