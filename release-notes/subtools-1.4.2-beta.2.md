# SubTools 1.4.2-beta.2

Includes everything in 1.4.2-beta.1.

## Requests a minute and an hour, per source

Each source's card on **Find subtitles → Accounts** now has two more numbers:

- **Requests a minute**: SubTools waits rather than go over it.
- **Requests an hour**: once that many were made in the past hour, the source sits out the run until the hour allows more. The other sources carry on, and the videos it missed wait for the next run (they don't go on Not found).

Requests are every search, page and download. SubSource starts at **55 a minute and 1,700 an hour** (SubSource allows 60 and 1,800), so a big run no longer runs into SubSource's hourly limit and loses it for the rest of the run. The others start at 0 (no limit of SubTools' own). For Emby's downloaders the numbers count Emby's searches and downloads.

## Install

Pre-release: servers with *Update to beta versions* on get it at their next update check, or click **Install now** on the Updates tab.
