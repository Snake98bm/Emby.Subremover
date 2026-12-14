# SubTools 1.3.0-beta.3: one layout

SubTools now reads as one page. Nothing changes in how anything runs, and no setting moved to a different file.

**The tabs:** Run · **Remove subtitles** (was Subtitles) · Subtitle files · **OCR** · **Find subtitles** · Backups · Errors · Logs

- **One Run tab starts everything.** It has two cards: **Remove and fix subtitles** and **Find subtitles**, each with its own Run now button and status (Find subtitles also has Stop and today's downloads). The Run now button in the page header is gone, because there are two runs now.
- **OCR has its own tab.** Its four settings used to be at the bottom of Subtitle files.
- **Find subtitles** sits after Subtitle files and OCR. Its own tabs no longer repeat the names above them: **Settings** (was Run), Account, Matching, Order and quota, Hash-matched, **Found** (was Successes) and **Not found** (was Errors). The three counts above them say Still need a subtitle, Found and Not found.
- **Errors** now only means videos that failed while removing and fixing. **Logs** is the one place for logs of both tools (pick the tool there).
- Both pages have the same heading, and the SubTools tab row stays highlighted on Find subtitles.
- Find subtitles is no longer a sidebar item of its own; open it from its tab. (Its *Show in the server sidebar menu* setting is gone.)

Press **Ctrl+F5** once after Emby restarts so the pages show the new layout.

**Full changelog:** https://github.com/Snake98bm/Emby.Subremover/compare/v1.3.0-beta.2...v1.3.0-beta.3
