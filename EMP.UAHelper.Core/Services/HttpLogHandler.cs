// =============================================================================
// EMP UA Helper — HttpLogHandler.cs
// Автор / Author: EMP_UA (https://github.com/EMP-UA/EMP-UA-Helper)
// Підтримати / Donate: https://ko-fi.com/emp_ua
// Ліцензія / License: GPL-3.0
// =============================================================================
// UA: Діагностичний HTTP-обробник для Telegram і Discord. Логує КОЖЕН
//     фактичний HTTP-запит — включно з автоматичними повторами бібліотеки
//     Telegram.Bot (RetryCount/RetryThreshold), невидимими для коду
//     програми. Для кожного запиту в лог потрапляють: ціль (метод API чи
//     вебхук), час початку, тривалість, HTTP-статус, заголовки
//     rate-limit та структурований підсумок запиту й відповіді (див.
//     HttpLogSummary): довжина тексту, кількість посилань і розмітки, ID
//     відео, короткий хеш тексту, параметри прев'ю, ID повідомлення,
//     опис помилки платформи. Для YouTube-посилань додається інтервал від
//     попереднього запиту з тим самим відео та ознака, що той запит ішов в
//     інший чат чи канал.
//     Вміст повідомлень у лог НЕ потрапляє. Секрети (токен бота, токен
//     вебхука) також: повний URL не логується — лише його безпечний опис,
//     а будь-який текст додатково проходить через функцію очищення.
// EN: Diagnostic HTTP handler for Telegram and Discord. Logs EVERY actual
//     HTTP request — including the Telegram.Bot library's automatic retries
//     (RetryCount/RetryThreshold), invisible to the application code. For
//     each request the log gets: the target (API method or webhook), start
//     time, duration, HTTP status, rate-limit headers and a structured
//     summary of the request and response (see HttpLogSummary): text
//     length, number of links and markup elements, video ID, a short text
//     hash, preview options, message ID, the platform's error description.
//     For YouTube links the interval since the previous request with the
//     same video is added, plus a flag telling whether that request went to
//     a different chat or channel.
//     Message content does NOT reach the log. Neither do secrets (bot
//     token, webhook token): the full URL isn't logged — only a safe
//     description of it — and any text additionally goes through the
//     scrubbing function.
// =============================================================================
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net.Http;
using System.Text.RegularExpressions;

namespace EMP.UAHelper.Core.Services
{
    public sealed partial class HttpLogHandler : DelegatingHandler
    {
        // UA: Тіла довші за цей ліміт не розбираються — лише їхня довжина
        // EN: Bodies longer than this are not parsed — only their length
        private const int MaxParsedBodyLength = 200_000;

        // UA: Скільки різних відео пам'ятає лічильник інтервалів
        // EN: How many distinct videos the interval tracker remembers
        private const int MaxTrackedUrls = 64;

        // UA: Час і мітка чату останнього запиту з цим відео. Пам'ять процесу,
        //     спільна для всіх екземплярів обробника (сервіс перестворюється
        //     при зміні налаштувань); на диск не зберігається
        // EN: The time and chat label of the last request with this video.
        //     Process memory shared by all handler instances (the service is
        //     recreated on settings changes); never written to disk
        private static readonly ConcurrentDictionary<string, (DateTime At, string Channel)> LastByUrl = new();

        // UA: Заголовки rate-limit, які варто бачити в лозі. Discord надсилає
        //     X-RateLimit-* у кожній відповіді, Retry-After — при 429;
        //     Telegram передає retry_after у тілі відповіді
        // EN: Rate-limit headers worth seeing in the log. Discord sends
        //     X-RateLimit-* in every response and Retry-After on a 429;
        //     Telegram passes retry_after in the response body
        private static readonly string[] RateLimitHeaders =
        {
            "Retry-After",
            "X-RateLimit-Limit",
            "X-RateLimit-Remaining",
            "X-RateLimit-Reset-After",
            "X-RateLimit-Scope",
            "X-RateLimit-Global"
        };

        private readonly CrashLogService _log;
        private readonly string _tag;
        private readonly Func<Uri?, string> _describeTarget;
        private readonly Func<string, string> _redact;
        private readonly Func<string, RequestSummary> _summarizeRequest;
        private readonly Func<string, string> _summarizeSuccess;
        private readonly Func<string, string> _summarizeError;

