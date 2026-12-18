using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Model.Logging;

namespace Emby.Subremover.Finder.Core
{
    /// <summary>What one request to SubDL or SubSource brought back.</summary>
    public sealed class WebReply
    {
        public HttpStatusCode Status;
        public byte[] Bytes = new byte[0];
        public string ContentType;
        public Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public bool Ok => (int)Status >= 200 && (int)Status < 300;

        private Json _json;
        public Json Json => _json ?? (_json = Json.ParseOrMissing(System.Text.Encoding.UTF8.GetString(Bytes)));

        /// <summary>The provider's own words about a failure, when it gave any.</summary>
        public string Message => Json["message"].Text ?? Json["error"].Text ?? Json["errors"][0].Text;

        public string Describe() => $"HTTP {(int)Status}" + (Message != null ? $": {Message}" : "");
    }

    /// <summary>
    /// The plumbing SubDL's and SubSource's sources share: one HttpClient, a time limit that isn't taken for Stop, a
    /// little room between requests (both turn away clients that ask too fast), and waiting out an HTTP 429.
    /// </summary>
    public sealed class WebApi
    {
        private readonly HttpClient _http;
        private readonly string _who;
        private readonly string _userAgent;
        private readonly ILogger _log;
        private readonly TimeSpan _spacing;
        private readonly Func<TimeSpan, CancellationToken, Task> _wait;
        private readonly Func<DateTime> _now;
        private DateTime _last = DateTime.MinValue;

        /// <summary>The requests a minute / an hour set for this source on the Accounts tab, or null.</summary>
        public RequestPacer Pacer { get; set; }

        /// <param name="spacing">The least time between two requests.</param>
        public WebApi(string who, string userAgent, ILogger log, TimeSpan spacing, HttpMessageHandler handler = null,
            Func<TimeSpan, CancellationToken, Task> wait = null, Func<DateTime> now = null)
        {
            _who = who;
            _userAgent = userAgent;
            _log = log;
            _spacing = spacing;
            _wait = wait ?? ((time, ct) => Task.Delay(time, ct));
            _now = now ?? (() => DateTime.UtcNow);
            _http = handler == null ? new HttpClient() : new HttpClient(handler);
            _http.Timeout = TimeSpan.FromSeconds(60);
            _http.MaxResponseContentBufferSize = ZipSubtitles.MaxZipBytes + 1;
        }

        public string Who => _who;

        /// <summary>
        /// A GET. A 429 (asked too often) is waited out and asked again, up to three times; what comes back after that is
        /// returned as it is, for the source to decide (a day's limit, or a busy minute).
        /// </summary>
        /// <param name="headers">Sent with the request; never logged.</param>
        /// <exception cref="IOException">The provider couldn't be reached.</exception>
        /// <exception cref="TimeoutException">No answer in time, twice.</exception>
        public async Task<WebReply> Get(string url, IDictionary<string, string> headers, CancellationToken ct, int tooFastTries = 3)
        {
            for (var attempt = 1; ; attempt++)
            {
                var reply = await Once(url, headers, ct).ConfigureAwait(false);
                if ((int)reply.Status != 429 || attempt > tooFastTries) return reply;
                var wait = RetryAfter(reply) ?? TimeSpan.FromSeconds(5 * attempt);
                // A wait of more than two minutes is the day's or the hour's limit: no use waiting in a run.
                if (wait > TimeSpan.FromMinutes(2)) return reply;
                _log.Debug($"SubFinder: {_who} asked to slow down; waiting {(int)Math.Ceiling(wait.TotalSeconds)} s");
                await _wait(wait, ct).ConfigureAwait(false);
            }
        }

        /// <summary>The wait a 429 asks for, from its Retry-After header, or null.</summary>
        internal static TimeSpan? RetryAfter(WebReply reply)
        {
            if (!reply.Headers.TryGetValue("Retry-After", out var text) || string.IsNullOrWhiteSpace(text)) return null;
            if (int.TryParse(text.Trim(), out var seconds)) return TimeSpan.FromSeconds(Math.Max(1, seconds));
            if (DateTimeOffset.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var at))
            {
                var wait = at.UtcDateTime - DateTime.UtcNow;
                return wait > TimeSpan.Zero ? wait : TimeSpan.FromSeconds(1);
            }
            return null;
        }

        private async Task<WebReply> Once(string url, IDictionary<string, string> headers, CancellationToken ct)
        {
            // Room between requests, counted from the last one.
            var since = _now() - _last;
            if (_last != DateTime.MinValue && since < _spacing) await _wait(_spacing - since, ct).ConfigureAwait(false);
            if (Pacer != null) await Pacer.Take(ct).ConfigureAwait(false);

            for (var attempt = 1; ; attempt++)
            {
                _last = _now();
                using (var request = new HttpRequestMessage(HttpMethod.Get, url))
                {
                    request.Headers.TryAddWithoutValidation("User-Agent", _userAgent);
                    if (headers != null)
                        foreach (var h in headers) request.Headers.TryAddWithoutValidation(h.Key, h.Value);
                    try
                    {
                        using (var response = await _http.SendAsync(request, ct).ConfigureAwait(false))
                        {
                            var reply = new WebReply
                            {
                                Status = response.StatusCode,
                                ContentType = response.Content?.Headers?.ContentType?.MediaType
                            };
                            foreach (var h in response.Headers) reply.Headers[h.Key] = string.Join(",", h.Value);
                            if (response.Content != null)
                            {
                                foreach (var h in response.Content.Headers) reply.Headers[h.Key] = string.Join(",", h.Value);
                                reply.Bytes = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                            }
                            return reply;
                        }
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        // The time limit, not Stop: once more, then a failure like any other.
                        if (attempt == 1)
                        {
                            _log.Debug($"SubFinder: {_who} didn't answer within {(int)_http.Timeout.TotalSeconds} seconds; asking once more");
                            continue;
                        }
                        throw new TimeoutException($"{_who} didn't answer within {(int)_http.Timeout.TotalSeconds} seconds, twice");
                    }
                    catch (HttpRequestException ex)
                    {
                        throw new IOException($"{_who} couldn't be reached: {ex.Message}", ex);
                    }
                }
            }
        }

        /// <summary>The headers about request limits (names with "limit", "remaining" or "reset"), for the Test key button.</summary>
        public static List<string> LimitHeaders(WebReply reply) =>
            reply.Headers
                .Where(h => h.Key.IndexOf("limit", StringComparison.OrdinalIgnoreCase) >= 0
                            || h.Key.IndexOf("remaining", StringComparison.OrdinalIgnoreCase) >= 0
                            || h.Key.IndexOf("reset", StringComparison.OrdinalIgnoreCase) >= 0)
                .OrderBy(h => h.Key, StringComparer.OrdinalIgnoreCase)
                .Select(h => $"{h.Key}: {h.Value}")
                .ToList();
    }
}
