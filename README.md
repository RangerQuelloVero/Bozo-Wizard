# Bozo Wizard

> **Bozo Wizard is a fork of [Wheel Wizard](https://github.com/TeamWheelWizard/WheelWizard)**, modified since December 2026
> and licensed under the same [GPL v3](LICENSE). It is a separate project, not made or supported by the Wheel Wizard team.
> See [where it comes from](#where-it-comes-from).

One launcher for many Mario Kart Wii mods. Add a mod, press Play: no folders to sort out, no Dolphin settings to look up.
Every mod works the same way, and an author does not have to prepare anything for it.

## What it does

- **Mods:** add a mod from an archive or a folder, choose its options and start it in Dolphin. Updating a mod keeps its
  options and saves.
- **Native mods:** offered by the launcher itself, installed and updated in one click from their author's GitHub releases.
  The first one is [HNS Plus](https://github.com/NITROBOZO/HNS-Plus). The list is in
  `WheelWizard/Features/ModPacks/Native/NativeMod.cs`; the release needs an archive whose checksum GitHub publishes.
- **Dolphin or WiiCompiled:** a mod that also exists as a program for the PC can be played with either, with the switch
  below Play. The program comes from [MKW100](https://github.com/vinichenzo279-wq/mkw100), for now only for FKW, on Windows
  and with the European game. It is offline and has its own options and save. Compile on the mod's page makes it: the
  launcher downloads what it needs into its own folder, installs nothing in Windows and can stop and continue later. The
  steps and the pinned versions are in `WheelWizard/Features/ModPacks/WiiCompiled`.
- **Matches:** who is online, which rooms are open and which friends are in them, for mods that play on WiiLink.
  A mod that supports it can be started straight into a chosen room.
- **Miis and licences:** edit your Miis and see the licences of the mod you picked.
- **Saves:** every mod has its own, in `ModPackSaves`. It starts as a copy of the game's save, which is never changed; a
  native mod with its own server starts empty.
- **First start:** a short guide asks for the game, installs Dolphin for you or uses the one you already have, brings your
  Miis and progress if you want them, and adds your first mods. Who picks WiiCompiled needs no Dolphin;
  the launcher installs it later by itself, when Dolphin is chosen or a mod needs it. You can run it again from Settings.

- **Updates:** at start the launcher looks for a newer version of itself on this repository's releases. Settings → Updates
  shows the launcher and every installed mod, and updates them. Downloads are only used when their checksum matches.
- **Uninstalling:** Settings → Uninstall removes only the mods, also the settings, or everything. Saves and Miis are kept
  unless you say otherwise. Your game and your own Dolphin are never touched.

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
