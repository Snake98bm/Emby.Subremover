# SubTools 1.3.0-beta.6

Includes everything in 1.3.0-beta.5 (the new **▶ Find subtitles now** and **🔍 Find subtitles only** buttons).

## Find subtitles by hand goes straight to downloading

A Find subtitles run you start with **Find subtitles now** (Find subtitles tab) or **Find subtitles only** (Run tab) no longer goes through the whole library first. It takes the videos Emby lists without a subtitle in your languages, plus the ones marked for a better subtitle and the ones on the *Not found* tab, and goes straight to searching and downloading for them, until today's downloads run out.

Before, it opened the folder of every video on the share to look for subtitle files, which takes a long time on a big library before the first download. A video whose new subtitle Emby hasn't noticed yet is still checked on disk before anything is downloaded, so no download is spent twice.

Scheduled SubTools runs and the daily start of Find subtitles still check every video, as before. The run log says how many videos a hand-started run looked at.

## Install

Pre-release: servers with *Update to beta versions* on get it at their next update check, or click **Install now** on the Run tab.
