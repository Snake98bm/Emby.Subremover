# SubTools 1.6.3

## The limit on changed videos no longer ends the check

**Max videos to change per run** protects your video files: a run changes at most that many. Until now the run also stopped checking other videos at that point, so their subtitle files waited for a later run too.

Now only the changes to video files stop. The run goes on checking the other videos, finds subtitles, saves and reads (OCR) subtitles that need no change to the video, removes ads and fixes timing. Video files that need a change wait for the next runs, and SubTools remembers which ones, so it doesn't read them again every night.

- Saving a subtitle file next to a video no longer counts towards the limit. Only a changed video file does.
- The status line says *4 changed (at most 10 per run)*, and once the limit is reached *10 changed (the most for one run; still checking, 23 left for later runs)*.
- "N% done" is now the share of all videos checked.
- A run with a limit can take much longer than before, the first one most of all, because it now goes through every video.
