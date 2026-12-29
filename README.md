# SubTools (Emby.Subremover)

**SubTools** is the new name of **SubRemover** (from 1.2.0). Only the name shown in Emby changed: it is the same plugin, with the same files, settings, backups and update channel, and it updates itself from this repository as before.

An Emby Server plugin that removes unwanted **embedded subtitle tracks** from your videos. You choose which languages to keep, and every other subtitle track is stripped out. Video and audio are copied untouched (no re-encoding).

It was inspired by the old *SubKiller* plugin, which no longer works on current Emby. This is a fresh rewrite against the Emby 4.9/4.10 plugin API.

## Features

- **Test mode (on by default)** – logs exactly what *would* change and touches nothing. Two switches, one for finding subtitles and one for everything that changes files; the Run tab shows on every step whether it only tests.
- **Steps side by side** (from 1.5) – a run has three queues that work at the same time: Find subtitles, video rewrites (remove tracks, OCR) and subtitle files (ads, then timing). A video goes on to its subtitle files as soon as its rewrite is done, so a slow timing read holds up only that queue. No two queues ever work on the same video, and *Heavy NAS jobs at once* (default 2) caps rewrites, OCR and audio reads together, so a network share isn't swamped. Turn *Run steps side by side* off for the old one-after-another order.
- **Safe replace** – writes a new file, then checks it has the same video and audio tracks, the expected subtitle tracks and the same length. If any check fails, the original stays untouched.
- **Backups** – the original is kept as `movie.mkv.subremover.bak` next to the video, or copied to a backup folder you choose. Old backups can be deleted automatically after a number of days. A video has one backup, of its true original: later changes keep it. When you replace a video with a new copy of the same name, the new copy gets its own backup and the earlier one is renamed (`….subremover.bak.older-…`) and stays on the restore list, marked as the backup of an earlier file. A backup on a drive or share that is offline is kept on the list, not forgotten. Old backups are deleted at the start and the end of each run, and a backup only comes off the list when its file is really gone (from 1.0.9). **Clean up old backup files** on the Backups tab does it on demand and also finds backup files on no list that earlier versions left behind in the libraries; it counts first, lists every file with its size and why it is on the list, and deletes after you confirm. From 1.0.10 the looking is done in the background and the last scan is kept with its date and time, so it is still there when you come back to the page, even after a restart.
- **Free space check** (from 1.0.8) – before a video is rewritten, SubRemover checks that its drive or share has room for the new file (the video's size and a little more), and the backup folder for the backup copy. A video without room is left unchanged, is not counted as failed, and is tried again in the next run; the run's status and log say how many waited.
- **Undo** – the **Restore originals from backups** button on the settings page lists every video that has a backup; select the ones to put back. The *Restore* scheduled task restores the videos matching *Only process paths containing* instead. Videos moved on the share, even a whole library, are found again by file name on the next run, and their backups and records follow them.
- **Stops retrying videos that keep failing** – a video that fails 2 runs in a row (you can change the number, or set 0 to never stop) is skipped, so it no longer uses up a place under *Max videos per run*. The **Errors** tab lists every failed video with the reason and each attempt linked to its run log, plus `subremover-failures.log` showing every failure, skip and retry. Tick videos to **Retry now** or **Retry on next run**. A video whose file changes is tried again by itself, and a run where nearly everything fails (a share or ffmpeg problem) doesn't count against the videos.
- **Test on a few files first** – *Max videos per run* and *Only process paths containing* let you try it on a single movie. Separate several titles with `;`, e.g. `My Movie (2020); My Show - S01E02`.
- Optional: extract kept text subtitles to `.srt` files that Emby picks up as external subtitles.
- OCR picture subtitles (PGS/DVD) into text files such as `Movie.pgs.eng.srt`, using the OCR built into Emby's own ffmpeg. The picture track stays in the video, and you choose whether an existing OCR file is kept or replaced. Tracks that also exist as text in the same language aren't OCR'd; extract the text one instead. Tesseract language data (about 4 MB per language) is downloaded the first time it's needed. Blu-ray (PGS) subtitles get proper end times (ffmpeg on its own leaves them on screen), and in English the usual misreads are fixed, such as "1" or "l" for "I", lost or misread brackets, and music notes. The OCR model setting picks Tesseract's fast model, its accurate (best) model, or both: both runs the two at the same time and keeps, line by line, the reading with fewer misread words, checked against a built-in English word list (12dicts, see THIRD-PARTY-NOTICES.txt).
- Default subtitle: when a video marks an SDH, CC or commentary track as the default, the flag moves to the regular track in the same language. Or choose a default subtitle language, and its regular track becomes the default whatever the video says. Up to two fallback languages can follow it (from 1.1.1): a video with no subtitle in the chosen language gets the default in the first fallback it has, e.g. Czech, then Slovak, then English. With none of them, the video decides. Optionally, the extracted or OCR file of the regular track is named `Movie.eng.default.srt` so Emby turns that one on.
- Optional: offer OCR in Emby's subtitle search. Search for subtitles on a video and pick "OCR of the built-in subtitles" to turn its picture track into a text file on demand.
- Optional: guess the language of text subtitles that have none set (from common words in the first 15 minutes, or the writing system). A guessed track is kept or removed like any other, and a kept one gets the language written into the video. Tracks that share a language are read too, to catch wrong language tags and untitled SDH copies. Or use the guesses only to name extracted files, leaving the video as it is.
- Optional: fix the timing of `.srt` files next to the videos. Each file is measured against the video's speech; one that's off by the same amount all the way through is moved, worse copies of a language can be deleted, and English files that are way off (more than 2 or 5 s at the start, middle or end) can be deleted even when they're the only one. Audio with no language tag can count as English for this. Every change is backed up first.
- The same timing check also covers the subtitle tracks built into the videos (on by default with timing fixes): each text track is measured against the speech and recorded as in sync, off by how much, or off in a way a shift can't fix, listed under *Built-in subtitles* on the Subtitle files tab. A track that's off by one amount gets a corrected `.srt` next to the video (unless a file in its language is already in sync); the video itself is never changed.
- When no subtitle of a language is in sync and a move can't fix the ones there (they drift, jump or don't match the speech), the timing check marks the video, and Find subtitles looks for that language again until it finds one that matches the speech (on by default; listed under *Off subtitles Find subtitles looks for again* on the Subtitle files tab). The off copy then goes by *delete an out-of-sync copy when another in the same language is in sync*.
- Optional: remove commentary tracks, remove SDH/CC/hearing-impaired tracks (only when a regular track in the same language stays, or always), keep forced tracks in any language, keep tracks with no language set.
- Optional: process new videos as Emby adds them. A few minutes after the last one arrives, one run checks just the new videos with your settings (Test mode included), so a whole season gets one run and one log.
- **Updates itself** (from 1.0.7) – once a day it checks this repository's [Releases](../../releases) for a newer version, downloads the DLL, checks its size, SHA-256, name and version, and puts it in place of the old one in Emby's `plugins` folder. It starts working when Emby restarts; turn on *restart Emby to finish an update when nothing is playing* to have SubRemover restart Emby once nobody is watching and no task is running. The **Updates** part of the **Run** tab shows the status and has **Check for updates now** and **Install now**. Turn *Install updates automatically* off to only be told about new versions. Versions before 1.0.7 don't have this: install 1.0.7 by hand once.
- Its own settings page with tabs (**Run**, **Remove subtitles**, **Subtitle files**, **OCR**, **Find subtitles**, **Backups**, **Errors**, **Logs**), each explaining its settings at the bottom: **Run now**, run status, a restore list and a log viewer (open a log in a new window or download it), plus an entry in the server sidebar's **Server** section (can be turned off).

