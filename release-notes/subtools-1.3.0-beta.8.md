# SubTools 1.3.0-beta.8

Includes everything in 1.3.0-beta.7.

## Fix: the Errors tab folds a bulk clear too

1.3.0-beta.7 folded many videos cleared or retried at once into one line on **Find subtitles → Not found** only. The **Errors** tab still listed every cleared video on its own line, so a big clear (3,519 videos on Dec 14) filled the whole history and pushed the real failures out of view. The Errors tab now folds them the same way ("3519 videos (all at once): failures forgotten; the next run tries it again") and reads up to 2,000 lines (was 500), so its **Show** and **because of** filters have the real failures to offer.

## Install

Pre-release: servers with *Update to beta versions* on get it at their next update check, or click **Install now** on the Run tab.
