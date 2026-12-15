# SubTools 1.4.0-beta.1

Includes everything in 1.3.1.

## Two more places to find subtitles: SubDL and SubSource

Find subtitles can now search **SubDL** (subdl.com) and **SubSource** (subsource.net) as well as OpenSubtitles. Both have free API keys with far more than OpenSubtitles' 20 downloads a day, so far fewer videos have to wait for tomorrow.

- Make a free account on each site and copy its API key (SubDL: your account's API page; SubSource: Dashboard → API).
- On **Find subtitles → Accounts**, tick **Use SubDL** / **Use SubSource**, paste the key and click **🔑 Test key**. The test makes one search and uses no download.
- Each has its own **downloads a day** (SubDL 50, SubSource 200 to start with; 0 = no limit of SubTools' own), counted from midnight UTC. Today's counts are on the Order and quota tab and on the Run status.
- Their subtitles come as zips: the `.srt` for the movie or episode is taken out in memory. Season packs give the file named for the episode. RAR isn't supported.
- There are no hash matches on these sites: subtitles are found by IMDb/TMDb id (a show's id with the season and episode) and chosen by release name. Every download goes through the same checks as before (language, length, timing; moved to fit or rejected), and a rejected one is never downloaded again for that video.
- Both are **off** until you turn them on.

## The Account tab is now Accounts, with an order you set

- The tab lists the four sources: OpenSubtitles (its own account), SubDL, SubSource and Emby's subtitle downloaders. Each has its own on/off switch.
- **Order the sources are tried in**: move any source up or down with the arrows, Emby's downloaders included. For each video the first source that is on and has downloads left is asked; when it offers nothing usable, the next one is. The run log lists the order at the start.
- Emby's downloaders: only their **OpenSubtitles** downloads count against the daily limit on the Order and quota tab now. While SubDL or SubSource is on here, an Emby downloader for the same site is left out, so the same subtitle isn't offered twice (for example Emby's own SubDL downloader, when Emby releases it).

## Install

Pre-release: servers with *Update to beta versions* on get it at their next update check, or click **Install now** on the Updates tab.