## Find subtitles (was SubFinder)

From 1.3.0 SubTools also does what the SubFinder plugin did: for each movie and episode with no text subtitle in the languages you pick, it finds a matching `.srt` within the provider's daily download limit, checks it against the video (language, length, timing) and keeps it next to the video. It is the **Find subtitles** tab of the SubTools page, with its own tabs: Settings, Accounts, Matching, Order and quota, **Hash-matched** (the downloads by video hash that used to be on the Subtitle files tab), Found and Not found. Its logs are on the one **Logs** tab: pick **Find subtitles** under Tool.

From 1.4.0 it can search four sources, each with its own daily allowance, in the order set on the **Accounts** tab: its own OpenSubtitles account, **SubDL** (subdl.com) and **SubSource** (subsource.net) with your own free API keys, and Emby's subtitle downloaders. SubDL and SubSource are reached through their public APIs (subdl.com/api-doc, subsource.net/api-docs); the code is SubTools' own. Their subtitles come as zips: the `.srt` for the movie or episode is taken out in memory (season packs give the file named for the episode). RAR archives are opened the same way while **Allow RAR files** (Accounts tab, on by default) is on, with safety checks: nothing is written to disk or run; archives over 20 MB, split, password-protected or with more than 500 files are refused; hidden names and paths that climb out of their folder are passed over. Every download, from any source, must really be subtitle text: a file that starts like a program, script or archive, holds binary bytes, or has no timed lines is rejected whatever its name. RAR reading uses SharpCompress (MIT), merged into the plugin's one DLL.

