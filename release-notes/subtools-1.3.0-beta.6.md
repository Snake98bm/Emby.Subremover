# SubTools 1.3.0-beta.6

Includes everything in 1.3.0-beta.5 (the new **▶ Find subtitles now** and **🔍 Find subtitles only** buttons).

## Find subtitles by hand goes straight to downloading

A Find subtitles run you start with **Find subtitles now** (Find subtitles tab) or **Find subtitles only** (Run tab) no longer goes through the whole library first. It takes the videos Emby lists without a subtitle in your languages, plus the ones marked for a better subtitle and the ones on the *Not found* tab, and goes straight to searching and downloading for them, until today's downloads run out.

Before, it opened the folder of every video on the share to look for subtitle files, which takes a long time on a big library before the first download. A video whose new subtitle Emby hasn't noticed yet is still checked on disk before anything is downloaded, so no download is spent twice.

Scheduled SubTools runs and the daily start of Find subtitles still check every video, as before. The run log says how many videos a hand-started run looked at.

## New: Rescan media

A **🔄 Rescan media** button next to *Find subtitles now* updates **Still need a subtitle** without searching or downloading anything. It looks in every video's folder for the subtitles it has, so it also catches a subtitle file Emby still lists but that is gone, or one added by hand that Emby hasn't noticed. On a big network share it takes a while; the count above the tabs shows how far it got. The next **Find subtitles now** also does the videos the rescan found.

## Found tab: each kept subtitle keeps its own log lines

A kept subtitle on the **Found** tab used to link to the run log that found it, and once that log was older than *Keep run logs for (days)* it only said "Run log deleted". Now the run log's lines about that video (what was offered, what was tried, the timing check) are saved with the subtitle, under **What the run log said**. Run logs are still deleted on the normal schedule. Subtitles kept before this version show no log line once their run log is gone.

## Install

Pre-release: servers with *Update to beta versions* on get it at their next update check, or click **Install now** on the Run tab.
