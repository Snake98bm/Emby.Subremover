# SubTools 1.3.0-beta.9

Includes everything in 1.3.0-beta.8.

## A big clear is one line in the history

Clearing or retrying many videos at once (the **Errors** tab, **Find subtitles → Not found**, or the automatic retry after an update) used to write one history line per video. The history file keeps about 1 MB, so a clear of a few thousand videos pushed every older line out of it: on Dec 14 a clear of 2,992 videos left nothing else in the Errors history.

Now 6 or more videos at once are written as one line ("FORGOTTEN 2992 videos (all at once): failures forgotten; the next run tries it again"); a few are still listed one by one. Older lines stay in the history, and the **Show** and **because of** filters keep the real failures to offer.

History lost before this version can't be brought back.

## Install

Pre-release: servers with *Update to beta versions* on get it at their next update check, or click **Install now** on the Run tab.
