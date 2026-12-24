# SubTools 1.6.5

## The video check no longer waits for slow reads

1.6.4 kept a place under **Heavy NAS jobs at once** free of timing checks, but Find subtitles could still take it: it also reads a video's sound to check a download, and on a busy NAS that can take an hour or more.

- Timing checks and Find subtitles together now leave one place free while videos are being checked, when that setting is 2 or more.
- When a video needs a change but another step is reading it, or no place is free, the check goes on with the next videos. That video gets its change later in the same run.

## A run no longer logs an error for every video when the media share goes away

When the share dropped out during a run (a NAS or router restarting, for example), every video left in the run failed with the same long error, and the log grew by megabytes.

SubTools now notices that the library folder can't be reached any more. It writes one line and leaves the rest of that share's videos, and their subtitle files, for the next run. Libraries on other drives or shares go on as usual. The status on the settings page says the run stopped early and why, and so does the "SubTools run had errors" notification.

Counting or downloading hash-matched subtitles stops the same way and carries on from that place the next time.
