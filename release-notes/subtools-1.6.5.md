# SubTools 1.6.5

## A run no longer logs an error for every video when the media share goes away

When the share dropped out during a run (a NAS or router restarting, for example), every video left in the run failed with the same long error, and the log grew by megabytes.

SubTools now notices that the library folder can't be reached any more. It writes one line and leaves the rest of that share's videos, and their subtitle files, for the next run. Libraries on other drives or shares go on as usual. The status on the settings page says the run stopped early and why, and so does the "SubTools run had errors" notification.

Counting or downloading hash-matched subtitles stops the same way and carries on from that place the next time.
