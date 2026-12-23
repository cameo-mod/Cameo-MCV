Cameo-MCV - dedicated server for the Cameo mod (unofficial community tool)

QUICK START
  1. Run Cameo-MCV.exe.
  2. Leave the channel on Stable, open "Version" and press "Check for updates"
     if no build is listed. Builds installed by Cameo-IFV are found by themselves.
  3. Set the server name and port, then press "Start server".

LETTING PLAYERS IN (PORT FORWARDING)
  For players outside your home network, forward the port (TCP, 1234 by
  default) on your router to this PC. Search for "port forward <your router
  model>" for the steps. "Forward the port by UPnP" can ask the router to do it
  for you. Allow OpenRA.Server.exe through Windows Firewall when Windows asks.
  Players then find you in the OpenRA server list (when "List publicly online"
  is on) or use Direct Connect with your-public-ip:port. https://whatismyip.com
  shows your public IP.

CGNAT (Starlink, T-Mobile Home, mobile hotspots, some cable providers)
  Your public IP may be shared with other customers, so connections from outside
  cannot reach you. If forwarding looks right and outside players still cannot
  connect, this is usually why. Options:
    - ask your provider for a public IPv4 address (some sell it monthly)
    - host on a friend's machine that has one
    - rent a small server and run Cameo there
    - use a tunnel service (Tailscale Funnel, ngrok TCP, Playit.gg,
      Cloudflare Tunnel)

UPDATES (the Version page)
  "Keep the server up to date" checks GitHub while the server runs, every 15
  minutes unless you change it (5 to 1440).
    BetweenGames  restart from the lobby, or when the running match ends
    Immediate     restart at once; a running match is dropped
    OnlyOnExit    use the new build the next time the server starts
  Downloads go to %LOCALAPPDATA%\Cameo-MCV\instances unless you pick another
  folder. Every version is kept unless "Delete old downloads" is ticked. If you
  point the folder at Cameo-IFV's library, Cameo-IFV's "Update in place" removes
  the versions downloaded here.

TROUBLESHOOTING
  No build installed     press "Check for updates" on the Version page, install
                         Cameo with Cameo-IFV, or extract a Cameo release folder
                         next to Cameo-MCV.exe.
  Port already in use    another server has it. Close it or pick another port.
  Server keeps exiting   the Log page says why. After five failures it is
                         retried every five minutes until you press Stop.
  LAN works, internet    port forwarding or CGNAT, above.
  does not
  Custom IFV library     found through Cameo-IFV's settings, or set the
                         CAMEO_LIBRARY environment variable to its folder.
  A map is missing       custom maps in %APPDATA%\OpenRA\maps\cameo are copied to
                         the server at each start. Maps kept elsewhere go in the
                         folder behind the "Maps" button.

PLAYERS AND SERVER MUST RUN THE SAME BUILD
  Players on Beta can join only a Beta server, and the other way round.

UNATTENDED
  Cameo-MCV.exe --start              start the server as soon as the app opens
  Cameo-MCV.exe --profile D:\srv2    a second server with its own settings and data
  Or copy the app to another folder and create an empty "profile" folder inside
  it: that copy keeps its own settings there.
  Closing the window stops the server.

UPGRADING FROM THE BATCH LAUNCHER
  1. Close the old launcher.
  2. Extract this zip into the old launcher's folder and choose Replace.
  3. Run Cameo-MCV.exe. Your old shortcut to CameoDedicatedServer.bat opens it
     too.
  Your server-config.ini stays as it was. Cameo-MCV takes over its settings, the
  server settings and motd.txt in your OpenRA data folder, keeps running the
  server with that folder, and stops the old background updater if it is still
  running. It tells you what it did.
  If you put it somewhere else, it looks for the old launcher on the Desktop, in
  Documents and in Downloads, or use "Import server-config.ini" on the Version
  page.
  Windows Firewall may ask again the first time a server starts from a new
  folder.

CAMEO-MCV UPDATES ITSELF
  It checks once an hour and restarts into a new version when nobody is on the
  server (with OnlyOnExit, only while the server is stopped). Untick "Keep
  Cameo-MCV itself up to date" to stop that. It cannot update itself inside
  Program Files.

WHERE THINGS ARE
  %LOCALAPPDATA%\Cameo-MCV   settings, downloaded builds, server data, logs