        private HttpLogHandler(CrashLogService log, string tag,
            Func<Uri?, string> describeTarget, Func<string, string> redact,
            Func<string, RequestSummary> summarizeRequest,
            Func<string, string> summarizeSuccess, Func<string, string> summarizeError)
            : base(new HttpClientHandler())
        {
            _log = log;
            _tag = tag;
            _describeTarget = describeTarget;
            _redact = redact;
            _summarizeRequest = summarizeRequest;
            _summarizeSuccess = summarizeSuccess;
            _summarizeError = summarizeError;
        }

        // UA: Telegram: URL має вигляд /bot<токен>/<метод> — у лог іде лише
        //     назва методу, а токен вирізається з будь-якого тексту
        // EN: Telegram: the URL looks like /bot<token>/<method> — only the
        //     method name goes to the log, and the token is cut from any text
        public static HttpLogHandler ForTelegram(CrashLogService log, string botToken)
            => new(log, "TG-HTTP",
                uri =>
                {
                    var last = uri?.Segments.LastOrDefault();
                    return string.IsNullOrEmpty(last) ? "?" : last.Trim('/');
                },
                text => string.IsNullOrEmpty(botToken) ? text : text.Replace(botToken, "***"),
                HttpLogSummary.TelegramRequest, HttpLogSummary.TelegramSuccess, HttpLogSummary.TelegramError);

        // UA: Discord: URL має вигляд /api/webhooks/<id>/<токен>. У лог іде
        //     лише "webhook …<останні 4 цифри id>" (щоб розрізняти канали) і
        //     query-рядок; токен вебхука вирізається з будь-якого тексту
        // EN: Discord: the URL looks like /api/webhooks/<id>/<token>. Only
        //     "webhook …<last 4 digits of id>" (to tell channels apart) and the
        //     query string go to the log; the webhook token is cut from any text
        public static HttpLogHandler ForDiscord(CrashLogService log)
            => new(log, "DC-HTTP",
                uri =>
                {
                    if (uri == null) return "?";
                    var match = DiscordWebhookPath().Match(uri.AbsolutePath);
                    if (!match.Success) return "?";
                    var id = match.Groups["id"].Value;
                    var shortId = id.Length > 4 ? id[^4..] : id;
                    return $"webhook …{shortId}{uri.Query}";
                },
                text => DiscordWebhookPath().Replace(text, "/api/webhooks/***"),
                HttpLogSummary.DiscordRequest, HttpLogSummary.DiscordSuccess, HttpLogSummary.DiscordError);

        [GeneratedRegex(@"/api/webhooks/(?<id>\d+)/[A-Za-z0-9_\-\.]+")]
        private static partial Regex DiscordWebhookPath();

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var target = _describeTarget(request.RequestUri);
            var requestBody = await ReadBodyAsync(request.Content);

            string requestLine;
            if (requestBody.Json != null)
            {
                var summary = _summarizeRequest(requestBody.Json);
                requestLine = $"{summary.Text}{DescribeSameUrl(summary.VideoId, summary.Channel ?? target)}";
            }
            else
            {
                requestLine = requestBody.Placeholder;
            }

            await SafeLogAsync(false, $"[{_tag}] → {request.Method} {target} {requestLine}");

            var stopwatch = Stopwatch.StartNew();
            HttpResponseMessage response;
            try
            {
                response = await base.SendAsync(request, cancellationToken);
            }
            catch (Exception ex)
            {
                stopwatch.Stop();
                await SafeLogAsync(true,
                    $"[{_tag}] ✗ {target}: мережевий виняток / network exception, {stopwatch.ElapsedMilliseconds} ms — {ex.GetType().Name}: {ex.Message}");
                throw;
            }

            stopwatch.Stop();
            var statusLine = $"[{_tag}] ← {target}: HTTP {(int)response.StatusCode}, {stopwatch.ElapsedMilliseconds} ms{FormatRateLimitHeaders(response)}";
            var responseBody = await ReadBodyAsync(response.Content);

