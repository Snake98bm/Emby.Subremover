# SubTools 1.3.1-beta.2

Includes everything in 1.3.1-beta.1.

## The plugin file is now Emby.SubTools.dll

The DLL in Emby's plugins folder was still called `Emby.Subremover.dll`. From this version it is **`Emby.SubTools.dll`**.

- **Updating from inside SubTools** (Updates tab, or the daily check) moves it over by itself: the new version goes in as `Emby.SubTools.dll` and the old `Emby.Subremover.dll` is set aside, so Emby loads the plugin only once. It works after the restart as usual.
- **Installing by hand:** download `Emby.SubTools.dll` and delete `Emby.Subremover.dll` from the plugins folder.
- Releases carry the same file under both names for a while, because the updater in 1.3.1-beta.1 and older only looks for `Emby.Subremover.dll`.
- Nothing else changes: same plugin, same settings, history and backups.

## Two copies are never run

If Emby's plugins folder has a second copy of SubTools (the old `Emby.Subremover.dll` next to `Emby.SubTools.dll`, after a manual install say), a red **BLOCKED** banner at the top of both pages names the file to delete, and no SubTools task runs (Scheduled Tasks shows why) until it is gone and Emby restarted. The old **SubFinder** plugin, if still there, gets a banner too, with its file, but doesn't block anything.

## Install

Pre-release: servers with *Update to beta versions* on get it at their next update check, or click **Install now** on the Updates tab.
