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
| **iPhone / iPad** (iOS 16 or newer) | ✅ Yes | Through AltStore with a free Apple ID (see below). Channels must offer HLS (m3u8). |
| **Mac, Apple TV** | ❌ No | Not available. |

### Installing on a TV (Google TV / Android TV / Fire TV)

1. On the TV, install the free **Downloader** app (by AFTVnews) from the app store.
2. Allow it to install apps:
   - **Google TV:** Settings → System → About → press OK 7 times on *Android TV OS build* to turn on developer options. Then Settings → Apps → Security & restrictions → **Unknown sources** → turn on Downloader.
   - **Fire TV:** Settings → My Fire TV → Developer options → **Install unknown apps** → Downloader.
3. Open the [Releases](https://github.com/majedaw/XtreamLive/releases) page, find the newest release named **XtreamLive TV …** (tag `tv-…`), and type its `XtreamLive-TV.apk` link into Downloader, for example
   `https://github.com/majedaw/XtreamLive/releases/download/tv-1.1.2/XtreamLive-TV.apk`
4. Choose **Install**, open XtreamLive and sign in.

After that, the TV app finds new versions by itself and offers **Install now**, so there's no link to type again.

### Installing on an iPhone / iPad

XtreamLive isn't on the App Store. It's installed with **AltStore**, using your own free Apple ID.

1. On a Windows PC, install **iTunes** and **iCloud** from Apple's website (not the Microsoft Store versions), then **AltServer** from [altstore.io](https://altstore.io).
2. Plug in the iPhone, tap **Trust**, and in iTunes turn on **Sync with this iPhone over Wi‑Fi**.
3. AltServer tray icon → **Install AltStore** → your iPhone, then sign in with your Apple ID.
4. On the iPhone: Settings → General → **VPN & Device Management** → trust your Apple ID. Then Settings → Privacy & Security → **Developer Mode** → on.
5. In AltStore: **Browse → Sources → +** and add
   `https://raw.githubusercontent.com/majedaw/XtreamLive/main/altstore.json`
   then open **XtreamLive** there and tap **Get**.

**Updates:** AltStore shows an **Update** button on XtreamLive when a new version is out, and the app tells you too.
**7-day limit:** free Apple IDs sign apps for 7 days. AltStore renews them automatically when the iPhone and PC (with AltServer running) are on the same Wi‑Fi; otherwise tap **Refresh All** in AltStore.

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

## Building from source

### Layout

| Path | What it is |
|---|---|
| `src/XtreamLive/` | Windows app — .NET 10 / WPF (`Models`, `Services`, `Views`, `Assets`, `native`) |
| `tv/` | Google TV / Android TV app — Kotlin, Gradle (`tv/app/src/main/java/com/xtreamlive/tv`) |
| `ios/` | iPhone / iPad app — SwiftUI; the Xcode project is generated from `ios/project.yml` by XcodeGen |
| `tools/` | Helper scripts (icons, artwork, the libmpv fetch, publishing) |
| `.github/workflows/ios.yml` | Builds and publishes the `.ipa` on GitHub's Mac runners |
| `.github/workflows/windows.yml` | Builds and publishes the Windows release (`vX.Y.Z`) on GitHub's Windows runners |
| `release.ps1`, `upload-release.ps1` | Build and publish a Windows release (Velopack → GitHub Releases) |

### First: fetch libmpv (required for the Windows app)

The Windows app plays video with **libmpv**. `libmpv-2.dll` is ~117 MB — over GitHub's 100 MB file
limit — so it is **not stored in this repository**. Fetch it once after cloning:

```powershell
pwsh tools\fetch-libmpv.ps1
```

It downloads the newest 64-bit libmpv build, unpacks it (installing 7-Zip through winget if needed)
and drops `libmpv-2.dll` into `src\XtreamLive\native\`. The build stops with a reminder if the file
is missing. Known-good version: `v0.42.0-248-g97f1d5071`.

### Windows app

Needs the [.NET 10 SDK](https://dotnet.microsoft.com/download). From the repo root:

```powershell
dotnet build src\XtreamLive\XtreamLive.csproj
```

```powershell
dotnet run --project src\XtreamLive\XtreamLive.csproj
```

A release build is self-contained and single-file (`XtreamLive.exe` plus `libmpv-2.dll`).

**Releases are automatic.** Every push to `main` that changes the Windows app (`src/**`, the solution,
the libmpv fetch or release scripts) runs `.github/workflows/windows.yml` on GitHub's Windows machines.
It takes the next patch version after the highest `vX.Y.Z` tag (the `ios-…` and `tv-…` releases are
ignored), builds and packs with Velopack against the previous release so a small delta update is made,
and publishes the release `vX.Y.Z` with the installer, portable zip and update packages. Installed apps
then find it under **Settings → Updates**. To pick the version yourself (e.g. `1.1.0`), run the workflow
from the Actions tab with **Run workflow** and enter it; it must be higher than the latest release.

To build the same installer and update packages locally in `releases\` (e.g. to test before pushing):

```powershell
.\release.ps1 -Version 1.0.5
```

`upload-release.ps1 -Version 1.0.5` publishes a locally built release by hand, but don't mix the two for
the same version: the workflow always continues from the highest `vX.Y.Z` tag on GitHub.

### Google TV / Android TV app

Needs a JDK 17+ and the Android SDK (`tools\setup-android.ps1` sets one up). From `tv\`:

```powershell
.\gradlew assembleRelease
```

Release signing reads the keystore password from the `XL_KEYSTORE_PASS` environment variable — no
keystore or password is stored in this repository. An unsigned debug build needs neither:

```powershell
.\gradlew assembleDebug
```

### iPhone / iPad app

No Mac is needed: pushing anything under `ios/` makes GitHub's Mac runners build the app and publish
an unsigned `.ipa` as an `ios-<version>` release. To build locally on a Mac instead:

```bash
brew install xcodegen && cd ios && xcodegen generate && open XtreamLive.xcodeproj
```

### Not in this repository

Build output (`bin`, `obj`, `build`, `out`, `publish`, `releases`), the libmpv DLL, and all signing
material — keystores, certificates, provisioning profiles and API tokens. The release token is kept
encrypted outside the project at `%AppData%\XtreamLive-dev\github-token.dat`.

---

## Privacy

- Your login stays on your device, with the password encrypted (Windows DPAPI / Android Keystore).
- XtreamLive talks only to **your own IPTV server**. Sports Center fetches public sports schedules (ESPN, TheSportsDB) and update checks read this GitHub page. Nothing about you or your provider is sent anywhere.

## Notes

- You need your own Xtream Codes subscription. XtreamLive is only the player.
- Live channels only (no movies or series).
