# SubTools 1.3.0-beta.7

Includes everything in 1.3.0-beta.5 and 1.3.0-beta.6.

## Fewer wasted downloads

OpenSubtitles numbers a subtitle one way for SubTools' own account and another way for Emby's downloader, and the two often name the release differently too. So a file rejected through one account could be downloaded again through the other, and only after the download did SubTools see it was the same file. On Dec 14 that happened 6 times in one run (and 26 times overall).

SubTools now remembers each file by its OpenSubtitles file id, whichever account it came through, and doesn't download a rejected file again through the other account. Older records from Emby's downloader already carry that id; the own account's older records learn it the next time the same subtitle is offered.

## "What's been going on": filter and fold

- On the **Errors** tab and on **Find subtitles → Not found**, the history table has two filters: **Show** (what happened: Failed, Rejected, Nothing on offer, Try count cleared and so on, with counts) and **because of** (the reason, with names and numbers taken out, so the same reason for many videos is one choice).
- Many videos cleared or retried in one go are now one line ("3519 videos (all at once): ..."), so a big clear no longer pushes every real failure out of view. Up to 2,000 lines are read (was 500).

## Short videos are checked as a whole

Shorts (like the Pixar shorts) have only a handful of lines, so their subtitles were never good enough for the timing check: "only 8 lines, too few to measure", or a match too weak to trust even when it said the file was right as it was (Tin Toy +0.02 s, One Man Band +0.06 s). A video under 15 minutes is now checked as a whole:

- no separate start, middle and end check;
- 8 lines are enough (was 20);
- with fewer than 20 lines, only a file that is already within a second of the speech is kept (a weaker match is enough for that); a few lines can line up somewhere by chance, but seldom right where they already are. A short whose subtitle is several seconds off is still left alone.
- a short is never moved 10 seconds or more (Lifted +88.5 s and Knick Knack -11.6 s stay turned down: that far off is another cut).
- a subtitle whose last line comes more than 90 s after a short ends (a whole film's subtitle offered for a short) is turned down without a download being kept.

Feature-length videos are checked exactly as before. Shorts already on the Not found list are tried again after the update, and a subtitle a short turned down earlier only for its timing may be downloaded once more for the new check (one turned down for another reason, or removed by hand, stays blocked).

## Smaller number boxes

Number boxes are only as wide as their biggest value, with the digits on the right. *Stop trying a video after this many failed runs* and *...downloads to try for each of them* now go up to 99.

## Fix: "duration changed" when a subtitle ran past the end

Some videos have a subtitle track that goes on after the movie ends (a last line after the credits). The file's length comes from that track, so once SubTools removed it the new file was shorter, and SubTools took that for a damaged copy and kept the original ("duration changed"). On Brad's server that was A Knight's Tale, Alien (1979) and Captain America: Brave New World. Now, when the file got shorter and a subtitle was removed, SubTools reads the original's last minute of packets and passes the new file only when its picture and sound clearly end where the new file ends (within 5 s). Anything unclear keeps "duration changed": read errors, no picture or sound packets there (a damaged file like Ghostbusters II), picture or sound going on later, or stopping well before. That read is stopped after 2 minutes. Clear the try count of such videos on the Errors tab so the next run does them.

## Fix

A Find subtitles run started by hand only goes straight to the needy videos if it starts within 2 minutes of the click; a later daily start always checks every video.

## Install

Pre-release: servers with *Update to beta versions* on get it at their next update check, or click **Install now** on the Run tab.
