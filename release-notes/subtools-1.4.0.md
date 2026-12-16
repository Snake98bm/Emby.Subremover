# SubTools 1.4.0

Everything since 1.3.1, from the 1.4.0 betas. Same settings, history and backups: nothing to set up again.

## Two more places to find subtitles: SubDL and SubSource

Find subtitles can now search **SubDL** (subdl.com) and **SubSource** (subsource.net) as well as OpenSubtitles. Both have free API keys with far more than OpenSubtitles' 20 downloads a day, so far fewer videos have to wait for tomorrow.

- Make a free account on each site and copy its API key (SubDL: your account's API page; SubSource: Dashboard → API).
- On **Find subtitles → Accounts**, tick **Use SubDL** / **Use SubSource**, paste the key and click **🔑 Test key**. The test makes one search and uses no download.
- Their subtitles come as zips: the `.srt` for the movie or episode is taken out in memory. Season packs give the file named for the episode. RAR isn't supported.
- No hash matches on these sites: subtitles are found by IMDb/TMDb id (a show's id with season and episode) and chosen by release name. Every download goes through the same checks as before (language, length, timing; moved to fit or rejected), and a rejected one is never downloaded again for that video.
- Both are **off** until you turn them on.

## The Accounts tab, with an order you set

- The Account tab is now **Accounts** and lists four sources: OpenSubtitles (its own account), SubDL, SubSource and Emby's subtitle downloaders, each with its own on/off switch.
- **Order the sources are tried in**: move any source up or down. For each video the first source that is on and has downloads left is asked; when it offers nothing usable, or what it gives fails the checks, the next one is. A video lands on **Not found** only after every source that is on was tried.
- Emby's downloaders: only their **OpenSubtitles** downloads count against the daily limit. While SubDL or SubSource is on here, an Emby downloader for the same site is left out, so the same subtitle isn't offered twice.
- Every API key and password box has a **👁** inside it that shows what you typed or pasted. It appears once something is typed: a saved key never comes back to the page.

## Download limits that fit the bigger accounts

- **New: Downloads per run** (Find subtitles → Settings, default 100). A run stops after this many downloads from all sources together; what's left waits for the next run that day. 0 = no limit.
- **OpenSubtitles (own account):** uses what OpenSubtitles says is left today, so a free or VIP account needs no setting.
- **SubDL: 100 a day.** Free keys download without the key, and SubDL limits those to 300 a day per internet address (not the 50 its key page shows). SubDL doesn't report them, so SubTools counts its own.
- **SubSource: 300 a day.** SubSource limits requests (7,200 a day), not downloads; SubTools also stops using it for the day once fewer than 200 requests are left.
- **Emby's downloaders:** 5 are kept unused for your own searches in Emby.
- Counts restart at midnight UTC. Help on the Accounts tab has a section *How the download limits work*, with an example; the README has a table.

## Smaller changes

- The Find subtitles status on the Run tab says where a setting lives (*Find subtitles → Settings tab*, *Find subtitles → Accounts tab*), and so do run-log warnings.
- No line above the **Save** button.

Press **Ctrl+F5** once on the SubTools page after Emby restarts, so your browser loads the new page.

## Install

- **From 1.3.x or a 1.4.0 beta:** it installs itself at the daily update check, or click **Install now** on the Updates tab.
- **By hand:** download `Emby.SubTools.dll` from this release, stop Emby, put it in the plugins folder (delete `Emby.Subremover.dll` if it's there), start Emby.
