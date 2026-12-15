# SubTools 1.3.0-beta.10

Includes everything in 1.3.0-beta.9.

## Removing tracks has a Test mode of its own

The Run tab now has three Test modes, each for its own steps:

- **Test mode for step 1 (Find subtitles)**: nothing is downloaded.
- **Test mode for step 2 (remove tracks from videos)**: new. No video is rewritten and no text track is extracted to a file; the log says which tracks would go.
- **Test mode for steps 3 to 5 (OCR, ads, timing)**: no OCR file is made and no subtitle file is changed. Its exception still lets steps 4 and 5 work for real.

So you can leave videos untouched while OCR, ads and timing work for real, or the other way round. A run with only one of them on does its real part and writes a "[TEST MODE for step 2 - not done]" line for each video with what the other part would have done. Each step's line on the Run tab still shows TEST ONLY or FOR REAL.

After the update, step 2's Test mode starts as your old "steps 2 to 5" Test mode was, so nothing changes until you change it. Turning one of these Test modes off makes the next run check every video again, so what was only logged gets done.

## Find subtitles tab moved

The **Find subtitles** tab is now right after **Run**, before **Remove subtitles**, in the order a run does its steps.

## Errors history says why a video is skipped

A "SKIPPED" line used to say only "failed too many runs in a row". It now says how many runs it failed and the last failure's reason, time and run log, for example: "failed 3 runs in a row, last on 14 Dec 03:51: the new file is shorter than the original (that run's log: ...)". Older lines stay as they were.

## Install

Pre-release: servers with *Update to beta versions* on get it at their next update check, or click **Install now** on the Run tab.
