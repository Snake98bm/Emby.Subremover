# SubTools 1.3.1

Everything since 1.3.0, from the 1.3.1 betas. Same settings, history and backups: nothing to set up again.

## The plugin file is now Emby.SubTools.dll

The DLL in Emby's plugins folder was called `Emby.Subremover.dll`. From 1.3.1 it is **`Emby.SubTools.dll`**.

- **Updating from inside SubTools** (Updates tab, or the daily check) moves it over by itself: the new version goes in as `Emby.SubTools.dll` and the old file is set aside, so Emby loads the plugin only once.
- **Installing by hand:** download `Emby.SubTools.dll`, and delete `Emby.Subremover.dll` from the plugins folder.
- Releases carry the same file under both names for a while, because older updaters only look for `Emby.Subremover.dll`.
- **Two copies are never run.** If the plugins folder has a second copy of SubTools (the old `Emby.Subremover.dll` next to `Emby.SubTools.dll`), a red **BLOCKED** banner at the top of both pages names the file to delete, and no SubTools task runs until it's gone and Emby is restarted. An old **SubFinder** DLL gets a banner too, but doesn't block anything.

## A stopped run carries on where it stopped, at every step

Every step of a run saves as it goes (after each video, and at least every 30 seconds). After a Stop, an Emby restart or an update, the next run picks up at the same step and video, and with *...start it again when Emby starts* on (the default) it continues by itself a few minutes after Emby starts.

- Find subtitles (step 1) isn't done again once it finished, unless the run is continued the next day.
- Steps 4 and 5 (ads, timing) skip what they already did and cover every video of the run, also those checked before it was interrupted.

## Subtitle timing (step 5) is faster and can't hang

- Each video is read **once**: its audio and its built-in text subtitles come out of the same read (before, a video with built-in subtitles was read twice).
- In a run, step 5 measures **several videos at once** (*Videos measured at once*, default 4).
- A read that gives nothing for **10 minutes** is stopped and logged, and the run moves on.
- The log says how long each video's audio took to read; a read over 10 minutes is always logged.

## One timing button that follows the Test mode

On **Subtitle files**, *Scan run* and *Fix timing now* are one button. With **Test mode for steps 3 to 5** on it's **🔍 Check timing now** (measures, changes nothing, keeps a plan); off, it's **⏱ Fix timing now** (moves and deletes files that are off, each backed up first). Its tag says **TEST ONLY** or **FOR REAL**.

## Easier to read

- Tabs: **Run, Find subtitles, Remove subtitles, Subtitle files, OCR, Updates, Backups, Errors, Logs**. Updates has a tab of its own now (it was on the Run tab), and the update check task is called **Check for SubTools updates**.
- The Built-in subtitles summary is in plain sentences, and only names what is there.
- Long lists scroll in a short box instead of running down the page: Not found and Found on Find subtitles, Built-in subtitles, the ad text suggestions. On Not found, a long reason shows three lines; click it for the rest.
- The Errors history counts match what it shows: the "… (older lines removed)" note isn't counted as an entry any more.
- **Save** sits above each tab's Help. The log on the Logs tab has the same background as the Errors history.

Press **Ctrl+F5** once on the SubTools page after Emby restarts, so your browser loads the new page.

## Install

- **From 1.3.0 or a 1.3.1 beta:** it installs itself at the daily update check, or click **Install now** on the Updates tab.
- **By hand:** download `Emby.SubTools.dll` from this release, stop Emby, put it in the plugins folder (delete `Emby.Subremover.dll` if it's there), start Emby.