**One run, in order (from 1.3.0-beta.3).** There is one run, started and stopped on the **Run** tab or scheduled under Scheduled Tasks → SubTools → *SubTools run*. It does every step that is ticked on the Run tab, in this order:

1. **Find subtitles** for videos that have none.
2. **Remove unwanted subtitle tracks** from videos. With this off no video is ever rewritten; the other steps still work.
3. **OCR** picture subtitles to text, as a **last resort**: only where no text subtitle file is there and step 1 found nothing. Finding is limited by the daily download limit, so a video Find subtitles hasn't reached yet waits, and its OCR waits with it (its log line says `ocr later`). OCR follows in the first run after Find subtitles gave up on the video (its Not found tab). No video waits for ever: once Find subtitles has gone through its whole list without an answer for it, OCR goes ahead. Forced subtitles never wait. Turn *...only as a last resort* off on the OCR tab to OCR straight away as before.
4. **Remove ads** from subtitle files.
5. **Fix subtitle file timing**. Steps 4 and 5 also cover the files the run just downloaded or made.

Every step looks at the same videos: the libraries ticked on the Run tab, narrowed by its path filter. There are three Test modes on the Run tab, all on until you turn them off, and each covers only its own steps: **Test mode for step 1** (nothing is downloaded), **Test mode for step 2** (no video is rewritten) and **Test mode for steps 3 to 5** (no OCR file is made and no subtitle file is changed). Every step's line shows TEST ONLY, FOR REAL or OFF as the boxes stand, the line under Run now sums it up, and the run's log says the same at its top. On a day when no SubTools run found subtitles, a run that only finds subtitles still starts by itself shortly before the limit resets (Find subtitles → Settings; it shows under Scheduled Tasks → SubTools → Find subtitles), so servers that don't schedule the full run keep working as before.

**Coming from SubFinder:** SubTools reads SubFinder's own files in Emby's plugin settings folder (`SubFinder.json` with its OpenSubtitles account, the download record and the Errors list), so it carries on where SubFinder left off with nothing to set up. While SubFinder 1.0.x is still installed it keeps running and SubTools' finder stays off, so the two never spend the same downloads. SubFinder 1.1.0 (which SubFinder installs by itself) steps aside for SubTools; uninstall SubFinder after that.

### How the download limits work

Before each run, SubTools works out how many downloads it may make from each source:

| Source | Daily allowance used | Why |
|---|---|---|
| Its own OpenSubtitles account | what OpenSubtitles says is left today | the site knows the account type (about 20 a day free, up to 1,000 VIP) and its reset time |
| SubDL | the number on the Accounts tab (default 50), less today's downloads | downloads carry the key, so they count towards its own limit (50 a day on a free key) |
| SubSource | the number on the Accounts tab (default 300), less today's downloads; none once fewer than 200 of its 7,200 requests a day are left | SubSource limits requests, not downloads |
| Emby's downloaders | Emby's daily limit (20) less every OpenSubtitles download made through Emby by SubTools today, less 5 kept for your own searches | Emby can't say what's left |

On top of that, **Downloads per run** (Settings tab, default 100) caps one run across all sources, because every download is checked against the video's speech, which takes a minute or two. What a run doesn't use is left for the next run that day. **Downloads to try per video** caps one video. A source that answers "used up" or "too many" isn't asked again in that run. The days are counted from midnight UTC.

## Hardlinks and seeding

Removing, tagging or re-flagging embedded subtitle tracks (removing tracks, writing a guessed or fixed language into the video, moving the default flag) **writes a new copy of the video** and puts it in place of the old one. That is how the file is changed safely, but it means:

