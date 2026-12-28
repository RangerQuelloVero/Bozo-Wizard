> **Bozo Wizard is a fork of [Wheel Wizard](https://github.com/TeamWheelWizard/WheelWizard)**, modified since December 2026
> and licensed under the same [GPL v3](LICENSE). It is a separate project, not made or supported by the Wheel Wizard team.
> See [where it comes from](#where-it-comes-from).

# Bozo Wizard

**Bozo Wizard** is a launcher designed to simplify and speed up playing **Mario Kart Wii** mods on Dolphin. It eliminates the hassle of manually managing `.xml` and `.json` files, centralizing launching, mod management, and online features into a single interface built for quality of life.

![Bozo Wizard Banner](path/to/your/banner.png)

---

## Key Features

### Mod Hub & Manager
* **Native Mods (Curated Library):** A hand-picked selection of mods curated and maintained by the team, featuring both community favorites and more niche, unusual, and interesting packs worth trying.
* **Custom / Out-of-Catalog Mods (Riivolution Support):** Missing your favorite mod? No problem. You can manually import its **Riivolution** (`.xml`) file and still enjoy the convenience of managing and launching it straight through the launcher.

### Dolphin Quality of Life
* **Zero manual setup:** No more juggling loose `.xml` and `.json` files inside Dolphin.
* **Quick online access:** Jump directly into public rooms and friends' rooms.
* **My Stuff management:** Streamlined organization of your *My Stuff* folder for custom content and add-ons.

---

## Roadmap / Coming Soon

- [ ] New management and customization features
- [ ] Expanding the native mod library
- [ ] *[Add other planned features here]*

---

## Requirements & Installation

> *Complete this section based on your project's tech stack.*

1. Download the latest release from the [Releases](https://github.com/RangerQuelloVero/Bozo-Wizard/releases) page.
2. Extract the archive and run the **Bozo Wizard** executable.
3. On first launch, set the path to **Dolphin** and your Mario Kart Wii ISO/WBFS.

---

## Quick Start

1. Pick a mod from the **Native Mods** library, or import a **Riivolution** file under **Custom Mods**.
2. Configure any extra options (e.g., *My Stuff*).
3. Launch the game or join a public or friends' room directly.

---

## Contributing

Bug reports, suggestions, and pull requests are always welcome. Open an [Issue](https://github.com/RangerQuelloVero/Bozo-Wizard/issues) to suggest a new native mod or improvement.

## Getting it

From the [releases](https://github.com/RangerQuelloVero/Bozo-Wizard/releases), for Windows 10 and 11 (64 bit):

- `BozoWizard-Setup.exe` installs it in Program Files and the Start menu. Its data is in `%APPDATA%\BozoWizard`.
- `BozoWizard-Portable.zip` needs no installation: unpack it anywhere, everything stays in that folder.

Windows may warn that the program is not known, since it is not signed.

## What you need

A Mario Kart Wii disc image dumped by you: `.iso`, `.gcm`, `.gcz`, `.ciso`, `.wbfs`, `.wia` or `.rvz`.

## Building

With the .NET 10 SDK:

```
dotnet publish WheelWizard -c Release -r win-x64 --self-contained -o out
```

`installer/build.ps1` makes the installer and the portable version in `artifacts`. It downloads
[Inno Setup](https://jrsoftware.org/isinfo.php) into that folder if you do not pass one with `-InnoSetup`.

The project and its folders still carry the name `WheelWizard`. Look and wording follow [DESIGN.md](DESIGN.md). It builds on
Linux and macOS too, but there are no packages for them yet.

### Publishing a version

1. Raise `<Version>` in `WheelWizard/WheelWizard.csproj` and write what is new in `installer/release-notes.md`.
2. Push a tag with the same number, such as `v0.2.0`. GitHub tests it, makes both files and publishes the release.

Launchers only see releases while this repository is public. Where they look is in
`WheelWizard/Features/Branding/LauncherRepository.cs`.

## Where it comes from

Bozo Wizard is a fork, a modified version, of [Wheel Wizard](https://github.com/TeamWheelWizard/WheelWizard) by
[Patchzy](https://github.com/patchzyy) and [WantToBeeMe](https://github.com/wanttobeeme). It is a separate project:
please do not ask the Wheel Wizard team for help with it.

Like the original, it is licensed under the [GNU General Public License v3.0](LICENSE): you may use, change and share it,
as long as what you share comes with its source under the same licence.

- Much of the Mii renderer was ported from [ariankordi's branch](https://github.com/ariankordi/FFL-Testing) of abood's
  [FFL-Testing](https://github.com/aboood40091/FFL-Testing).
- The [car wheel](https://game-icons.net/1x1/delapouite/car-wheel.html) and
  [flat tire](https://game-icons.net/1x1/delapouite/flat-tire.html) icons are by Delapouite, from
  [Game Icons](https://game-icons.net/about.html).
- The special icons come from Chadderz' ["Terrible Mario Kart Font"](https://wiki.tockdom.com/wiki/CTMKF).
- The typeface is Barlow Condensed, under the SIL Open Font License.