            if (response.IsSuccessStatusCode)
            {
                await SafeLogAsync(false,
                    responseBody.Json != null ? $"{statusLine} — {_summarizeSuccess(responseBody.Json)}" : statusLine);
            }
            else
            {
                var detail = responseBody.Json != null ? _summarizeError(responseBody.Json) : responseBody.Placeholder;
                await SafeLogAsync(true, $"{statusLine} — {detail}");
            }

            return response;
        }

        private static string FormatRateLimitHeaders(HttpResponseMessage response)
        {
            var parts = new List<string>();
            foreach (var name in RateLimitHeaders)
            {
                if (response.Headers.TryGetValues(name, out var values))
                    parts.Add($"{name}={string.Join(",", values)}");
            }

            return parts.Count == 0 ? string.Empty : $" [{string.Join("; ", parts)}]";
        }

        // UA: JSON і текст читаються з буфера (повторне читання бібліотекою
        //     лишається можливим); multipart і зображення не читаються —
        //     у лог іде лише тип і розмір. Json — очищений від секретів
        //     текст для розбору, Placeholder — рядок для логу, коли розбір
        //     неможливий
        // EN: JSON and text are read from a buffer (the library can still
        //     read them again); multipart and images aren't read — only the
        //     type and size go to the log. Json is the secret-free text to
        //     parse, Placeholder is the log string when parsing isn't possible
        private async Task<(string? Json, string Placeholder)> ReadBodyAsync(HttpContent? content)
        {
            const string noBody = "(без тіла / no body)";
            if (content == null) return (null, noBody);

            try
            {
                var mediaType = content.Headers.ContentType?.MediaType ?? string.Empty;
                if (mediaType.Length == 0 && content.Headers.ContentLength is null or 0)
                    return (null, noBody);

                if (!mediaType.Contains("json") && !mediaType.StartsWith("text/"))
                    return (null, $"({mediaType}, {content.Headers.ContentLength?.ToString() ?? "?"} B)");

                await content.LoadIntoBufferAsync();
                var body = _redact(await content.ReadAsStringAsync());
                if (body.Length == 0) return (null, noBody);

                return body.Length > MaxParsedBodyLength
                    ? (null, $"({mediaType}, {body.Length.ToString(CultureInfo.InvariantCulture)} chars)")
                    : (body, string.Empty);
            }
            catch (Exception ex)
            {
                return (null, $"(тіло не прочитано / body not read: {ex.GetType().Name})");
            }
        }

        // UA: Для запиту з YouTube-посиланням повертає ID відео, інтервал від
        //     попереднього запиту з тим самим відео (sameUrl=+…) і ознаку,
        //     чи той запит ішов у той самий чат (prevChat=same/other)
        // EN: For a request with a YouTube link returns the video ID, the
        //     interval since the previous request with the same video
        //     (sameUrl=+…) and whether that request went to the same chat
        //     (prevChat=same/other)
        private string DescribeSameUrl(string? videoId, string channel)
        {
            if (videoId == null) return string.Empty;

            var now = DateTime.UtcNow;
            var key = $"{_tag}:{videoId}";
            var result = LastByUrl.TryGetValue(key, out var previous)
                ? $" yt={videoId} sameUrl=+{FormatInterval(now - previous.At)} prevChat={(previous.Channel == channel ? "same" : "other")}"
                : $" yt={videoId} sameUrl=first";

            LastByUrl[key] = (now, channel);

            if (LastByUrl.Count > MaxTrackedUrls)
            {
                var surplus = LastByUrl.Count - MaxTrackedUrls;
                foreach (var oldest in LastByUrl.OrderBy(pair => pair.Value.At).Take(surplus).Select(pair => pair.Key).ToList())
                    LastByUrl.TryRemove(oldest, out _);
            }

            return result;
        }

        private static string FormatInterval(TimeSpan interval)
            => interval.TotalSeconds < 60
                ? $"{interval.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture)}s"
                : $"{(int)interval.TotalMinutes}m{interval.Seconds:00}s";

        // UA: Збій логування не повинен впливати на сам запит
        // EN: A logging failure must not affect the request itself
        private async Task SafeLogAsync(bool isWarning, string message)
        {
            try
            {
                var clean = _redact(message);
                if (isWarning) await _log.LogWarningAsync(clean);
                else await _log.LogInfoAsync(clean);
            }
            catch
            {
            }
        }
    }
}
