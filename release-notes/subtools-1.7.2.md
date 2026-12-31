# SubTools 1.7.2

Settings, history and backups are kept.

## Safer when something goes wrong

- When the share goes away at the very moment a changed video is put in place, its original is put back by itself as soon as the share answers again. Before, it had to be done by hand.
- The settings file survives a power cut or a full disk: the save before it is kept and used when the file is damaged, and the settings page says so. Settings that can't be read are never replaced by those of a new install, and no run starts with them.
- "Clean up old backup files" no longer ticks a backup that may be the only copy: one whose video is missing, or one that looks like the moved backup of a video on the restore list. They are listed, and you can still tick them.

## Fixes

- "Re-check every video" stays off after a run has acted on it, also when the settings page was open the whole time.
- Settings saved while a run is going are no longer put back by that run.
- Find subtitles: a download that is turned down puts back only the file it was written over, so ads and timing fixed at the same time stay fixed.
- Find subtitles: two videos in a row whose audio can't be read no longer end the run. Ten do.
- Rescan media says so when a library folder can't be reached, and keeps the count it had.
- Ad suggestions leave out lines between slashes, which the list would read as a pattern.
- A large history file is no longer read twice at every step.
- Log links only work for a signed-in admin.
