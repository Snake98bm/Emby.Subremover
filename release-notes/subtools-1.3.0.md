# SubTools 1.3.0

**SubRemover is now SubTools, and SubFinder is part of it.** One plugin removes unwanted subtitle tracks, turns picture subtitles into text, cleans up and times subtitle files, and finds subtitles for videos that have none. This is the first normal release since SubRemover 1.1.0; it includes everything from the 1.1.1, 1.2.0 and 1.3.0 betas.

## Coming from SubRemover 1.1

- **Nothing new runs until you turn it on.** Finding subtitles is step 1 of a run, but on a server that ran SubRemover before it starts **off**: tick *Find subtitles for videos that have none* on the Run tab once you have set up an OpenSubtitles account on the Find subtitles tab. A new install has it on.
- Your settings, backups, restore list and history carry over. The plugin keeps its file names, so nothing needs reinstalling.
- The Test modes keep what your old *Test mode (dry run)* was set to.
- Press **Ctrl+F5** once after Emby restarts so the pages show the new layout.

## Coming from SubFinder

Update SubFinder to **1.1.0** (it stands aside when SubTools 1.3 is there), then uninstall it under Plugins whenever you like. SubTools reads SubFinder's settings, account, history and quota from the same files, and its libraries carry over to the Run tab once. Its daily start carries on as before, even with step 1 off.

## One run, five steps, in order

**Run now** (or *SubTools run* under Scheduled Tasks → SubTools) does every step ticked on the Run tab:

1. **Find subtitles** for videos that have none (OpenSubtitles, checked against the speech before one is kept).
2. **Remove unwanted subtitle tracks** from videos. Off: no video is ever rewritten.
3. **OCR picture subtitles** (PGS/DVD) to text, by default only as a **last resort**: when no text subtitle in that language is there and Find subtitles found nothing.
4. **Remove ads** from subtitle files.
5. **Fix subtitle file timing**, also for the subtitles built into videos. A subtitle that is off in a way a move can't fix makes Find subtitles look for a better one.

## Three Test modes, each for its own steps

*Test mode for step 1* (nothing is downloaded), *Test mode for step 2* (no video is rewritten) and *Test mode for steps 3 to 5* (no OCR file is made and no subtitle file is changed; its exception lets steps 4 and 5 work for real). Every step's line shows **TEST ONLY**, **FOR REAL** or **OFF**, and the run's log says the same at its top. With one on and another off, a run does its real part and logs what the rest would have done.

## The pages

Tabs: **Run · Find subtitles · Remove subtitles · Subtitle files · OCR · Backups · Errors · Logs**, in the order a run does its steps. One list of libraries for every step (Run tab). One Logs tab for both tools, with *Keep run logs for (days)* (moved there from the Run tab).

- **Find subtitles**: run it on its own (**▶ Find subtitles now**, **🔍 Find subtitles only** on the Run tab) to use the day's downloads without the other steps; **🔄 Rescan media**; Found and Not found tabs with what the run log said for each video.
- **Errors**: a table of what happened, with **Show** and **because of** filters, **✕ Clear try count**, and a SKIPPED line that says why the video kept failing. Big clears are one line.
- **Backups**: *Keep this much free space (GB)*, default 100: a video is only rewritten when the share keeps that much free.

## Also

- Default subtitle language with up to two fallbacks.
- Fewer wasted downloads: a rejected file isn't downloaded again through the other OpenSubtitles account.
- Short videos (under 15 minutes) are timed as a whole.
- A subtitle track that ran past the end of the movie no longer makes a rewrite look damaged ("duration changed"). Clear the try count of videos that failed that way so the next run does them.
- Fixes from a full code review of 1.2 and 1.3.

The release notes of each beta are in `release-notes/` in the repository.

**Full changelog:** https://github.com/Snake98bm/Emby.Subremover/compare/v1.1.0...v1.3.0
