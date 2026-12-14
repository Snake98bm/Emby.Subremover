# SubFinder 1.1.0: SubFinder continues in SubTools

**This is the last SubFinder release. SubFinder is continuing inside SubTools** (formerly SubRemover, https://github.com/Snake98bm/Emby.Subremover), as its **Find subtitles** page, from SubTools 1.3.0-beta.1 on.

## What this version does
- As soon as SubTools 1.3.0 or later is installed, SubFinder stands aside: it doesn't run, its Run now button and status say SubTools has taken over, and the scheduled task does nothing. SubTools then finds subtitles with your same settings, OpenSubtitles account and history.
- Without SubTools 1.3, SubFinder 1.1.0 works exactly like 1.0.8.
- Also includes the 1.0.8 change: the first run on a new version retries every video on the Errors tab (setting *Retry videos with errors after an update*, on by default).

## Moving to SubTools
1. Install or update SubTools to 1.3.0-beta.1 or later (turn on beta updates in SubTools).
2. Uninstall SubFinder under **Plugins** and restart Emby. Your SubFinder settings stay in Emby's plugin settings folder, where SubTools reads them.

**Full changelog:** https://github.com/Snake98bm/Emby.SubFinder/compare/v1.0.7...v1.1.0
