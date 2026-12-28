# SubTools 1.6.6

## Find subtitles carries on where it stopped

When Find subtitles was cut off (Emby restarted, Stop was clicked, or the most for one run was reached), the next search started again at the top of the list. It now saves its place and carries on from there, however long ago that was.

- Videos it did in the past 20 hours are passed over. The ones it did longer ago get another turn after the rest, with the new day's downloads.
- New videos, and the next episodes of shows being watched, don't wait for the rest.
- A video you retry from the **Not found** tab gets its turn again right away.
- Once the whole list is done, the next search looks at every video again, as before. Changing the languages or the sources does the same.

The first search after this update still starts at the top, because earlier versions didn't save a place.
