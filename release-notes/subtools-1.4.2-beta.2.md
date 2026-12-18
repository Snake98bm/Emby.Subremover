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

## Install

Pre-release: servers with *Update to beta versions* on get it at their next update check, or click **Install now** on the Updates tab.
