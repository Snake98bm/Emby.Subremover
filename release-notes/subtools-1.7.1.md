# SubTools 1.7.1

Settings, history and backups are kept.

## A run waits when the media share goes away

- When the NAS or the network drops out in the middle of a run (a switch that restarts for an update, for example), the run no longer ends. It looks again every 5 minutes and goes on with the videos that are left as soon as the share is back.
- This holds for every step: finding subtitles, changing videos, removing ads and checking timing. A video that was being worked on at that moment is done again.
- A run that starts while the share is away waits in the same way.
- The status on the Run tab says that the run is waiting for the share. Stop works as always.
- After 12 hours without the share the run ends, and the next run does the videos that are left.
