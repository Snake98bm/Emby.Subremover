# SubTools 1.4.2-beta.2

Includes everything in 1.4.2-beta.1.

## SubSource: requests a minute and an hour

The SubSource card on **Find subtitles → Accounts** has two more numbers, **55 a minute** and **1,700 an hour** to start with (SubSource allows 60 and 1,800). Requests are every search, page and download.

- A minute's limit: SubTools waits rather than go over it.
- An hour's limit: once reached, SubSource sits out the run until the hour allows more. The other sources carry on, and the videos it missed wait for the next run (they don't go on Not found). Before, a big run ran into SubSource's hourly limit and lost SubSource for the rest of the run.

The other sources have no such boxes: OpenSubtitles only limits a few requests a second (SubTools already slows down when told), SubDL only limits a day, and Emby's downloaders go through Emby.

## New installs try SubSource first

On a new install the order on **Find subtitles → Accounts** starts as SubSource, SubDL, OpenSubtitles (its own account), Emby's subtitle downloaders: the sources with the most downloads a day first. An order you already saved stays as it is.

## Each number says its default

On **Find subtitles**, every number box shows what a new install starts with to the right of it, for example *default 20* next to OpenSubtitles' daily limit and *default 50* next to SubDL's.

## Subtitles in RAR archives, with safety checks

SubDL and SubSource sometimes hand subtitles over as a RAR archive, often a whole season (Night Court is one). Until now those were passed over. A new switch, **Allow RAR files** on **Find subtitles → Accounts** (on by default), takes the `.srt` out of them in memory, the same way as zips:

- Nothing from an archive is written to disk or run.
- Refused: archives over 20 MB, split into parts, password-protected, or with more than 500 files; a subtitle over 5 MB.
- Passed over: hidden names (starting with "."), full paths and names that climb out of their folder ("..").
- Turn it off and RAR downloads are passed over as before.

## Every download must really be subtitle text

Whatever its name, every download from any source (plain, zip or RAR) is checked before it is kept: a file that starts like a program (Windows .exe/.dll, Linux, macOS), a script, or another archive, that holds NUL or other binary bytes, or that has no timed lines (`00:01:02,345 --> …`) is rejected. Text in UTF-8, UTF-16 or older codepages passes.

## Shows matched to the wrong show are skipped

Emby had the folder *The Middle* matched to *Malcolm in the Middle*, so every search went by Malcolm's IMDb id and one run spent 130 downloads on the wrong show's subtitles. Now an episode is skipped, with a warning in the run log and on the Errors tab, when its show folder's name doesn't fit the show Emby matched it to. Fix the match in Emby (the show's **…** menu, **Identify**) and the episodes are looked at again. The switch is **Skip shows whose folder names another show** on **Find subtitles → Matching** (on by default).

## Unusable downloads count against the day's limit

A download that came but held nothing usable (for example a zip without the episode) wasn't counted, although the site counted it: SubDL stopped at its 50 a day while SubTools had counted 41. Those now count, towards the source's daily limit and the run's downloads.

## Install

Pre-release: servers with *Update to beta versions* on get it at their next update check, or click **Install now** on the Updates tab.
