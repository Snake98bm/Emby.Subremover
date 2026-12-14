# SubTools 1.3.0-beta.1: SubFinder is now part of SubTools

**SubFinder has moved into SubTools.** Finding subtitles is now a page of SubTools, **SubTools: Find subtitles**, reached from the **🔎 Find subtitles** link at the top of the SubTools page. One plugin now removes, fixes, times and finds subtitles.

## What you need to do
1. Let SubTools update to this version (beta updates on), or click **Install now** on the Run tab.
2. Update **SubFinder to 1.1.0** (released at the same time). It stands aside as soon as it sees SubTools 1.3.0 or later, so the two never search at the same time.
3. Uninstall the old **SubFinder** plugin under **Plugins** whenever you like, and restart Emby.

While a SubFinder older than 1.1.0 is still installed, the Find subtitles page in SubTools stays off and says why, so nothing runs twice.

## What carries over
- **Everything SubFinder knew.** SubTools reads SubFinder's own settings (`SubFinder.json`), its record of videos, downloads, errors and OpenSubtitles quota from the same files in Emby's plugin settings folder. Your OpenSubtitles account, languages, libraries and history are kept; nothing is searched again.
- The same tabs: Still need subtitles, Subtitles found, Errors, Account, Run log.
- The daily run, now under **Scheduled Tasks → SubTools → Find subtitles**.

## What changed
- SubFinder no longer has its own update settings: SubTools updates for both. *Auto-update*, *Restart for update* and *Update to beta versions* are gone from the Find subtitles page.
- *Retry videos with errors after an update* now means after SubTools updates.
- The page's web address and API moved to `/SubTools/Finder/…`.

## Also in this version
Everything from 1.2.0-beta.2: the new SubTools name and icon, and the timing check for subtitles built into videos.

**Full changelog:** https://github.com/Snake98bm/Emby.Subremover/compare/v1.2.0-beta.2...v1.3.0-beta.1
