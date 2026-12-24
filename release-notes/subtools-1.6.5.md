# SubTools 1.6.5

## The video check no longer waits for slow reads

1.6.4 kept a place under **Heavy NAS jobs at once** free of timing checks, but Find subtitles could still take it: it also reads a video's sound to check a download, and on a busy NAS that can take an hour or more.

- Timing checks and Find subtitles together now leave one place free while videos are being checked, when that setting is 2 or more.
- When a video needs a change but another step is reading it, or no place is free, the check goes on with the next videos. That video gets its change later in the same run.
