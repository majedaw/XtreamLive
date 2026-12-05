# XtreamLive

A clean, simple player for **live TV channels from your own Xtream Codes IPTV subscription**, for **Windows PCs** and **Google TV / Android TV**.

You sign in with the server address, username and password from your IPTV provider. XtreamLive doesn't come with any channels or subscription of its own.

---

## What it does

**Watching**
- **Best quality picked for you.** Each channel's SD / HD / FHD / 4K versions are merged into one entry, and the best one that works starts by itself. If a version fails, it moves to the next one without you doing anything.
- **One connection at a time.** Ideal for 1-connection subscriptions: the old stream is always closed before a new one opens, and nothing else in the app uses your stream.
- **Reconnects by itself.** If a stream drops or freezes, it reconnects, and after repeated drops it moves to another version of the channel.
- **Fast start.** It opens on the last channel you watched.

**Finding channels**
- Categories, **Favorites** (in your own order), **Recent** channels and **Search**.
- **Countries filter.** Show only the countries you watch.
- Channel logos, numbers, and what's on now and next when your provider sends it.

**Sports Center**
- Live games and the next 24 hours for the leagues you pick: NFL, NBA, NHL, MLB, college football, basketball and softball, tennis (ATP / WTA), Premier League, Champions League, LaLiga, Serie A, Bundesliga, MLS, UFC, boxing, F1, MotoGP, NASCAR, rugby, cricket and more.
- **Live scores**, start times and the TV broadcasters.
- **Finds the channels in your list that show each game**, so you can jump straight to it.

**Also included**
- **Media controls:** pause, back to live, audio language, subtitles, and picture size (Fit / Zoom / Stretch).
- **Sleep timer** (TV), **speed test** (doesn't touch the channel you're watching), and account details (expiry, connections).
- **Automatic updates** from this page.

---

## Devices

| Device | Works? | How to install |
|---|---|---|
| **Windows 10 / 11 PC** (64-bit) | ✅ Yes | Download `XtreamLive-win-Setup.exe` from the [latest release](https://github.com/majedaw/XtreamLive/releases/latest) and run it. |
| **Google TV** (TCL, Hisense, Sony, Philips and other TVs with Google TV built in) | ✅ Yes | APK from a `tv-…` release (see below). |
| **Android TV** TVs and boxes (Android 7 or newer) | ✅ Yes | APK from a `tv-…` release. |
| **Google TV Streamer / Chromecast with Google TV** | ✅ Yes | APK from a `tv-…` release. Also the easiest way to add XtreamLive to any TV, including Samsung and LG. |
| **Amazon Fire TV Stick / Cube** | ⚠️ Should work (not tested) | Downloader app with the same APK link. |
| **Samsung TV** (Tizen) | ❌ No | Samsung TVs can't install Android apps. Plug in a Google TV Streamer, Chromecast with Google TV or Fire TV Stick instead. |
| **LG TV** (webOS) | ❌ No | Same: use a Google TV or Fire TV stick. |
| **Mac, iPhone, iPad, Apple TV** | ❌ No | Not available. |

### Installing on a TV (Google TV / Android TV / Fire TV)

1. On the TV, install the free **Downloader** app (by AFTVnews) from the app store.
2. Allow it to install apps:
   - **Google TV:** Settings → System → About → press OK 7 times on *Android TV OS build* to turn on developer options. Then Settings → Apps → Security & restrictions → **Unknown sources** → turn on Downloader.
   - **Fire TV:** Settings → My Fire TV → Developer options → **Install unknown apps** → Downloader.
3. Open the [Releases](https://github.com/majedaw/XtreamLive/releases) page, find the newest release named **XtreamLive TV …** (tag `tv-…`), and type its `XtreamLive-TV.apk` link into Downloader, for example
   `https://github.com/majedaw/XtreamLive/releases/download/tv-1.1.2/XtreamLive-TV.apk`
4. Choose **Install**, open XtreamLive and sign in.

After that, the TV app finds new versions by itself and offers **Install now**, so there's no link to type again.

### Remote control (TV)

| Button | While watching |
|---|---|
| **OK** | Channel list (hold OK: Settings) |
| **▲ / ▼** | Channel above / below in the list |
| **CH+ / CH−** | Next / previous channel number |
| **◀** | Previous channel |
| **▶** or **Info** | Channel info and media controls |
| **Play / Pause** | Pause / resume |
| **0–9** | Go to a channel number |
| **Back** | Close what's open, then asks before exiting |

In the channel list, holding OK on a channel adds it to Favorites. Inside Favorites, holding OK lets you move or remove it.

---

## Privacy

- Your login stays on your device, with the password encrypted (Windows DPAPI / Android Keystore).
- XtreamLive talks only to **your own IPTV server**. Sports Center fetches public sports schedules (ESPN, TheSportsDB) and update checks read this GitHub page. Nothing about you or your provider is sent anywhere.

## Notes

- You need your own Xtream Codes subscription. XtreamLive is only the player.
- Live channels only (no movies or series).
