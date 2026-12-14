# SubTools 1.3.0-beta.2: tidier pages

This beta reorganises the pages that SubFinder brought in with 1.3.0-beta.1. Nothing changes in how anything runs.

- **Find subtitles is a tab.** It sits on the SubTools page, after Logs, in place of the button in the header. Its own tabs (Run, Account, Matching, Order and quota, Hash-matched, Successes, Errors) appear below it.
- **Hash-matched subtitles moved to Find subtitles.** The settings *Download hash-matched subtitles before changing a video* and *...at most this many downloads a day*, the **Count** and **Download** buttons and their status are now on the **Hash-matched** tab of Find subtitles. They used to be on Subtitle files. They are the same settings as before and are kept where they were, so nothing needs setting again.
- **One Logs tab.** Find subtitles no longer has a Logs tab of its own. The SubTools **Logs** tab has a new **Tool** list: *Remove and fix subtitles* or *Find subtitles*. Each tool still writes its own log files (`subremover-….txt`, `subfinder-….txt`), so the two never mix.

Press **Ctrl+F5** once after Emby restarts so the pages show the new layout.

**Full changelog:** https://github.com/Snake98bm/Emby.Subremover/compare/v1.3.0-beta.1...v1.3.0-beta.2
