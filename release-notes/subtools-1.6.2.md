# SubTools 1.6.2

## Errors and Not found only list videos you still have

- A video that was moved or deleted, and is no longer in Emby, comes off the **Errors** tab and the **Not found** tab by itself: as soon as you open the page, and in every full run.
- A video that is moved or deleted while a run is working on it no longer counts as failed.
- When the network share drops out, the videos that happened to be next are no longer listed as errors. Nothing is taken off the lists while a share can't be reached.
- An error left from an earlier run goes away when a later run finds the video is done.

## The numbers are at the top of SubTools

The boxes with counts now stand above the tabs on every tab, not only under Find subtitles, and say what they count:

- Still need a subtitle
- Subtitles found, and subtitles not found
- Subtitle timing fixed: when found, and by the timing step
- Subtitles removed from videos
- Subtitles made by OCR
- Subtitle ads removed
- Errors

Click a box to open its tab. The first time, the numbers for the other steps start from the run logs SubTools still has; the box says since when.

## "Still need a subtitle" is remembered

The number stays after Emby restarts and during a run. It goes down as each subtitle is saved, goes up when a run finds a new video without one, and is counted again after the run.
