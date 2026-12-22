# SubTools 1.6.0

Fixes from the weekly code review. Same settings, history and backups.

## Safer rewrites

- A video that changes between the check and the rewrite (a new download arriving) is left for the next run instead of being rewritten from the old plan.
- ffmpeg now stops with a failure on any read error, so a share that drops for a moment can no longer leave a shorter new file behind. The new file's picture and sound are checked right up to its end.
- A short new file is only called "damaged" when the original itself stops there. If the original clearly goes on, it is an ordinary failure that the next run tries again.
- Dolby Vision in MP4, M4V and MOV files is kept, and the check after the rewrite makes sure of it.
- MKV cover pictures stay cover pictures (they used to become a one-frame picture track), MP4 chapter and timecode tracks no longer pile up, Blu-ray `.m2ts` files keep their format, and TV recordings with unusual data streams can be rewritten. Every track of the new file is compared with the original.
- A rewrite, extraction or probe that hangs (a stuck share or file) is stopped after a while and counted as failed, so it no longer holds the whole run.

## Backups

- With a backup folder, SubTools now keeps its backups in a `SubTools` folder inside it, so it can share the backup folder with AudioRemover without the two mixing up their backups. Backups already in the folder are still found and restored.
- A backup folder that is inside a library (or holds one) is refused with a clear message, and backup copies are never treated as videos.
- If the backup folder's share isn't mounted, the run stops with a clear message instead of writing backups to the system disk.
- When AudioRemover changes a video after SubTools did, or a copy tool resets its date, the first backup stays the true original. A new download with the same name still gets a backup of its own.
- Videos whose folder was renamed or moved keep their backups: the restore, the clean-up list and the age rule all follow them. A backup that can't be found is skipped and stays on the list.
- The age rule never deletes a backup whose video is missing.
- A restore that fails half-way (the video is in use) leaves the video in place and no extra copy behind.
- If Emby stops hard while a video is being swapped, the next run puts things right.
- The record of what was done is kept with a second copy, used if the main file is damaged by a power cut.

## Other fixes

- When the media share can't be reached, the status says so plainly instead of showing "0 changed" or thousands of failures.
- Subtitle files made by older mkvmerge versions are checked properly before a track is removed.
- Odd language tags can no longer create files outside the video's folder.
- On Linux, when a file's owner can't be kept, its group still is where possible, and a warning says when it isn't.
- The Restore button says so when another SubTools task is running, instead of starting a restore that does nothing.
- Counts after "OCR after Find subtitles" are now right.
- Small fixes to the subtitle timing step and old backup ages.
