# SubTools 1.4.2-beta.1

Includes everything in 1.4.1.

## A "Fixed" count on Find subtitles

The counts at the top of **Find subtitles** (Still need a subtitle, Found, Not found) now include **Fixed**: how many of the found subtitles had their timing moved to fit the video before they were saved. Click it to open the Found tab, where each of those says *Moved to fit*.

## Find subtitles searches every source properly

- **SubDL works again.** SubDL's download addresses now carry the API key, and SubTools threw every SubDL result away because of it. They are used now (the key is never stored or written to a log). Downloads count towards the key's own limit, so **SubDL downloads a day** goes back to **50** (a free key's limit); a number you chose yourself stays.
- **A bad file no longer switches a source off.** A RAR archive, a zip without an .srt, or a season pack without the episode is that subtitle's fault: the next one is tried, and it doesn't count towards "3 failed downloads in a row". Before, three such files could drop SubSource for the whole night's run.
- **Not found means every source was asked.** A source that has used up its downloads is still searched. If it has a subtitle, the video waits for its next downloads instead of going on Not found. If a source couldn't be asked at all, the video isn't put on Not found either; the next run tries again.
- The first run after the update clears the Not found list (when *Try again after an update* is on, the default), so videos marked after a partial search are looked at again.

## Install

Pre-release: servers with *Update to beta versions* on get it at their next update check, or click **Install now** on the Updates tab.
