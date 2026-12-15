# SubTools 1.3.1-beta.1

Includes everything in 1.3.0.

## One timing button that follows the Test mode

On the **Subtitle files** tab, *Scan run (changes nothing)* and *Fix timing now* are one button now. It follows the **Test mode for steps 3 to 5** on the Run tab, like step 5 of a run, and its tag says **TEST ONLY** or **FOR REAL**:

- Test mode on: **🔍 Check timing now** measures every .srt file and changes nothing. It lists each file and how far off it is in its log and keeps that as a plan.
- Test mode off (or its exception for steps 4 and 5 on): **⏱ Fix timing now** moves and deletes files that are off, each backed up first. It uses the plan for videos whose files haven't changed since, so it goes straight to fixing.

*Start over* and *Videos per timing run* work as before.

## Built-in subtitles: plain words

The summary above the Built-in subtitles list only names what is there, in sentences ("Checked 4 tracks in 5 videos. All are in sync."), instead of a long line of zero counts. The **Show** list says *Tracks that need a look*, *Tracks that were off (fixed or not)* and *All checked videos*.

## Easier to read

- Long lists on **Find subtitles** (*Not found* and *Found*) scroll in their own box, a few rows high, like the Backups clean-up list, so the page stays short. The Built-in subtitles list does the same.
- The log on the **Logs** tab has the same background as the Errors tab's history.
- The ad text suggestions on **Subtitle files** ("Found in your subtitle files, not on the list yet") have their explanation above the list, and the list scrolls in a box a few rows high.
- **Save** sits above each tab's Help, right after the last setting, on both pages.

## Updates has its own tab

*Check for updates now*, *Install now*, *Install updates automatically*, *restart Emby to finish an update* and *Update to beta versions* moved from the Run tab to a new **Updates** tab, after Logs. They say SubTools now, and the scheduled task is called **Check for SubTools updates** (same task, same schedule).

## Install

Pre-release: servers with *Update to beta versions* on get it at their next update check, or click **Install now** on the Run tab.
