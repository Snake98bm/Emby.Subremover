# SubTools 1.3.0-beta.4: Find subtitles looks again when a subtitle is off

## New: off subtitles get a better one

The timing check (step 5) can move a subtitle that is off by one amount, but not one that drifts, jumps (made for another cut or frame rate) or doesn't match the speech at all. Until now such a subtitle stayed, and Find subtitles never looked for a better one, because the video already had a subtitle in that language.

New setting on the **Subtitle files** tab, under *Timing of subtitle files*, **on by default**: **...when no subtitle of a language is in sync, have Find subtitles look for a better one.**

- When every subtitle of a language is off in a way a move can't fix, the timing check **marks** the video and language. That covers files next to the video and, with *check the subtitles built into videos too* on, the tracks inside it.
- **Find subtitles** (step 1 of the next run, or its own daily start) then looks for that language as if the video had none. It keeps only a download that matches the speech, saved next to the old one (`Movie.eng.2.srt`).
- The next timing check finds the new one in sync and takes the mark off. The copy that is off is deleted by *delete an out-of-sync copy when another in the same language is in sync* (on by default), backed up first, as before.
- When nothing on offer matches, Find subtitles keeps looking in later runs, the same way it does for videos with no subtitle (*Not found* tab).
- SDH, forced and commentary subtitles, and files with no language in their name, never mark a video.

A new list on the Subtitle files tab, **Off subtitles Find subtitles looks for again**, shows each marked video, what is off, and how far Find subtitles got: **LOOKING**, **NEW ONE THERE** (waiting for the timing check), **NOTHING YET**, or **NOT LOOKED FOR** (with the reason, such as a language Find subtitles doesn't look for).

A Scan run, and a run whose steps 2 to 5 are in Test mode, only say in the log which videos they would mark.

## Errors tab: easier to read, Clear try count

- *What's been going on* on the **Errors** tab (and on the *Not found* tab of Find subtitles) is now a table: **When**, **What** (a coloured tag such as FAILED, WORKED, TRY COUNT CLEARED) and **Video**, newest first, instead of a block of log text.
- The **Retry on next run** button is now **✕ Clear try count**. It does the same: the picked videos forget their failed runs, so the next run tries them again.

## New: keep free space on the share

New setting on the **Backups** tab: **Keep this much free space (GB)**, default **100**. Before a video is rewritten, SubTools checks that the new file and its backup would still leave that much free where the video is (and in the backup folder, when backups are copied to another drive). If not, the video is skipped for this run with the reason in the run log, and tried again once there is room. Backups stay until they are older than *Delete backups older than*, so a share that is nearly full could otherwise fill up in a few runs. 0 turns it off.

## Install

Pre-release: servers with *Update to beta versions* on get it at their next update check, or click **Install now** on the Run tab. Everything in 1.3.0-beta.3 is included.
