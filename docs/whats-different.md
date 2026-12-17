# What Sleezer changes

Sleezer started as a merge of the plugins listed under [Credits](../README.md#credits-). This page lists what it does differently from them. Fixes Sleezer ported back from Tubifarry, and features Tubifarry has too, aren't listed.

## Sources

| Source | Started from | What Sleezer adds |
|---|---|---|
| Deezer | Lidarr.Plugin.Deezer | Own downloader: DeezNET's decoder left junk bytes on nearly every track. Queue survives restarts. Albums with a track blocked in your country are hidden at search, not failed mid-download. Dropped connections, stalls and rate limits retried. ISRC, copyright and composers tagged. |
| Tidal | Lidarr.Plugin.Tidal | One-click device login, with tokens kept in Lidarr's settings instead of a file. Catches Tidal quietly sending AAC instead of lossless, or a 30-second preview. Failures name your account's country. |
| Qobuz | Lidarr.Plugin.Qobuz | A rotated app secret is picked up without a restart. Credentials kept out of logs. Preview-only tracks skipped. Import lists fixed. |
| Bandcamp | lidarr-plugin-bandcamp | Largely rewritten. Fixes a security hole and multi-GB archives loaded into memory. |
| Soulseek | Tubifarry | See [Soulseek search](#soulseek-search) and [Downloads and imports](#downloads-and-imports). |
| Web clients | Tubifarry | Lucida, DABmusic and T2Tunes removed. SubSonic gets scanning and tagging. |

## Soulseek search

| Before | Sleezer |
|---|---|
| Unicode punctuation kept in the first query, and fallback queries cut the last letter off longer words | Punctuation normalised, whole words kept, and words split at apostrophes as peers index them |
| A release whose download just failed only ranked lower | That release skips automatic searches for 1 h, then 6 h, then 24 h |
| A folder not naming the artist only ranked lower, so another artist's song of the same name could be grabbed | It needs the release's track titles in its file names; when they only repeat the album's name, the matched files' lengths within 3 s too, unless a folder or one of those file names names one of the artist's aliases (4+ characters, whole words or run together, outside the album's and the tracks' titles, or in a title's brackets as a credit) |
| A self-titled album (or one named inside the artist's name) matched any folder naming the artist, so another album was grabbed under its title | Only the album's own folder names it, when nothing but the album's name is left beside the artist's name and years (`Salt Road - Salt Road (2001)`); any other folder, `Salt Road (Deluxe Edition)` included, needs the release's track titles in its file names |
| An artist named only in words like "the" and "a" (The The) was never found in a folder or file name, so its single from a share with no file lengths was refused | Found as a whole part of a folder or file name between spaced dashes, brackets or commas, never as a one-letter index folder |
| A folder could be checked by its track count only | Optional Match Release Tracks: one file per track, every matchable title in a file name, lengths within 8 s |
| A multi-disc album whose disc folders carry names (`CD2 - Saturday`) was split into one result per disc, each too short to grab | Named disc folders of one album are one result when discs 1 to N are all there and no name carries a version (`CD1 - Instrumentals`) |
| A folder of mixed codecs was advertised as its majority codec | A release claims a codec only when every file agrees; a mixed folder is judged codec by codec |
| Soulseek results ended in `[WEB]` when the folder named no source, scoring like a store download | Optional `[Soulseek]` title label and `SOURCE=soulseek` tag, for custom formats |
| A peer's private-chat check went unanswered | Answered, once per peer every 12 hours (Answer Peer Challenges) |

## Store search and titles

Store search covers Deezer, Qobuz, Tidal and Bandcamp.

| Before | Sleezer |
|---|---|
| Whatever the store ranked first was grabbed | Checked against MusicBrainz: artist, title, track count, length |
| Remix, live or extended versions could stand in for the album | Never cross-matched; a folder named after the artist (`Live`) is no live version |
| Reissues and same-titled albums confused | Year checked against every official release and the artist's other albums |
| `Album (Remixes)` read by Lidarr as the wrong album | Titles built so Lidarr maps them to the searched album |
| Rejections hidden | The reason shows in interactive search, and you can still grab it |
| Upgrades grabbed different recordings (radio edits, piano versions) | Rejected before download |
| No way to prefer a store grab over Soulseek | Store releases carry Lidarr's Internal indexer flag: score it with an Indexer Flag custom format. Files already on disk don't have it, so keep "Upgrade until" at or below their score, or Lidarr grabs them again |

## Downloads and imports

| Before | Sleezer |
|---|---|
| Corrupt downloads imported as-is | Files decoded first, with each frame's checksum checked and a FLAC cut short of its header's length caught; bad downloads re-searched (opt-in per client) |
| Tags left as the source named them | Retagged to the release Lidarr asked for (opt-in per client) |
| Store downloads matched to a CD release | Matched to the Digital Media release of the same length |
| Singles taken from full-album shares failed import | Matched by track title |
| Store titles with `(feat. X)` failed Lidarr's 80% match | Featured credits ignored when matching |
| Soulseek files trusted by name alone | Audio fingerprint (AcoustID) checked against the wanted recording: always for singles taken from full-album shares, optionally for every file. With every file checked and the album's Automatically Switch Release on, a download that is another release of it is tagged as that release instead of held |
| "Found multiple artists" stuck forever | Resolved from grab history |
| An album imported short when slskd refused a file or listed no transfer for it | Never imported short |
| Deezer and Tidal wrote to `<artist>/<album>`, so an album and its title single shared a folder | Each download gets its own folder |
| Empty folders left behind when a cleanup was missed (a restart, a failed import) | Swept automatically |
| No provenance | `SOURCE` tag with the store URL; `.cue` and `.log` files kept |
| Queue Cleaner's Remove deleted everything in the download folder, past the recycle bin | Removes through the download client, which deletes only the download's own files, matched by name and size |
| Queue Cleaner's Blocklist Only failed the download, so it was removed and searched again | Blocklists only; the item stays queued for a manual import |
| Queue Cleaner's Rename renamed only the first file | Renames every audio file, under the album's title |
| FFmpeg conversion probed each imported file, even with no rule set | With no rule set, no file is probed |
| A conversion to WAV wrote 16-bit 44.1 kHz, and to AIFF 16-bit, whatever the source | Keeps the bit depth and the sample rate unless the rule names lower ones |
| A rule for `ogg` or `mp4` files never matched one | Matches Vorbis and AAC files |
| An `.ogg` or `.mp4` file counted as Vorbis or AAC by its extension, and an `.m4a` as AAC when its codec couldn't be read, so FLAC or ALAC inside could be converted as a lossy file | Counted as the codec inside, and left as it is when that can't be identified |
| A rule converting to OGG couldn't take a bitrate or start from a lossy file, and `:cbr` on Vorbis was ignored | All three work |
| A lossy rule with no bitrate encoded at the format's default, so a 128k MP3 became a 256k Opus | A lower source bitrate is kept |
| An Opus file's bitrate couldn't be read, so a rule with a bitrate or a bitrate filter never converted one | Read from its audio |
| A file ffprobe stalled on held up every FFmpeg conversion after it | Left as it is after 60 seconds |
| An ffmpeg conversion that never finished held up every FFmpeg conversion after it | Stopped after 10 minutes plus twice the track's length (130 minutes when the length is unknown; a length over 12 hours counts as 12) |
| A failed FFmpeg conversion left its half-written `.converted` file beside the track, where Lidarr's disk scan reads it as another audio file | Deleted; kept only when the track is gone and it holds the only copy |

## Blocklist and failures

| Before | Sleezer |
|---|---|
| Removing a wrong store release blocked one quality | Blocks every quality of that album |
| A Qobuz album the account can't fully stream was retried at each quality | Blocked once, with the reason |

## FFmpeg and more

| Before | Sleezer |
|---|---|
| FFmpeg downloaded once, unchecked, never updated | Own static builds, SHA-256 checked, updated daily |
| Search Sniper's Cutoff Not Met ignored custom format scores | Counts them |
| The Deezer plugin had no account health check | A warning when a Deezer or Qobuz account can no longer stream |
| Deezer and Tidal plugins built for .NET 8 only | A `net10.0` build for Lidarr 4.0 as well |
| An artist from Last.fm took its similar artists as aliases | No aliases from Last.fm, so searches and checks don't take another artist for it (one added before v1.40.6 keeps them until a refresh replaces its details) |
| Credentials could end up in logs | Deezer ARL and Tidal/Qobuz tokens masked, so logs are safe to share |
