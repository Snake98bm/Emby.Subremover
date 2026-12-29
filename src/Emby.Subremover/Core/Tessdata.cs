using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Emby.Subremover.Core
{
    /// <summary>Which Tesseract model reads picture subtitles.</summary>
    public enum OcrModels
    {
        /// <summary>tessdata_fast: about 4 MB per language.</summary>
        Fast,

        /// <summary>tessdata_best: slower and bigger (about 15 MB per language), better on some words, worse on others.</summary>
        Accurate,

        /// <summary>Both at once, keeping the better reading of each subtitle.</summary>
        Both
    }

    /// <summary>
    /// Tesseract language files, downloaded on first use into "&lt;root&gt;/tessdata" (fast model) and
    /// "&lt;root&gt;/tessdata_best" (accurate model).
    /// </summary>
    public class Tessdata
    {
        // The 4.1.0 release, not the newest state of the branch: what is downloaded can't change from one day to the next.
        // The branch is only asked when the release doesn't have the file.
        internal const string PinnedRelease = "4.1.0";
        private const string FastUrl = "https://github.com/tesseract-ocr/tessdata_fast/raw/{1}/{0}.traineddata";
        private const string BestUrl = "https://github.com/tesseract-ocr/tessdata_best/raw/{1}/{0}.traineddata";

        /// <summary>A language file is megabytes; an error page or a cut-off download is not taken for one.</summary>
        internal const long SmallestFile = 100 * 1024;

        internal static string UrlFor(string language, bool best, bool pinned) =>
            string.Format(best ? BestUrl : FastUrl, language, pinned ? PinnedRelease : "main");
        private static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        private static readonly SemaphoreSlim DownloadLock = new SemaphoreSlim(1, 1);

        public Tessdata(string root)
        {
            Root = root;
        }

        /// <summary>The folder that contains "tessdata"; ffmpeg must run with this as its working directory.</summary>
        public string Root { get; }

        /// <summary>The model's folder inside <see cref="Root"/>.</summary>
        public static string Folder(bool best) => best ? "tessdata_best" : "tessdata";

        public string FileFor(string language, bool best = false) =>
            Path.Combine(Root, Folder(best), (IsLanguageName(language) ? language : throw new ArgumentException("Not a Tesseract language: " + language)) + ".traineddata");

        /// <summary>
        /// "eng", "chi_sim", "deu_frak": letters and underscores only. The name goes into a file path, a download
        /// address and an ffmpeg filter, so nothing else may ever get there.
        /// </summary>
        public static bool IsLanguageName(string language) =>
            language != null && System.Text.RegularExpressions.Regex.IsMatch(language, "^[a-z]{3}(_[a-z]{2,8})?$");

        /// <summary>A download that brings nothing for this long is given up: all OCR waits for it.</summary>
        internal static readonly TimeSpan StallAfter = TimeSpan.FromSeconds(60);

        internal static async Task Copy(Stream source, Stream target, TimeSpan stallAfter, CancellationToken ct)
        {
            var buffer = new byte[81920];
            while (true)
            {
                using (var limit = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    limit.CancelAfter(stallAfter);
                    int read;
                    // Not every stream looks at the signal while it waits; closing it (the caller's using) ends that read.
                    var reading = source.ReadAsync(buffer, 0, buffer.Length, limit.Token);
                    var ended = await Task.WhenAny(reading, Task.Delay(stallAfter + TimeSpan.FromSeconds(1), ct)).ConfigureAwait(false);
                    ct.ThrowIfCancellationRequested();
                    if (ended != reading) throw new IOException($"nothing came for {stallAfter.TotalSeconds:0} seconds");
                    read = await reading.ConfigureAwait(false);
                    if (read <= 0) return;
                    await target.WriteAsync(buffer, 0, read, ct).ConfigureAwait(false);
                }
            }
        }

        /// <returns>null when the file is ready, otherwise why it couldn't be downloaded.</returns>
        public async Task<string> Ensure(string language, CancellationToken ct, bool best = false)
        {
            if (!IsLanguageName(language)) return "'" + language + "' is not a Tesseract language";
            var file = FileFor(language, best);
            if (File.Exists(file)) return null;

            await DownloadLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (File.Exists(file)) return null;
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                var temp = file + ".download";

                foreach (var pinned in new[] { true, false })
                {
                    using (var response = await Http.GetAsync(UrlFor(language, best, pinned), HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
                    {
                        if (pinned && response.StatusCode == System.Net.HttpStatusCode.NotFound) continue;
                        if (!response.IsSuccessStatusCode) return $"download of {Folder(best)}/{language}.traineddata failed: HTTP {(int)response.StatusCode}";
                        using (var source = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        using (var target = File.Create(temp))
                        {
                            await Copy(source, target, StallAfter, ct).ConfigureAwait(false);
                        }
                        break;
                    }
                }
                var size = new FileInfo(temp).Length;
                if (size < SmallestFile)
                {
                    try { File.Delete(temp); } catch (Exception) { }
                    return $"download of {Folder(best)}/{language}.traineddata failed: only {size} bytes came, which is not a language file";
                }

                File.Move(temp, file);
                return null;
            }
            // A timeout surfaces as a TaskCanceledException too: only a stop the user asked for may stop the run.
            catch (Exception ex) when (!(ex is OperationCanceledException) || !ct.IsCancellationRequested)
            {
                try { File.Delete(file + ".download"); } catch (Exception) { }
                var why = ex is OperationCanceledException ? "timed out" : ex.Message;
                return $"download of {Folder(best)}/{language}.traineddata failed: {why}";
            }
            finally
            {
                DownloadLock.Release();
            }
        }
    }

    public static class SubtitleOcr
    {
        /// <returns>null on success, otherwise the reason it failed.</returns>
        public static async Task<string> Run(FfmpegRunner runner, Tessdata tessdata, string videoPath, OcrJob job, CancellationToken ct)
        {
            // false = fast model, true = accurate model.
            var models = job.Models == OcrModels.Both ? new[] { false, true } : new[] { job.Models == OcrModels.Accurate };
            foreach (var best in models)
            {
                var problem = await tessdata.Ensure(job.TesseractLanguage, ct, best).ConfigureAwait(false);
                if (problem != null) return problem;
            }

            var temps = models.Select(best => job.OutputPath + (best ? ".best" : "") + Leftovers.TempSuffix).ToList();
            try
            {
                // With both models, two ffmpeg processes run at the same time, each on its own CPU core
                // (Emby's ffmpeg runs two filters in one process one after the other).
                // Two ways to tell the filter where the language files are: a relative "tessdata/" with ffmpeg started in
                // the data folder, or the whole path with ffmpeg started where Emby runs.
                Task<ProcessResult[]> RunAll(bool wholePath) => Task.WhenAll(models.Select((best, i) => runner.RunFfmpeg(
                    FfmpegArgs.Ocr(videoPath, job.Stream.index, job.TesseractLanguage, temps[i],
                        wholePath ? Path.Combine(tessdata.Root, Tessdata.Folder(best)) : Tessdata.Folder(best)),
                    ct, wholePath ? null : tessdata.Root)));

                // Emby's ffmpeg on Linux only starts in Emby's own folder (its loader is the relative "lib/ld-linux-x86-64.so.2"):
                // anywhere else the start fails with "No such file or directory". So there it gets the whole path. On
                // Windows the data folder way stays (a drive colon needs double escaping in a filter graph), with the
                // whole path as the second try.
                var wholePathFirst = Path.DirectorySeparatorChar != '\\';
                var results = await RunAll(wholePathFirst).ConfigureAwait(false);
                if (results.Any(r => r.StartFailed))
                {
                    var first = results.First(r => r.StartFailed).StdErr;
                    if (wholePathFirst) return "ffmpeg couldn't be started for OCR: " + first;
                    results = await RunAll(true).ConfigureAwait(false);
                    var again = results.FirstOrDefault(r => r.StartFailed);
                    if (again != null) return $"ffmpeg couldn't be started for OCR: {first}; and without a working folder: {again.StdErr}";
                }

                for (var i = 0; i < results.Length; i++)
                {
                    var failure = !results[i].Success
                        ? $"ffmpeg OCR failed (exit {results[i].ExitCode}): {results[i].StdErr}"
                        : OutputChecks.TruncationMessage(results[i].StdErr) ?? OutputChecks.CheckSubtitleFile(temps[i], job.Stream, isAss: false, compareCount: false);
                    if (failure != null) return failure;
                }

                // ffmpeg leaves picture subtitles on screen for 1193 hours and misreads letters; see OcrCleanup.
                var texts = temps.Select(File.ReadAllText).ToList();
                var cleaned = texts.Count == 1
                    ? OcrCleanup.Clean(texts[0], job.TesseractLanguage)
                    : OcrCleanup.CleanBoth(texts[0], texts[1], job.TesseractLanguage);
                File.WriteAllText(temps[0], cleaned);

                if (File.Exists(job.OutputPath)) File.Delete(job.OutputPath);
                File.Move(temps[0], job.OutputPath);
                return null;
            }
            finally
            {
                foreach (var temp in temps) BackupManager.TryDelete(temp);
            }
        }
    }
}
