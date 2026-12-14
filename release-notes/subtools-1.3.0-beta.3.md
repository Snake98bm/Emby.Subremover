# SubTools 1.3.0-beta.3: one run, one layout

SubTools is now one tool with one run. **What a run does changed in this version**, so read the first two sections before you update.

## One run does everything, in order

There used to be two runs: one that removed and fixed, and one that found subtitles. Now there is one. **Run now** (or the schedule of *SubTools run* under Scheduled Tasks → SubTools) does every step that is ticked on the Run tab, in this order:

1. **Find subtitles** for videos that have none.
2. **Remove unwanted subtitle tracks** from videos.
3. **Convert picture subtitles to text (OCR)**, only where step 1 found nothing.
4. **Remove ads** from subtitle files.
5. **Fix subtitle file timing**.

Each step has a tick box on the Run tab and a link to the tab with its settings. Steps 3 to 5 are the same settings as before, shown in both places.

- **New: "Remove unwanted subtitle tracks from videos" can be switched off.** Then no video is ever rewritten, and the other steps still work (extracting, OCR, cleaning up subtitle files).
- Under Scheduled Tasks the run is now called **SubTools run** (it was *Remove unwanted subtitles*). A schedule you set for it stays.
- **Stop** is on the Run tab now, next to Run now. The status line says which step is running and what Find subtitles did.
- The run's log says what step 1 did; the details stay in Find subtitles' own log (Logs tab, Tool: Find subtitles).
- **Two Test modes, both on the Run tab, each for its own steps.** *Test mode for step 1 (Find subtitles)*: nothing is downloaded. *Test mode for steps 2 to 5 (remove tracks, OCR, ads, timing)*: no video or subtitle file is changed. Neither affects the other's steps. Find subtitles' Test mode moved here from its Settings tab and keeps the value it had; the old *Test mode (dry run)* is the second one.
- **You can see what a run will really do.** Every step's line shows **TEST ONLY**, **FOR REAL** or **OFF** as the boxes stand, and which box decides it. A line under Run now sums it up, and the run's log says the same at its top.
- **The daily start of Find subtitles** (shortly before the download limit resets) now only happens on a day when no SubTools run found subtitles. If you schedule the full run every day, that one run does it all. If you never schedule it, finding carries on by itself exactly as before.

## One list of libraries

Every step of a run now looks at the same videos: the libraries ticked on the **Run** tab (*Libraries to process*), narrowed by *Only process paths containing* there. Find subtitles had a libraries list and a path filter of its own; both are gone from its tab.

- **If you only ever used SubFinder,** its libraries and path filter are carried over to the Run tab once, at the first start. Nothing changes for you.
- **If both tools had a list and they differed,** the Run tab's list is the one that stays. Find subtitles then also looks in libraries it didn't before (or no longer in one it did), so have a look at the Run tab after updating. The log says so once.
- *Keep run logs for (days)* is one setting too, on the Run tab.
- Ads are taken out of downloaded subtitles by your own *Text to remove* list (Subtitle files tab) and its two credit settings. It used to be the built-in list only.

## OCR is the last resort

A downloaded subtitle was typed by a person; OCR guesses at letters. So a picture subtitle (PGS, DVD) is now only read by OCR when there is nothing better:

- no text subtitle file in its language is next to the video, and
- Find subtitles has had its turn with the video and found nothing.

Finding is limited by the provider's daily download limit, so with many videos waiting it can take days to reach one. Until then that video's OCR waits too, and its log line says `ocr later`. OCR follows in the first run after Find subtitles gave up on the video (it is on the Not found tab then). Forced subtitles (foreign lines only) never wait, because no download replaces them. If Find subtitles isn't in use, nothing waits for it.

No video waits for ever: once Find subtitles has gone through its whole list without an answer for a video, its OCR goes ahead.

This is the new setting **...only as a last resort** on the OCR tab, on by default. Turn it off to OCR every kept picture subtitle straight away, as before. Because the rule changed, the first run after the update checks every video again (only if OCR is on).

## One layout

**The tabs:** Run · **Remove subtitles** (was Subtitles) · Subtitle files · **OCR** · **Find subtitles** · Backups · Errors · Logs

- **OCR has its own tab.** Its settings used to be at the bottom of Subtitle files.
- **Find subtitles** sits after Subtitle files and OCR. Its own tabs no longer repeat the names above them: **Settings** (was Run), Account, Matching, Order and quota, Hash-matched, **Found** (was Successes) and **Not found** (was Errors). The three counts above them say Still need a subtitle, Found and Not found. Its Settings tab shows what the last find did.
- **Errors** now only means videos that failed while removing and fixing. **Logs** is the one place for logs of both tools (pick the tool there).
- Both pages have the same heading, and the SubTools tab row stays highlighted on Find subtitles.
- The Run now button in the page header is gone; it is on the Run tab.
- Find subtitles is no longer a sidebar item of its own; open it from its tab. (Its *Show in the server sidebar menu* setting is gone.)

## Fixed (from a code review of 1.2 and 1.3)

- **Unsaved changes are no longer lost between tabs.** Find subtitles is a page of its own, so a click on its tab (or back from it) used to drop changes you hadn't saved. They are saved on the way now; if they can't be saved you stay where you are and see why.
- **Built-in subtitle timing:** a track that couldn't be read, or whose corrected copy couldn't be written (the share was away, say), stayed "couldn't be checked" until the video changed. It is tried again in the next runs now, three at most.
- A corrected copy that is written again replaces the earlier one in one step, so a failed write can't leave you with none.
- The run log says when the record of built-in subtitle timing can't be read or saved. It was silent before.
- A video Emby only just added, whose tracks it hasn't read yet, is left for the next run instead of getting a download it may not need.
- A scan run no longer says a subtitle file "is moved to match" when it only would be.
- The Built-in subtitles list shows a corrected copy that was deleted or renamed as **gone**, and how to get it back. It isn't written again by itself.
- Videos that left the library are forgotten after a whole run: their "already done" mark, their place on the Errors tab and their OCR wait. Nothing is forgotten while the share is away.
- Retry on the Not found tab and Remove on the Found tab can no longer be written over by a run that starts in the same instant.
- A video file replaced by another one at the same path begins its own wait for Find subtitles, instead of taking over the old file's.

Press **Ctrl+F5** once after Emby restarts so the pages show the new layout.

**Full changelog:** https://github.com/Snake98bm/Emby.Subremover/compare/v1.3.0-beta.2...v1.3.0-beta.3
