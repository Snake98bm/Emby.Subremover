# SubTools 1.5.1

Two fixes from the weekly code review. Same settings, history and backups.

## Restore never deletes a newer copy of a video

If a film was replaced by a better copy with the same name after SubTools changed it (an upgrade by Radarr, a new rip), "Restore originals from backups" used to delete the newer copy and put the old backup in its place.

Now a restore first checks that the video there is still the file SubTools wrote:

- A run for everything (Scheduled Tasks, or several lines ticked) leaves such a video alone and says so in the log.
- On the Backups list the line says the file there is a newer copy. Tick only that line to put the backup back anyway: the newer copy is then kept beside it, with `.subtools-newer` at the end of its name, and is never deleted by SubTools.

## A rewrite no longer turns subtitles on

When an MKV with two or more subtitle tracks, none marked default, was rewritten, ffmpeg marked the first subtitle track default. The film then started with subtitles on for viewers whose subtitle mode is "Default". Every track keeps its own default mark now.