- A video that is **hardlinked** (for example by Sonarr/Radarr to a torrent client's download folder) loses the link: the library gets the new file, the download folder keeps the old one, so the video takes up twice the space until one of them is deleted.
- A torrent still seeding the old file keeps seeding the old one; the new file can't be seeded, because its content is different.
- The backup copy (`.subremover.bak` or the backup folder) also takes up the video's size until it is deleted.

There is no setting that changes a video in place. To keep hardlinks, leave the video-changing options off (including *Make the regular subtitle track the default*, which is on by default, and *Default subtitle language*, left on Automatic) and use only what works on separate files: extracting subtitles to `.srt` files (without *remove the extracted tracks from the video*), OCR to files, *Mark the regular subtitle file as default*, guessing languages *only for files*, hash-matched downloads and the `.srt` timing and ad clean-up. Test mode's log shows which videos would be rewritten.

## Install

1. Download `Emby.SubTools.dll` from the [Releases](../../releases) page, or build it yourself (below; the build makes `Emby.Subremover.dll`, the same file under its old name). Releases still carry a copy named `Emby.Subremover.dll` for older versions' updaters. **Upgrading by hand from SubRemover or SubTools 1.3.1-beta.1 or older:** delete `Emby.Subremover.dll` from the plugins folder, so Emby doesn't load the plugin twice. An update from inside the plugin does that for you.
2. Stop Emby Server and copy the DLL into Emby's `plugins` folder. The default locations are:

   | System | Plugins folder |
   |---|---|
   | Windows | `%AppData%\Emby-Server\programdata\plugins` |
   | Linux | `/var/lib/emby/plugins` |
   | Docker (emby/embyserver, linuxserver/emby) | `/config/plugins` inside the container |

   If you installed Emby somewhere else, it's the `plugins` folder inside Emby's data folder (the one with `config`, `data` and `logs`).

   **Docker:** on the host, that's the `plugins` folder inside the folder you mapped to `/config`, e.g. `/docker/emby/config/plugins`. Stop the container first (`docker stop emby`), and give the DLL the same owner as the other files in that folder (your PUID/PGID). Or copy it straight into the container, using your container's name:

   ```bash
   docker cp Emby.SubTools.dll emby:/config/plugins/
   ```
3. Start Emby (Docker: `docker start emby`) and press **Ctrl+F5** in your browser so the menus reload.
4. Go to **Settings → Plugins → SubRemover** (or **SubRemover** in the **Server** section of the sidebar). On the **Run** tab pick your libraries and leave both **Test modes** on; on the **Remove subtitles** tab pick your languages, or click **Quick setup: English + no language**. Click **Save**.
5. Click **Run now**. The status on the **Run** tab shows progress, and its log appears on the **Logs** tab.
6. When the log looks right, turn the Test modes off (each covers only the steps in its name), set **Max videos to change per run** to a few, and run it again. Check those files in Emby before letting it do the rest.

The task is also under **Settings → Scheduled Tasks → SubRemover**, where you can give it a schedule. Each run writes its own `subremover-….txt` log in the folder SubTools-logs in Emby's plugin configurations folder; logs are kept for 30 days (setting **Keep run logs for (days)**), and the newest 30 are always kept. `subremover-failures.log` (Errors tab) is a single file kept to about 1 MB: when it grows past that, its oldest lines are removed.

## Build it yourself

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download). Then, in PowerShell from this folder:

```powershell
.\build.ps1            # build + run tests + make artifacts\Emby.Subremover-<version>.zip
.\build.ps1 test       # just run the tests
.\build.ps1 deploy -PluginsFolder "$env:APPDATA\Emby-Server\programdata\plugins"
```

`deploy` builds, runs the tests, and copies the plugin into Emby. It refuses to deploy if any test fails, and it first saves the installed DLL to a `subremover-backups` folder so you can go back.

### Tests with Emby's own ffmpeg

Most tests need nothing extra. Three tests run real ffmpeg on a tiny generated video. To enable them, copy `ffmpeg.exe`, `ffprobe.exe` and their DLLs from your Emby server's `system` folder into `tools\ffmpeg\` (git ignores that folder). Without them, those tests show as *skipped*.
