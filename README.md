# Sleezer for Lidarr 🎶

![License](https://img.shields.io/github/license/chodeus/sleezer) ![GitHub release (latest by date)](https://img.shields.io/github/v/release/chodeus/sleezer) ![GitHub last commit](https://img.shields.io/github/last-commit/chodeus/sleezer) ![GitHub stars](https://img.shields.io/github/stars/chodeus/sleezer)

A Lidarr plugin adding **Deezer**, **Tidal**, **Qobuz**, **Bandcamp** and **Slskd (Soulseek)** as download sources, plus corruption scanning, pre-import tagging and FFmpeg conversion. One install, no middlemen.

### Why Sleezer? 🤔

| | What you get |
|---|---|
| **One plugin** | Deezer, Tidal, Qobuz, Bandcamp and Soulseek in one install |
| **Right album, first time** | Store results checked against MusicBrainz; remixes and live versions never stand in |
| **Better Soulseek search** | Far fewer empty searches; multi-disc and single-track grabs handled |
| **Clean imports** | Downloads scanned for corruption and retagged before Lidarr imports them (opt-in per client); Soulseek files fingerprint-checked |
| **Fails loudly** | Rejections show their reason; blocklists actually block |

### What Sleezer adds ✨

Sleezer builds on Tubifarry and TrevTV's Deezer and Tidal plugins, and adds:

**Sources**

* Deezer, Tidal, Qobuz and Bandcamp built into the plugin, with a one-click Tidal login.
* Store results checked against MusicBrainz (artist, title, track count, length) before they're grabbed, with the reason shown when one is turned down.
* A Deezer decoder that writes clean tracks, a download queue that survives restarts, and retries for dropped connections and rate limits.
* Tidal downloads checked for what actually arrived: AAC in place of lossless, or a 30-second preview, is failed so Lidarr picks another release.
* A health warning when a Deezer or Qobuz account can no longer stream.

**Soulseek**

* A release whose download failed sits out automatic searches for 1 h, then 6 h, then 24 h.
* Albums arrive whole: a file slskd refuses never leaves a short import.
* Mixed-codec folders judged codec by codec.
* Multi-disc albums with named disc folders (`CD1 - Mixed by …`, `CD2 - …`) found as one release.
* A single's title alone no longer picks another artist's song of that name: a share that never names the artist and only repeats the single's title needs matching file lengths too.
* A self-titled album (or one named inside the artist's name) no longer takes any folder that names the artist: its own folder must name the album, not just the artist, or the file names must hold its track titles.
* Optional Match Release Tracks check (one file per track, titles and lengths matched), and a `[Soulseek]` label and `SOURCE=soulseek` tag for custom formats.
* A peer's private-chat check answered while you download from them.

**Imports**

* Corruption scan with frame checksums, opt-in per client.
* Pre-import tagging to the release Lidarr asked for, opt-in per client, with AcoustID fingerprint checks for Soulseek files. With Verify Imports With Fingerprint and the album's Automatically Switch Release on, a download that is another release of the album is tagged as that release instead of held.
* Deezer, Tidal and Qobuz downloads each in their own folder, tagged with ISRC, copyright and composers.

**Tools**

* Queue Cleaner removes through the download client, keeps Blocklist Only items queued, and renames every file.
* FFmpeg from Sleezer's own builds, SHA-256 checked and updated daily.
* FFmpeg conversion to WAV or AIFF keeps the bit depth and sample rate unless the rule names lower ones, and a lossy target with no bitrate takes a lower lossy source's bitrate instead of its default.
* FFmpeg rules for `ogg` and `mp4` files match them, Opus files' bitrates are read, and an OGG target takes a bitrate and `:cbr`.
* FFmpeg reads the codec inside `.ogg` and `.mp4` files, so FLAC or ALAC in them counts as lossless.
* Search Sniper counts custom format score in Cutoff Not Met.
* An artist from the Last.fm metadata source has no aliases, not its similar artists, so searches and checks don't take them for it. One added before v1.40.6 keeps them until a refresh replaces its details.
* Logins and API keys masked in logs.
* Builds for current Lidarr and for Lidarr 4.0 (`net10.0`).

Every change in detail: [What Sleezer changes](docs/whats-different.md).

**Quick links**

- [Installation](#installation-)
- **Sources:** [Deezer](#deezer-setup-) · [Tidal](#tidal-setup-) · [Qobuz](#qobuz-setup-) · [Bandcamp](#bandcamp-setup-️) · [Soulseek (Slskd)](#soulseek-slskd-setup-) · [Web Clients](#web-clients-)
- **Features:** [FFmpeg conversion](#ffmpeg-️) · [Corrupt File Scan & Pre-Import Tagging](#corrupt-file-scan--pre-import-tagging-) · [Download Rules & Lyrics](#download-rules--lyrics-) · [Queue Cleaner](#queue-cleaner-) · [Search Sniper](#search-sniper-) · [Custom Metadata Sources](#custom-metadata-sources-) · [Similar Artists](#similar-artists-)
- **More:** [Troubleshooting](#troubleshooting-️) · [Credits](#credits-) · [Contributing](#contributing-) · [License](#license-)

## Installation 🚀

1. In Lidarr, go to `System -> Plugins`.
2. Paste `https://github.com/chodeus/sleezer` into the GitHub URL box and click **Install**.
3. Restart Lidarr when prompted.

> ⚠️ **Don't install Sleezer and Tubifarry together.** Sleezer is built from Tubifarry, so the two plugins share class names. With both installed, Lidarr can't load its indexers, download clients or import lists, and its pages fail with errors. Uninstall one and restart Lidarr; if the Plugins page won't load, delete the `plugins/TypNull/Tubifarry` folder in Lidarr's config folder instead.

**Coming from Tubifarry?** Back up Lidarr (`System -> Backup`), uninstall Tubifarry, restart, then install Sleezer and restart again. Most settings carry over: the Slskd and SubSonic indexers and download clients, the import lists, the metadata sources, Search Sniper, Queue Cleaner and Playlist Export. Set these again:

* Codec Tinker's conversion rules, in Sleezer's **FFmpeg** entry
* the Slskd download client's timeout, now in minutes
* Search Sniper's recent-release days
* lyrics, in Sleezer's **Lyrics** entry

Entries for sources Sleezer doesn't have (YouTube, Spotify, Lucida and the rest) stay hidden in Lidarr's database and come back if Tubifarry is reinstalled.

### Deezer Setup 🎧

Sleezer talks to Deezer directly using the `DeezNET` library.

> ⚠️ Downloads use your own Deezer account, and its subscription decides which qualities are available.

#### Setting Up the Deezer Indexer

1. Go to `Settings -> Indexers` and click **Add**.
2. In the modal, select `Deezer` (under **Other** at the bottom).
3. Paste your account's ARL into the box.
4. Press **Save**. The first save performs a handful of auth calls and can take a few seconds.

#### Setting Up the Deezer Download Client

1. Go to `Settings -> Download Clients` and click **Add**.
2. Select `Deezer` from the list.
3. Set the download path and the audio quality you want.
4. **Profiles → Delay Profiles**: click the wrench on the default profile and tick **Deezer** so Lidarr is allowed to grab releases from it.

#### ARL tips

* If downloads suddenly start failing, copy the ARL again: it changes when you log out or the session expires.
* Results are checked against MusicBrainz under **Strict Matching**, one of the shared [Download Rules](#download-rules--lyrics-).

### Tidal Setup 🌊

Sleezer talks to Tidal directly using a vendored fork of TrevTV's `TidalSharp` library. Auth is one-click thanks to Tidal's device-code OAuth flow.

> ⚠️ A Tidal HiFi or HiFi Plus subscription is required to download lossless / hi-res content. Sleezer will not bypass entitlement checks.

#### Setting Up the Tidal Indexer

1. In Lidarr, go to `Settings -> Indexers` and click `+` to add a new indexer.
2. In the modal, select `Tidal` (under **Other** at the bottom).
3. Click **Authenticate with Tidal**. A small popup opens with a *"Open Tidal →"* button.
4. Click *"Open Tidal →"* — your Tidal verification page opens in a separate tab. Log in / grant access until Tidal says **"Device linked"**.
5. Come back to the popup window and click *"I've Authorized"*. The popup closes automatically; the settings page populates the hidden token fields.
6. Click **Save**.

<details>
<summary>Why the extra "I've Authorized" click?</summary>

Tidal's device-code OAuth flow doesn't redirect back to Lidarr after you authorize — its "Device linked" page is the end of the road on Tidal's side. The intermediate popup acts as the bridge so Lidarr knows when you're done.
</details>

#### Setting Up the Tidal Download Client

1. `Settings -> Download Clients`, click `+` to add.
2. Select `Tidal` from the list.
3. Set the **Download Path** Lidarr should monitor.
4. On the same page, tick **Extract FLAC From M4A**. Tidal serves lossless as FLAC inside an M4A container, which Lidarr reads as AAC; this unwraps it into a `.flac`. **Re-encode AAC Into MP3** is optional. Both need ffmpeg: set the **FFmpeg Path** in `Settings -> Metadata` → **FFmpeg & Post-Processing**. They apply from the next download, with no restart. If you set them in **FFmpeg & Post-Processing** before 1.28, the first start after updating moves your choice here.
5. **Profiles → Delay Profiles**: tick **Tidal** on the default profile so Lidarr will grab from it.

#### Notes & Troubleshooting

* The post-processing pipeline (corrupt-file scan + pre-import tagging) runs on Tidal downloads, just like Deezer and Slskd.
* If searches start returning errors that mention `countryCode parameter missing`, that's Tidal's confusing way of saying your session expired. Sleezer detects this and forces a refresh; if that fails, re-authenticate via the indexer settings.
* **Your storefront is the usual explanation.** After authenticating, the indexer shows an **Account Storefront** field (under Advanced) — the two-letter country Tidal licenses your account against. Testing the indexer logs it too. Download failures now name it directly: `may not be licensed lossless in AU`, or `may not be licensed in AU, or may have been removed`.
  Tidal licenses music per country, and the country belongs to your account. What's available is what Tidal offers in that country.
* A Tidal download failing with `Tidal returned codec 'MP4A' ... despite a LOSSLESS request` is expected — the grab is failed deliberately so Lidarr re-picks another source instead of importing AAC into a Lossless bucket.
  <details>
  <summary>Why this happens</summary>

  Tidal can answer a lossless request with AAC and no error at all: for a track not licensed for lossless playback in your storefront, or for every track when it caps what the client behind Sleezer's login may play. Sleezer reads the delivered codec rather than trusting the request. If every Tidal download fails this way, or with `refusing playback to Sleezer's login`, Tidal has likely changed what that client may play; check for a Sleezer update.
  </details>
* **Playback Client ID / Secret** (indexer, Advanced): leave blank to refresh logins under Tidal's Android client, which is what plays lossless. If that refresh fails, Sleezer keeps the saved token and tries again 10 minutes later, so until it succeeds lossless playback isn't guaranteed. If Tidal stops letting that client play, another one can be set here without waiting for a Sleezer release.
* Various Artists, Soundtracks, and Cast Recordings are recognised explicitly so they actually return search hits.
* Tidal music videos and Dolby Atmos tracks are not supported in this release.
* Tidal does not expose a public RSS / new-release feed, so RSS sync is disabled at the indexer level.

### Qobuz Setup 🎼

Sleezer talks to Qobuz directly using a vendored fork of `QobuzApiSharp`. Qobuz serves **native `.flac`** — there is no DASH/M4A container to unwrap and no FFmpeg step, which makes it the cleanest-provenance source in this plugin.

> ⚠️ A paid Qobuz subscription is required. Qobuz refuses even *search* without a valid user token, and Studio/Sublime tiers are what unlock 24-bit hi-res. Sleezer will not bypass entitlement checks.

#### Setting Up the Qobuz Indexer

1. **Settings → Indexers → Add**.
2. In the modal, select `Qobuz` (under **Other** at the bottom).
3. Fill in **User ID** and **User Auth Token**. Open [play.qobuz.com](https://play.qobuz.com),
   log in, then in DevTools → **Console** run:

   ```js
   JSON.parse(localStorage.localuser).id            // User ID
   copy(JSON.parse(localStorage.localuser).token)   // token, straight to your clipboard
   ```

   The `X-User-Auth-Token` request header carries the same value, but only on
   `api.qobuz.com` calls — an idle player makes none, so the Network tab looks empty
   until you click something in the player.
4. Leave **App ID** and **App Secret** blank. Sleezer reads the current pair from Qobuz's web player at runtime, so it survives Qobuz rotating them.
5. Save. The indexer test logs the storefront your account resolves to — see the region note below.

> Email + MD5 password is accepted as an alternative, but **it can only search**. Qobuz refuses `getFileUrl` on email/password sessions, so downloads fail. Use the token.

#### Setting Up the Qobuz Download Client

1. **Settings → Download Clients → Add**.
2. Select `Qobuz` from the list.
3. Set **Download Path** to a directory Lidarr can read.
4. **Profiles → Delay Profiles**: tick **Qobuz** on the default profile so Lidarr will grab from it.

#### Qobuz Import Lists (optional)

Three lists reuse the indexer's session, so add and save the indexer first — they have no credentials of their own.

* **Qobuz Favourite Albums** — the albums you've favourited, imported as albums.
* **Qobuz Favourite Artists** — the artists you've favourited.
* **Qobuz Playlist** — one or more playlists by ID (the number at the end of a playlist URL); imports the album behind each track.

**Settings → Import Lists → Add**, pick one, set a Monitor / Quality Profile / Root Folder as usual.

#### Notes

* Each album is offered at up to four qualities — `MP3 320kbps`, `FLAC Lossless`, `FLAC 24bit 96kHz`, `FLAC 24bit 192kHz`. Your Lidarr quality profile picks.
* **Region.** Qobuz licenses per territory. An album missing from search is usually not licensed in your account's storefront rather than a bug — the indexer test logs which storefront that is. A failed grab says so explicitly.
* With **Whole Albums Only** (a [Download Rule](#download-rules--lyrics-), on by default) a download that can't get every track fails as a whole, so Lidarr retries or picks another release instead of importing a gap-toothed album.
* The post-processing pipeline (corrupt-file scan + pre-import tagging) runs on Qobuz downloads — pick **Qobuz** in the corrupt-scan picker on **FFmpeg & Post-Processing** and the tagging picker on **Sleezer Download Rules**.
* Qobuz supplies no lyrics; enable the **Lyrics** entry with **Use LRCLIB** if you want them.
* Results are checked against MusicBrainz under **Strict Matching**, one of the shared [Download Rules](#download-rules--lyrics-).

### Bandcamp Setup 🏕️

Bandcamp only ever surfaces **music you have already bought**. It searches your own purchase history, so it fills gaps nothing else can — Bandcamp-exclusive releases are frequently absent from every other source in this plugin.

> ⚠️ Nothing here downloads music you do not own. If it is not in your Bandcamp collection, it will not appear in search results.

#### Setting Up the Bandcamp Indexer

1. **Settings → Indexers → Add**.
2. Select `Bandcamp` (under **Other** at the bottom).
3. Paste your `identity` cookie into **Session Cookies**: log in at bandcamp.com, open DevTools → **Application** → Cookies → `https://bandcamp.com`, and copy the value of `identity`.
4. **Test**, then **Save**.

#### Setting Up the Bandcamp Download Client

1. **Settings → Download Clients → Add**, select `Bandcamp`.
2. Same `identity` cookie, and a **Download Path** Lidarr can write to.
3. **Profiles → Delay Profiles**: tick **Bandcamp** on the default profile.

#### Notes

* Bandcamp serves whatever format you request per purchase — FLAC where the artist provided it, and often 24-bit.
* Downloads arrive as a ZIP for multi-track releases; the client extracts it and normalises file permissions, which matters on Unraid where Lidarr runs as `99:100`.
* The `identity` cookie expires. When searches suddenly return nothing, re-copy it.
* Bandcamp is not a streaming catalogue — there is no RSS feed and no way to discover releases you have not purchased.
* Results are checked against MusicBrainz under **Strict Matching**, one of the shared [Download Rules](#download-rules--lyrics-).

### Soulseek (Slskd) Setup 🐟

Sleezer includes both the Slskd indexer and download client, so Lidarr can search Soulseek and grab results through your existing Slskd instance.

#### Setting Up the Slskd Indexer

1. Navigate to `Settings -> Indexers` and click **Add**.
2. Select `Slskd` from the list.
3. Configure:
   * **URL**: the URL of your Slskd instance (e.g. `http://localhost:5030`).
   * **API Key**: from Slskd's Options panel.
   * **Include Only Audio Files**: enable to filter search results.

#### Setting Up the Slskd Download Client

1. Go to `Settings -> Download Clients` and click **Add**.
2. Select `Slskd` from the list.
3. The client uses the Slskd indexer's URL and API key, so there is nothing to enter twice. With more than one Slskd indexer, pick the one it uses under **Indexer**.
4. The download path is fetched from Slskd automatically; if it doesn't match the host view, use **Remote Path** mappings.

#### Matching & Retry Behaviour

A few Slskd behaviours worth knowing, all born from live-log audits of real-world failure modes:

* **Remix/variant qualifiers are hard boundaries.** A folder named `Song (Artist Remix)` will never match a search for the plain `Song`, and vice versa — same for `rework`, `bootleg`, `VIP`, `edit`, `instrumental`, `acapella`, and `karaoke`. Two releases that each *name* a remixer only match when those names agree; a generic qualifier (`Remixes` with nobody named) matches any remix release. Deluxe/remastered editions are unaffected. A folder named after the artist is never read as a qualifier, so an artist called `Live` is not a live version.
* **A multi-disc album is one result.** `Album\CD1` + `Album\CD2` subfolders always fold into `Album`, with any tracks in `Album` itself. Folders like `Album (CD1)` + `Album (CD2)` and named discs like `CD1 - Mixed by …` + `CD2 - …` are grouped too, when every disc from 1 up is there. One of those found alone, or next to other audio that may be another edition (a plain `Album` folder, or tracks in the album folder itself), stays a result of its own. So does a named disc whose name carries a version (`CD1 - Instrumentals`), so the remix check still sees it.
* **When a share never names the artist, a single's title must come with its length.** A share names the artist when a folder, or a file name holding one of the release's track titles, gives the artist's name or one of its Lidarr aliases (4 or more characters, as whole words or run together, as "SaltRoad" for "Salt Road", outside the album's and the tracks' titles; a credit in a title's brackets, as "(Salt Road Remix)", counts). A name made only of words like "the" and "a", as "The The", counts as a whole part of a folder or file name between spaced dashes (" - "), brackets or commas, but never as a one-letter index folder (`Music\A\`); in a file name whose track has that same title, it must appear twice. One that doesn't can still match when its file names hold the release's track titles. When those titles only repeat the album's name, as a single's own title does, the file matched to each title must also be within 3 seconds of that track; without a length for that file and its track, the check fails. Other files in the share are not checked.
* **A self-titled album needs a folder of its own name.** Every folder of an artist names a self-titled album, so for an album whose name lies inside the artist's (`Salt Road` or `Road` by Salt Road) only the album's own folder counts, and only when nothing but the album's name is left beside the artist's name (spaced, joined as `SaltRoad`, or as a Windows share stores it, `K_O` for `K>O`) and years: `Salt Road - Salt Road (2001)` and `1999 - Salt Road` name `Salt Road`, and `Salt Road - Road` names `Road`; `Salt Road - Glass Harbour`, `Salt Road\Glass Harbour` and `Salt Road (Greatest Hits)` name neither, and `Salt Road - Road Trip` does not name `Road`. Any other folder, `Salt Road (Deluxe Edition)` included, can still match when its file names hold the release's track titles.
* **Recently-failed sources sit out automatic searches on an escalating clock.** When a download fails ("File not shared.", remote cancel), that release is excluded from automatic grabs — one hour after a first failure, six after a second, a full day from the third — so a transiently busy peer retries quickly while a dead share stops being hammered. Interactive search still shows everything — a manual re-grab is deliberate.
* **Failed grabs retry cleanly.** A re-grab after a failure tracks under a fresh download id, so a completed retry imports instead of being silently ignored by Lidarr's tracked-download cache (which permanently remembers the failed id until a restart).
* **Downloads survive Lidarr restarts.** In-flight and completed Slskd transfers re-attach to their grabs after a restart — including multi-disc and retried grabs — so nothing sits finished in Slskd, invisible to Lidarr.
* **Empty download folders are pruned automatically.** Once an import moves the files out (or a download is abandoned), the leftover empty folder is swept away — the gap that neither Slskd's file-retention (which deletes files, never their empty parent directories) nor a missed per-item cleanup (a Lidarr restart, a failed import) covers. It only ever removes folders that are *provably* empty, so nothing holding data is touched. For Slskd this is gated on the **Clean Stale Directories** client option; **Deezer, Tidal and Qobuz do the same sweep** on their own download paths.

### Web Clients 📻

Sleezer ships a **SubSonic** indexer and download client, inherited from Tubifarry. It is generic: any server that implements the [Subsonic API](https://www.subsonic.org/pages/api.jsp), such as your own music server, should plug in without modification.

Lucida, DABMusic and T2Tunes have been removed. Delete any Lucida, DABMusic or TripleTriple indexer and download-client entries left in Lidarr after upgrading.

Its results are checked against MusicBrainz under **Strict Matching**, one of the shared [Download Rules](#download-rules--lyrics-). The download client uses the SubSonic indexer's server and login; if you have more than one SubSonic indexer, pick it under **Indexer**.

### FFmpeg 🎛️

The **FFmpeg & Post-Processing** entry (the component formerly known as "Codec Tinker" in Tubifarry) does two jobs. It converts imported audio files between formats: you can set default rules (e.g. "convert all WAV to FLAC", "convert 24-bit FLAC to 16-bit") or per-artist overrides. Its **FFmpeg Path** also serves everything else that runs ffmpeg: the corrupt-file scan described in the next section and the Tidal download client's M4A options.

**FFmpeg Path** is required either way. It is the only place Sleezer installs ffmpeg: saving the entry installs it there if it is missing. Conversion and the corrupt scan's decode check use the newest ffmpeg Sleezer can find in that path, `$FFMPEG` or the host `PATH`, so a newer system ffmpeg is used over the downloaded copy.

> ⚠️ **Scope note — FFmpeg conversion applies to every track Lidarr imports, not just Sleezer's downloads.** FFmpeg is registered as a Lidarr *Metadata Consumer*, which Lidarr invokes for every imported track regardless of source. Enable it and your torrent, Usenet, and manual imports will also be converted according to the rules you configure. If you only want Sleezer's Deezer/Tidal/Qobuz/Slskd downloads affected, leave the provider disabled — the corrupt scan and Tidal's M4A options do **not** require it to be enabled.

#### How to Enable Conversion

1. Go to `Settings -> Metadata` in Lidarr.
2. Open **FFmpeg & Post-Processing** (the MetadataConsumer).
3. Toggle the switch to enable. The switch only controls conversion; the corrupt scan runs from its picker either way.

#### Conversion targets and bitrates

The **Target Format** dropdown offers four targets: **AAC, MP3, Opus, FLAC**. Custom rules (below) can additionally target **ALAC, WAV, Vorbis/OGG, AIFF, AMR, WMA**.

For lossy targets you may specify a bitrate in kbps, rounded to the nearest standard step (`32, 64, 96, 128, 160, 192, 256, 320, 384, 448, 510`). A custom rule with a bitrate outside the format's range can't be saved; an artist tag's is clamped to the range:

| Target | Default | Min | Max |
|--------|--------:|----:|----:|
| Opus   | 256 | 32 | 510 |
| MP3    | 320 | 64 | 320 |
| AAC    | 256 | 64 | 320 |
| Vorbis | 224 | 64 | 500 |
| WMA    | 192 | 48 | 320 |
| AMR    | 12  | 5  | 12  |

Without a bitrate, a lossy target uses the default. A lossy source below the default is converted at its own bitrate, and one whose bitrate can't be read, or is below the target's minimum, is left as it is.

Encoding is VBR by default; append `:cbr` to force constant bitrate. Lossless targets take an optional **bit depth** instead of a bitrate: `16` or `24` for FLAC and ALAC, `16`, `24` or `32` for WAV and AIFF. Without one, the file keeps its bit depth where the target can write it: FLAC and ALAC write only 16 or 24-bit, so a file of another depth comes out as one of those. A WAV or AIFF target leaves a file as it is when it can't keep its bit depth: 8-bit, 64-bit float, or unreadable. A lossless target keeps the sample rate unless the rule names a lower one. A file that already has a lossless rule's format, bit depth and sample rate is left as it is. A file that takes ffprobe over 60 seconds to read is left as it is. A conversion still running after 10 minutes plus twice the track's length is stopped and the file left unconverted; a track of unknown length gets 130 minutes, and one over 12 hours counts as 12.

#### Custom Conversion Rules

A two-column list. The **Key** is the file you want to match; the **Value** is what to turn it into. One row = one rule. (There's no arrow to type — Lidarr's `source -> target` hint just shows which column is which.)

| Key — match these files | Value — convert them to | Result |
|-------------------------|-------------------------|--------|
| `wav` | `flac` | every WAV → FLAC |
| `all` | `alac` | every lossless file → ALAC; lossy files are left as they are |
| `aac>=256` | `mp3:256` | AAC at 256k or higher → 256k MP3 |
| `flac:24` | `flac:16` | 24-bit FLAC → 16-bit FLAC |
| `flac:24:>48000` | `flac:16:44100` | 24-bit or above-48 kHz FLAC → 16-bit 44.1 kHz FLAC |
| `lossy` | `opus:192:cbr` | any lossy file at 192k or higher → 192k CBR Opus |

**What you can put in the Key:**
* A format — `flac`, `mp3`, `aac`, `wav`, … — or a group: `all`, `lossy`, `lossless`. `ogg` matches Vorbis files, and `mp4` and `m4a` match AAC. An `.ogg`, `.m4a` or `.mp4` file counts as the codec inside it, so FLAC in Ogg is `flac`, and one whose codec can't be identified is left as it is.
* Optionally, a filter on a single format: the bitrate of a lossy one (`mp3>=256`, `aac<128`, `opus=192`) or the bit depth of a lossless one (`flac:24`, `flac>16`, `wav<=16`). A value of 8000 or more filters on the sample rate instead, for either kind (`flac:>48000`, `mp3:44100`). Operators: `:` (the same as `=`), `=  !=  <  <=  >  >=`. Groups (`all`/`lossy`/`lossless`) can't take a filter.
* Several filters, each after a `:`, match a file when any one of them does: `flac:24:>48000` is a 24-bit FLAC or one above 48 kHz.

**What you can put in the Value:**
* A target format, optionally followed by a quality:
  * lossy target → bitrate in kbps: `mp3:320`, `opus:192`
  * lossless target → bit depth (`16`/`24`, WAV and AIFF also `32`): `flac:24`
  * lossless target → a sample rate, after the bit depth or alone: `flac:16:44100`, `flac:44100`. One of 44100, 48000, 88200, 96000, 176400 or 192000. A file below it keeps its own, so a 44.1 kHz file is never raised to 48 kHz. A file whose sample rate can't be read is left as it is.
* Add `:cbr` to a lossy target to force constant bitrate: `opus:192:cbr`.

**No-upscaling rules.** Sleezer skips any rule that would fake quality the source doesn't have. There are three separate checks:

| Check | Blocked example | Allowed example |
|-------|-----------------|-----------------|
| **Lossy → lossless** — a lossy file already threw data away, so re-wrapping it as FLAC/WAV/ALAC just wastes space | `mp3` → `flac` | `mp3` → `aac:256` (lossy → lossy) |
| **Bitrate upscaling** — *lossy → lossy only*; the target bitrate can't be higher than the source's | `aac<128` → `mp3:256` | `aac>=256` → `mp3:192` (same or lower) |
| **Bit-depth upscaling** — *lossless → lossless only*; the target bit-depth can't be higher than the source's | `flac:16` → `flac:24` | `flac:24` → `flac:16` (same or lower) |

The bitrate check and Key filters round a lossy file's bitrate to the nearest of 32, 64, 96, 128, 160, 192, 256, 320, 384, 448 and 510k first, so a 245k VBR MP3 counts as 256k.

The bitrate check **only** compares a lossy source against a lossy target. A lossless source (FLAC, WAV, ALAC) has no bitrate to exceed, so converting it to a lossy format is allowed at **any** bitrate the target supports — e.g. **FLAC → Opus** accepts the full 32–510k range.

#### Per-artist tags

Add a Lidarr **Tag** to an artist to override the rules above for everything by that artist:

* `opus-192`, `flac`, `mp3-320` — format with an optional `-bitrate`.
* `no-conversion` — disable conversion for that artist entirely, whatever other tags it has.

Artist tags take precedence over Custom Conversion Rules.

#### Per-format toggles

If you'd rather not write rules, the **convert-MP3 / convert-AAC / convert-FLAC / convert-WAV / convert-Opus / convert-Other** checkboxes simply convert any incoming file of that format to the **Target Format**. They only apply when no custom rule and no artist tag already matched the track.

#### FFmpeg binary

Sleezer auto-downloads a static FFmpeg from [`chodeus/ffmpeg-static`](https://github.com/chodeus/ffmpeg-static) on first use (musl and glibc compatible, SHA-256 verified), then checks daily for updates. A newer FFmpeg already on PATH wins, and you can set the path explicitly. No macOS build is published — install via Homebrew and it'll be found on PATH.

### Corrupt File Scan & Pre-Import Tagging 🧼

The corrupt scan lives in the **FFmpeg & Post-Processing** entry because it decodes with its ffmpeg; pre-import tagging, which doesn't use ffmpeg, lives in **Sleezer Download Rules**. Neither needs its entry enabled. They run on **every Sleezer download client** — Deezer, Tidal, Qobuz, Bandcamp, Slskd and SubSonic — opt-in per client. Lidarr's own torrent and Usenet clients are untouched. Only the FFmpeg *conversion* provider (previous section) applies to imports from every source.

Each feature is opt-in via a chip-style picker: pick which Sleezer downloaders should get the treatment. An empty picker means the feature is off entirely. **Both pickers default empty** — nothing runs until you opt in.

#### Run Corrupt Scan On

When a download finishes, Sleezer checks each audio file's size and tags, then decodes it with FFmpeg to detect truncated or corrupt streams. If no ffmpeg can be found, only the size and tag checks run. If something's broken, the download is deleted and marked failed so Lidarr grabs a different release instead of importing a silent half-track.

Add the clients you want scanned — for example, just **Slskd** (where corrupt files from random peers are the whole reason this exists), or all of them if you want belt-and-braces.

#### Run Pre-Import Tagging On

Before Lidarr sees the finished folder, Sleezer reads each file's embedded tags, matches them to the intended Lidarr release via MusicBrainz metadata, and rewrites the file's tags to match. The goal is to make Lidarr's importer see exactly the album/track Lidarr asked for, not whatever the download source happened to name things.

Same picker pattern — add the clients you want tagged.

For **Single/EP** targets there's a title-driven fallback: Soulseek search results contain only the files that matched the query, so a single grabbed out of someone's full-album share arrives wearing that album's tags and can never pass album-level identification. When that happens, Sleezer matches the files to the release by *track title* instead (best score first) and tags the matches. Remix/variant qualifiers still refuse to cross-match — a `(… remix)` file never gets tagged as the original — and a file whose artist tag names someone else entirely is left untouched for Lidarr to judge.

**Verify Imports With Fingerprint** (Slskd download client, advanced) checks every file's AcoustID fingerprint against the recording Lidarr wants, and holds the download for manual import when a file is a different recording. If the album has **Automatically Switch Release** on (Lidarr's Edit Album) and the fingerprints show the download is another release of it (another label's or country's edition), it is tagged as that release instead of held. It needs fpcalc, AcoustID and **Slskd (Soulseek)** in **Run Pre-Import Tagging On**.

#### Featured artists

Store track titles often read `"Song Name (feat. Other Artist)"`, while MusicBrainz credits the featured artist and titles the track `"Song Name"`. Pre-import tagging always ignores bracketed featured-artist suffixes (`(feat. X)`, `[featuring Y]`, `{ft. Z}`) when it matches files to the release, so these titles no longer fall under Lidarr's 80% match threshold.

**Remove Featured Artists From Tags** is a separate style choice. With it on, after tagging Sleezer also removes those suffixes from the written Title/Artist/AlbumArtist tags and renames each file from its cleaned title.

Bare-text suffixes without brackets (`Foo feat. Bar`) are left alone to avoid false positives on track titles that legitimately contain the word "feat".

### Download Rules & Lyrics 📏

Settings that apply to every Sleezer source live in two entries under `Settings -> Metadata`.

**Sleezer Download Rules** always applies, whether or not the entry is enabled:

* **Whole Albums Only** (on by default) takes an album only when one source has all of it. Qobuz fails a download that skips a track, Deezer hides albums with a track it won't serve and never fills a missing FLAC track with MP3, and Slskd drops folders with fewer tracks than the release and singles pieced together from several folders. Turn it off to let each source complete an album from partial material.
* **Hide Albums This Account Can't Stream** (on by default) hides Qobuz and Tidal albums the store marks as not streamable for your account, usually licensing gaps in your country.
* **Strict Matching** (on by default) verifies every result against the MusicBrainz release: artist, title, and where the store reports them track count and total length must line up; remix, live, acoustic and extended variants are rejected unless the album itself is one; and a plain product is rejected when MusicBrainz holds no plain edition of that length. A failing result is not hidden — it reaches Lidarr carrying the reason, so automatic search skips it while interactive search shows why and still lets you grab it. Various Artists compilations are dropped outright, because two such library entries make Lidarr's artist lookup throw. The release-year check runs under the same setting.
* **Run Pre-Import Tagging On** and **Remove Featured Artists From Tags**, described [above](#run-pre-import-tagging-on).

**Lyrics**: enable the entry to use its options. **Save Synced Lyrics** writes an `.lrc` file beside each Deezer, Qobuz or Tidal track, and **Use LRCLIB** fetches lyrics from LRCLIB when the store has none (Qobuz has none of its own). Deezer and Tidal embed their own plain lyrics either way.

**Hide Clean Releases** stays on the Deezer indexer: Deezer is the only store that marks a release as clean.

Upgrading from an earlier Sleezer copies your existing per-source values into these entries once, on the first start. Where sources disagreed, the stricter value is kept and the Lidarr log names the sources that changed.

### Queue Cleaner 🧹

**Queue Cleaner** handles downloads that fail to import. When Lidarr can't import a grab (missing tracks, bad metadata, etc.), Queue Cleaner can rename files from their embedded tags, retry the import, blocklist the release, or just remove the files.

**Key options:**
* *Blocklist* — remove, blocklist, or both, for failed imports.
* *Rename* — auto-rename folders and tracks from embedded metadata.
* *Clean Imports* — rule-based: clean when tracks are missing, metadata is incomplete, or always.
* *Retry Finding Release* — auto-retry search if the import failed.

**Enable:** `Settings -> Connect`, add a new **Queue Cleaner** connection, configure.

### Search Sniper 🏹

**Search Sniper** staggers searches for missing albums so you don't hammer every indexer at once. Instead of running the wanted-list in one pass, it picks a few random albums at an interval and searches just those, tracking what's been tried recently.

You can also trigger it manually from the **Tasks** tab.

**Enable:** `Settings -> Metadata`, open **Search Sniper**, and configure:
* **Picks Per Interval** — how many items to search each cycle.
* **Min Refresh Interval** — how often to run.
* **Cache Type** — Memory or Permanent.
* **Cache Retention Time** — days to keep the cache.
* **Pause When Queued** — stop when the queue hits this size.
* **Search Options** — at least one of Missing albums / Missing tracks / Cutoff not met.

### Custom Metadata Sources 🧩

Sleezer can fetch artist and album metadata from **Discogs**, **Deezer**, and **Last.fm** in addition to MusicBrainz. These fill gaps when MusicBrainz is incomplete — cover art, additional artist bios, etc. The **MetaMix** layer combines them intelligently.

**Enable a single source:**

1. `Settings -> Metadata`, open the source you want (Discogs, Deezer, Last.fm).
2. Toggle on.
3. Configure **User Agent**, **API Key**, caching mode, cache directory.

**Enable MetaMix:**

1. `Settings -> Metadata`, open **MetaMix**.
2. **Priority Rules** — hierarchy among sources (lower number = higher priority).
3. **Dynamic Threshold** — how willing MetaMix is to use lower-priority sources.
4. **Multi-Source Population** — missing fields from the primary get filled in from secondary sources.

Best results come with artists that are linked across multiple metadata systems, which is typically the case on MusicBrainz.

Last.fm gives no artist aliases, so an artist from Last.fm has none: its similar artists are not stored as aliases, where searches and download checks would take them for the artist. An artist added from Last.fm before v1.40.6 keeps them until a refresh replaces its details from Last.fm (**Refresh & Scan** on the artist's page starts one).

### Similar Artists 🧷

**Similar Artists** lets you discover related artists via Last.fm's recommendation data, right inside Lidarr's search. Prefix an artist search with `~` and you get back a list of recommendations ready to add.

**Enable:** `Settings -> Metadata`, enable these three:
* **Similar Artists** — enter your Last.fm API key.
* **Lidarr Default** — required for normal searches.
* **MetaMix** — coordinates the search flow.

**Examples:**
* `similar:<artist name>`
* `~<MusicBrainz artist ID>`

## Troubleshooting 🛠️

* **Deezer downloads fail / 403s** — rotate the ARL. Single-ARL bans are the most common cause.
* **Health warning: a Qobuz or Deezer account can no longer stream** — the account on an enabled indexer has no paid plan any more. Qobuz then serves 30-second samples, and Deezer downloads fail at 320 kbps and FLAC. Renew the plan, or turn the indexer off.
* **Slskd download path permissions** — Lidarr needs read/write on the Slskd download folder. For Docker, check volume mounts and PUID/PGID.
* **FFmpeg issues** — make sure FFmpeg is on PATH, or set its location explicitly in FFmpeg settings. If it's still failing, enable Lidarr's Trace logging and look for the full ffmpeg command line in the log.
* **Metadata not being added** — confirm your files are in a supported format. If you're using FFmpeg conversion, check the output format is one Lidarr accepts (AAC in MP4, FLAC, MP3, Opus, ALAC).
* **"X% match" import failure on Deezer** — make sure pre-import tagging is on for that client (see above). Matching ignores bracketed `(feat. X)` suffixes, which was the single biggest cause of Deezer titles failing Lidarr's 80% matcher.
* **"Unable to import automatically, found multiple artists"** — two artists in your library reduce to the same name once Lidarr strips case, punctuation and the disambiguation comment, so it can't pick one from the folder name. Lidarr on its own stops there and leaves the download stuck in the queue. Sleezer leaves the artist unresolved instead, so a matching grab-history record (Lidarr keeps one for everything it grabbed) can pick the artist.
* **No release found** — confirm the indexer is enabled in Delay Profiles (the wrench icon on each profile).

Enable **Debug** log level in `Settings -> General` if you're filing an issue — Sleezer logs the request/response lifecycle at Debug and ARL/API-key values are redacted.

## Credits 🙌

* **[TrevTV](https://github.com/TrevTV)** — [Lidarr.Plugin.Deezer](https://github.com/TrevTV/Lidarr.Plugin.Deezer) and [DeezNET](https://github.com/TrevTV/DeezNET), which power the Deezer integration, and [Lidarr.Plugin.Tidal](https://github.com/TrevTV/Lidarr.Plugin.Tidal), whose `TidalSharp` library the Tidal client is built on.
* **[TypNull](https://github.com/TypNull)** — [Tubifarry](https://github.com/TypNull/Tubifarry): Slskd, the web clients, the FFmpeg pipeline, Queue Cleaner, Search Sniper, Playlist Export, the ListenBrainz and Last.fm Recommendation import lists, custom metadata sources and Similar Artists.
* **[DaveBinM](https://github.com/DaveBinM)** — [Lidarr.Plugin.Qobuz](https://github.com/DaveBinM/Lidarr.Plugin.Qobuz) (originally TrevTV's) and [QobuzApiSharp](https://github.com/DaveBinM/QobuzApiSharp) (originally [DJDoubleD](https://github.com/DJDoubleD)'s), which the Qobuz client is ported from.
* **[jtstothard](https://github.com/jtstothard)** — [lidarr-plugin-bandcamp](https://github.com/jtstothard/lidarr-plugin-bandcamp), which the Bandcamp client is ported from.

Bundled libraries are listed in [NOTICE](NOTICE). Bugs originating upstream are best filed on the upstream tracker; anything about Sleezer's integration belongs on the [Sleezer issue tracker](https://github.com/chodeus/sleezer/issues).

## Contributing 🤝

Open an issue or PR on the [GitHub repo](https://github.com/chodeus/sleezer). [CONTRIBUTING.md](CONTRIBUTING.md) says where a change goes and what it needs.

## License 📄

**GPL-3.0**, required because Sleezer bundles [DeezNET](https://github.com/TrevTV/DeezNET). See [LICENSE](LICENSE) and [NOTICE](NOTICE).

