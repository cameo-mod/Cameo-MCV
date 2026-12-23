# Cameo-MCV

Cameo-MCV is a Windows app that runs a dedicated server for the [Cameo mod](https://github.com/cameo-mod/Cameo-mod) of OpenRA.

[Download the latest release](https://github.com/cameo-mod/Cameo-MCV/releases/latest), unzip it and run `Cameo-MCV.exe`. There is no installer and nothing else to install. Put it in a folder you can write to, because it cannot update itself inside Program Files.

![Cameo-MCV during a match](docs/screenshot.png)

## Upgrading from the batch launcher

1. Close the old launcher.
2. Unzip the download into the old launcher's folder and choose Replace.
3. Run `Cameo-MCV.exe`.

Your settings, message of the day, bans and data folder carry over, and an old shortcut to `CameoDedicatedServer.bat` now opens Cameo-MCV. If the old background updater is still running, Cameo-MCV stops it, since it would shut down every Cameo server on the PC.

## Hosting

The window shows whether the server is in the lobby or in a match and who is connected. The server's name, port, password, message of the day, bans and allowed maps are all set there.

Players can join only a server running the same build. A new server uses the Stable channel. To host test builds, pick Beta on the Version page. Beta keeps its data apart from your Stable server.

Cameo-MCV downloads new builds and restarts for them between matches. It updates itself when nobody is connected and restarts the server after a crash. On a machine nobody sits at, start it with `--start`.

## Several servers

![Two servers on the Servers tab](docs/servers.png)

One window runs up to 16. They can share one set of settings, with numbered names and ports counting up, or each be set up on its own. Idle servers measured 420 to 600 MB of memory each on a Ryzen 9 5900X, so allow about 0.6 GB per server. The [full guide](src/CameoMCV.App/PackageREADME.txt) has the rest of the figures.

Rest assured: lots of game optimization and efficiency updates are coming.

The [full guide](src/CameoMCV.App/PackageREADME.txt) covers port forwarding, CGNAT and troubleshooting. It is in the download as `README.txt`.

## Building from source

```
git clone --recurse-submodules https://github.com/cameo-mod/Cameo-MCV.git
dotnet test Cameo-MCV.slnx -c Release
```

The download and update code comes from [Cameo-IFV](https://github.com/cameo-mod/Cameo-IFV) as a submodule. Pushing a `v*` tag builds and publishes a release.
