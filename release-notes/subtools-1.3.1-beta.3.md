# SubTools 1.3.1-beta.3

Includes everything in 1.3.1-beta.2.

## A stopped run carries on where it stopped, at every step

Before, only step 2 (remove subtitles) saved its place. A run that was stopped, or cut off by an Emby restart or an update, during step 5 started that step over from the first video next time.

Now every step saves as it goes (after each video, and at least every 30 seconds), and the run picks up at the same step and video:

- **Step 1, Find subtitles:** saves what it downloaded and tried at least every 30 seconds. Once it has finished, a continued run doesn't do it again, unless it's continued the next day (a new day's downloads).
- **Steps 2 and 3:** as before, the videos already checked are skipped.
- **Steps 4 and 5 (ads, timing):** save as they go and skip the files and videos they already did. They now also cover the videos checked before the run was interrupted, not only the ones after.
- With *...start it again when Emby starts* on (the default), the run continues by itself a few minutes after Emby restarts.

## Step 5 (subtitle timing) is faster and can't hang

- Each video is read **once**: its audio and its built-in text subtitles come out of the same read. Before, a video with built-in subtitles was read twice, which on a share means two full passes over a file that can be tens of GB.
- In a run, step 5 now measures **several videos at once** (*Videos measured at once*, default 4), like *Check timing now* does. Before, a run did them one at a time.
- A read that gives nothing for **10 minutes** is stopped and logged (the share or the file may be stuck), and the run moves on. Before, it could wait for ever.
- The log says how long each video's audio took to read, and a read over 10 minutes is always logged, so a slow run shows where the time went.

## Install

Pre-release: servers with *Update to beta versions* on get it at their next update check, or click **Install now** on the Updates tab.
