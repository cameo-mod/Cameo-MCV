# Cameo-MCV

A dedicated server for the [Cameo mod](https://github.com/cameo-mod/Cameo-mod) of OpenRA, for Windows.

**[Download the latest release](https://github.com/cameo-mod/Cameo-MCV/releases/latest)**. No installer, and nothing
else to install.

- New server: unzip it into any folder you can write to (not Program Files) and run `Cameo-MCV.exe`.
- Upgrading from the batch launcher: close it, unzip into its folder, choose Replace, and run `Cameo-MCV.exe`.

![Cameo-MCV during a match](docs/screenshot.png)

## What it does

- Runs a Cameo server and shows whether it is in the lobby or a match, and who is connected.
- **Stable** (default) and **Beta** channels. Players can join only a server running the same build.
- Downloads and updates the game, restarting between matches. It also updates itself when the server is empty.
- Every server setting in the window: password, message of the day, bans, allowed maps and profiles, replays.
- Restarts after a crash, starts unattended with `--start`, and runs more than one server with `--profile <folder>`.

## Upgrading from the batch launcher

Your `server-config.ini`, `motd.txt`, bans and data folder carry over, and an old shortcut to
`CameoDedicatedServer.bat` opens the new app. The old background updater, which stops every Cameo server on the
machine, is stopped if it is still running.

The [full guide](src/CameoMCV.App/PackageREADME.txt) covers port forwarding, CGNAT and troubleshooting, and ships
in the download as `README.txt`.

## Building

```
git clone --recurse-submodules https://github.com/cameo-mod/Cameo-MCV.git
dotnet test Cameo-MCV.slnx -c Release
```

The download and update code is shared with [Cameo-IFV](https://github.com/cameo-mod/Cameo-IFV), included as a
submodule. Pushing a `v*` tag builds and publishes a release.
