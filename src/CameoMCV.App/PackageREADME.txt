Cameo-MCV, a dedicated server for the Cameo mod of OpenRA


Start a new server
------------------
  1. Run Cameo-MCV.exe.
  2. Set the server name and port.
  3. Press "Start server".

If no build is listed, open the Version page and press "Check for updates".
Builds installed by Cameo-IFV are found without doing anything.


Upgrade from the batch launcher
-------------------------------
  1. Close the old launcher.
  2. Extract this zip into the old launcher's folder and choose Replace.
  3. Run Cameo-MCV.exe. Your old shortcut to CameoDedicatedServer.bat opens it
     too.

The first time it runs, Cameo-MCV reads your server-config.ini, the server
settings and motd.txt in your OpenRA data folder, and tells you what it took.
The server keeps using that data folder. If the old background updater is still
running, Cameo-MCV stops it, because it would shut down every Cameo server on
the PC. Your server-config.ini is left as it was.

If you extract it somewhere else, it looks for the old launcher on the Desktop,
in Documents and in Downloads. You can also use "Import server-config.ini" on
the Version page.


Let players in
--------------
Players outside your home network need the port (TCP, 1234 unless you change
it) forwarded on your router to this PC. Search for "port forward" and your
router's model for the steps, or tick "Forward the port by UPnP" to have the
router asked for you. Allow OpenRA.Server.exe when Windows Firewall asks. It
may ask again when a server first runs from a new folder.

Players find you in the OpenRA server list when "List publicly online" is
ticked. They can also use Direct Connect with your public IP address and port.
https://whatismyip.com shows the address.

If forwarding looks right and outside players still cannot connect, your
provider may be using CGNAT, which shares one public address between many
customers. It is common with Starlink, T-Mobile Home Internet and mobile
hotspots. You can ask the provider for a public IPv4 address, host on a
machine that has one, rent a small server, or use a tunnel service such as
Playit.gg, ngrok or Tailscale Funnel.


Same build on both sides
------------------------
A player can join only a server running the same Cameo build. Beta players need
a Beta server.


Updates
-------
"Keep the server up to date" checks GitHub while the server runs, every 15
minutes unless you change it (5 to 1440). When a new build arrives:

  BetweenGames  restarts from the lobby, or when the running match ends
  Immediate     restarts at once and drops a running match
  OnlyOnExit    uses the new build the next time you start the server

Downloads go to %LOCALAPPDATA%\Cameo-MCV\instances unless you pick another
folder. Every version is kept unless you tick "Delete old downloads". If you
choose Cameo-IFV's library as the folder, Cameo-IFV's "Update in place" removes
the versions downloaded here.

Cameo-MCV also checks once an hour for a new version of itself and restarts into
it when nobody is on the server. With OnlyOnExit it waits until the server is
stopped. It cannot update itself inside Program Files. Untick "Keep Cameo-MCV
itself up to date" to turn this off.


Run it unattended
-----------------
  Cameo-MCV.exe --start              start the server as soon as the app opens
  Cameo-MCV.exe --profile D:\srv2    run a second server with its own settings

You can also copy the app to another folder and make an empty folder named
"profile" inside it. That copy keeps its own settings there.

Closing the window stops the server.


If something goes wrong
-----------------------
No build installed
  Press "Check for updates" on the Version page, install Cameo with Cameo-IFV,
  or extract a Cameo release folder next to Cameo-MCV.exe.

Port already in use
  Another server has it. Close that server or pick another port.

Server keeps exiting
  The Log page says why. After five failures it is retried every five minutes
  until you press Stop.

Players connect on your network but not from the internet
  See "Let players in" above.

Cameo-IFV library on another drive
  It is found through Cameo-IFV's settings. You can also set the CAMEO_LIBRARY
  environment variable to the folder.

A map is missing
  Custom maps in %APPDATA%\OpenRA\maps\cameo are copied to the server at each
  start. Put maps kept elsewhere in the folder the "Maps" button opens.


Where things are
----------------
%LOCALAPPDATA%\Cameo-MCV contains the settings, downloaded builds, server data
and logs.
