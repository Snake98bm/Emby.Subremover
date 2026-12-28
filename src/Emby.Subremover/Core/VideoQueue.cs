using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Emby.Subremover.Core
{
    /// <summary>
    /// The video queue of a run (steps 2 and 3): several videos are checked ahead, and what each needs is done one at a
    /// time, in order. A video whose file, or every heavy NAS slot, is in use by another queue at that moment (an audio
    /// read can take two hours) is put off, so the checking never stands still: it gets its turn as soon as both are free,
    /// at the latest once every other video is checked. Without Emby in it, so it can be tested.
    /// </summary>
    /// <typeparam name="TItem">A video.</typeparam>
    /// <typeparam name="TChecked">What checking it found.</typeparam>
    public sealed class VideoQueue<TItem, TChecked>
    {
        public Func<TItem, string> PathOf { get; set; }
        public Func<TItem, CancellationToken, Task<TChecked>> Check { get; set; }

        /// <summary>
        /// True for a video to leave out now (its media share went away). Asked just before it would be checked, and again
        /// for one that was put off; once for each time it is left out.
        /// </summary>
        public Func<TItem, bool> Skip { get; set; }

        /// <summary>Whether doing what was found takes the video for itself and a heavy slot.</summary>
        public Func<TChecked, bool> NeedsSlot { get; set; }

        /// <summary>Does what was found, and counts it. The exception is the check's, when that failed.</summary>
        public Func<TItem, TChecked, Exception, Task> Do { get; set; }

        /// <summary>Shows the video being worked on, until disposed.</summary>
        public Func<TItem, IDisposable> Show { get; set; }

        /// <summary>Called for a video that is put off, once.</summary>
        public Action<TItem> PutOff { get; set; }

        /// <summary>Called with the number of videos looked at or left out, as each one's turn begins.</summary>
        public Action<int> Position { get; set; }

        public async Task Run(IReadOnlyList<TItem> items, int atOnce, CancellationToken ct)
        {
            using (var stopChecks = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                var ahead = new Queue<(TItem Item, Task<TChecked> Check)>();
                var putOff = new List<TItem>();
                var next = 0;
                var position = 0;
                void CheckAhead()
                {
                    while (ahead.Count < atOnce && next < items.Count)
                    {
                        var item = items[next++];
                        if (Skip?.Invoke(item) == true)
                        {
                            position++;
                            continue;
                        }
                        ahead.Enqueue((item, Task.Run(() => Check(item, stopChecks.Token))));
                    }
                }

                try
                {
                    CheckAhead();
                    while (ahead.Count > 0)
                    {
                        ct.ThrowIfCancellationRequested();
                        await DoOneThatCanGo(putOff, ct).ConfigureAwait(false);

                        var (item, check) = ahead.Dequeue();
                        Position?.Invoke(++position);
                        using (Show?.Invoke(item))
                        {
                            var (video, failed) = await Result(check).ConfigureAwait(false);
                            // Counted first: a share that went away is known then, and no more of its videos are started.
                            if (failed != null)
                            {
                                await Do(item, video, failed).ConfigureAwait(false);
                                CheckAhead();
                                continue;
                            }
                            CheckAhead();
                            if (!NeedsSlot(video))
                            {
                                await Do(item, video, null).ConfigureAwait(false);
                                continue;
                            }
                            using (var free = RunSlots.TryEnterCurrent(PathOf(item)))
                            {
                                if (free != null)
                                {
                                    await Do(item, video, null).ConfigureAwait(false);
                                    continue;
                                }
                            }
                            putOff.Add(item);
                            PutOff?.Invoke(item);
                        }
                    }

                    // Every video is checked: now the ones put off are waited for, whichever can go first.
                    while (putOff.Count > 0)
                    {
                        if (await DoOneThatCanGo(putOff, ct).ConfigureAwait(false)) continue;
                        var item = putOff[0];
                        putOff.RemoveAt(0);
                        if (Skip?.Invoke(item) == true) continue;
                        using (await RunSlots.EnterCurrent(PathOf(item), true, ct).ConfigureAwait(false))
                            await DoAnew(item, ct).ConfigureAwait(false);
                    }
                }
                finally
                {
                    stopChecks.Cancel();
                    foreach (var pending in ahead)
                    {
                        try { await pending.Check.ConfigureAwait(false); } catch (Exception) { }
                    }
                }
            }
        }

        private async Task<bool> DoOneThatCanGo(List<TItem> putOff, CancellationToken ct)
        {
            for (var i = 0; i < putOff.Count; i++)
            {
                var item = putOff[i];
                using (var free = RunSlots.TryEnterCurrent(PathOf(item)))
                {
                    if (free == null) continue;
                    putOff.RemoveAt(i);
                    if (Skip?.Invoke(item) == true) return true;
                    await DoAnew(item, ct).ConfigureAwait(false);
                    return true;
                }
            }
            return false;
        }

        // Checked a second time: hours may have passed, and Find subtitles may have saved a subtitle next to it meanwhile.
        private async Task DoAnew(TItem item, CancellationToken ct)
        {
            using (Show?.Invoke(item))
            {
                var (video, failed) = await Result(Check(item, ct)).ConfigureAwait(false);
                await Do(item, video, failed).ConfigureAwait(false);
            }
        }

        private static async Task<(TChecked Video, Exception Failed)> Result(Task<TChecked> check)
        {
            try { return (await check.ConfigureAwait(false), null); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { return (default, ex); }
        }
    }
}
