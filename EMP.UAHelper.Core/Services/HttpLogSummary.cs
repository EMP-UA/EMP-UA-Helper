// =============================================================================
// EMP UA Helper — HttpLogSummary.cs
// Автор / Author: EMP_UA (https://github.com/EMP-UA/EMP-UA-Helper)
// Підтримати / Donate: https://ko-fi.com/emp_ua
// Ліцензія / License: GPL-3.0
// =============================================================================
// UA: Перетворює тіла HTTP-запитів і відповідей Telegram та Discord на
//     короткі технічні підсумки для логу. Вміст повідомлення (текст, назва,
//     підпис) у підсумок не потрапляє: лише довжина, кількість посилань і
//     розмітки, ID відео та короткий хеш тексту. Хеш дозволяє зіставити
//     рядок логу із записом історії повідомлень, не розкриваючи текст.
// EN: Turns Telegram and Discord HTTP request and response bodies into short
//     technical summaries for the log. The message content (text, title,
//     caption) never reaches a summary: only the length, the number of links
//     and markup elements, the video ID and a short text hash. The hash lets
//     a log line be matched with a message history entry without exposing
//     the text.
// =============================================================================
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace EMP.UAHelper.Core.Services
{
    // UA: Підсумок запиту: текст рядка логу, ID відео (якщо є) і мітка
    //     чату/каналу для порівняння послідовних відправок
    // EN: A request summary: the log line text, the video ID (if any) and a
    //     chat/channel label for comparing consecutive sends
    internal readonly record struct RequestSummary(string Text, string? VideoId, string? Channel);

    internal static partial class HttpLogSummary
    {
        // UA: Максимальна довжина тексту помилки платформи в логу
        // EN: Maximum length of a platform error text in the log
        public const int MaxErrorTextLength = 500;

        [GeneratedRegex(@"https?://[^\s<>""')\]]+")]
        private static partial Regex LinkPattern();

        [GeneratedRegex(@"<[A-Za-z][^>]*>")]
        private static partial Regex HtmlTagPattern();

        [GeneratedRegex(@"\*\*|__|~~|\|\||`")]
        private static partial Regex MarkdownMarkerPattern();

        [GeneratedRegex(@"<(?:@[&!]?|#)\d+>|@everyone|@here")]
        private static partial Regex MentionPattern();

        [GeneratedRegex(@"(?:youtu\.be/|youtube\.com/(?:watch\?(?:[^\s""<>]*&)?v=|live/|shorts/))(?<id>[A-Za-z0-9_-]{11})")]
        private static partial Regex VideoIdPattern();

        // UA: Перші 8 hex-символів SHA-256 тексту
        // EN: The first 8 hex characters of the text's SHA-256
        public static string Hash(string text)
            => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..8].ToLowerInvariant();

        // UA: ID відео з першого рядка, що містить YouTube-посилання
        // EN: The video ID from the first string that contains a YouTube link
        public static string? FirstVideoId(params string?[] candidates)
        {
            foreach (var candidate in candidates)
            {
                if (string.IsNullOrEmpty(candidate)) continue;
                var match = VideoIdPattern().Match(candidate);
                if (match.Success) return match.Groups["id"].Value;
            }

            return null;
        }

        // UA: Один рядок без переносів, обрізаний до ліміту
        // EN: A single line without line breaks, cut to the limit
        public static string Clean(string text, int maxLength = MaxErrorTextLength)
        {
            var flat = text.Replace("\r", " ").Replace("\n", " ");
            return flat.Length > maxLength ? flat[..maxLength] + "…" : flat;
        }

        // ---------------------------------------------------------------------
        // UA: Telegram
        // EN: Telegram
        // ---------------------------------------------------------------------

        public static RequestSummary TelegramRequest(string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                    return new RequestSummary(Opaque(json), null, null);

                var parts = new List<string>();
                string? channel = null;

                if (root.TryGetProperty("chat_id", out var chat))
                {
                    channel = ChatLabel(chat);
                    parts.Add($"chat={channel}");
                }

                var mode = GetString(root, "parse_mode");
                if (mode != null) parts.Add($"mode={mode}");

                var text = GetString(root, "text") ?? GetString(root, "caption");
                if (text == null)
                {
                    parts.Add($"keys={string.Join(",", root.EnumerateObject().Select(p => p.Name))}");
                    return new RequestSummary(string.Join(" ", parts), null, channel);
                }

                parts.Add(TextStats(text, HtmlTagPattern()));

                string? previewUrl = null;
                if (root.TryGetProperty("link_preview_options", out var preview) && preview.ValueKind == JsonValueKind.Object)
                {
                    previewUrl = GetString(preview, "url");
                    parts.Add($"preview={DescribePreview(preview)}");
                }
                else
                {
                    parts.Add("preview=default");
                }

                var videoId = FirstVideoId(previewUrl, text);
                return new RequestSummary(string.Join(" ", parts), videoId, channel);
            }
            catch (JsonException)
            {
                return new RequestSummary(Opaque(json), null, null);
            }
        }

        public static string TelegramSuccess(string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (!doc.RootElement.TryGetProperty("result", out var result))
                    return Opaque(json);

                if (result.ValueKind == JsonValueKind.Array)
                    return $"ok messages={result.GetArrayLength()}";

                if (result.ValueKind != JsonValueKind.Object || !result.TryGetProperty("message_id", out var id))
                    return $"ok result={result.ValueKind.ToString().ToLowerInvariant()}";

                var parts = new List<string> { $"ok message_id={id.GetRawText()}" };

                if (result.TryGetProperty("entities", out var entities) && entities.ValueKind == JsonValueKind.Array)
                    parts.Add($"entities={entities.GetArrayLength()}");

                if (result.TryGetProperty("photo", out _))
                    parts.Add("photo=yes");

                if (result.TryGetProperty("link_preview_options", out var preview) && preview.ValueKind == JsonValueKind.Object)
                    parts.Add($"preview={DescribePreview(preview)}");
                else
                    parts.Add("preview=none");

                return string.Join(" ", parts);
            }
            catch (JsonException)
            {
                return Opaque(json);
            }
        }

        public static string TelegramError(string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                    return Clean(json);

                var parts = new List<string>();
                if (root.TryGetProperty("error_code", out var code))
                    parts.Add($"error_code={code.GetRawText()}");

                var description = GetString(root, "description");
                if (description != null)
                    parts.Add($"description=\"{Clean(description)}\"");

                if (root.TryGetProperty("parameters", out var parameters)
                    && parameters.ValueKind == JsonValueKind.Object
                    && parameters.TryGetProperty("retry_after", out var retry))
                    parts.Add($"retry_after={retry.GetRawText()}");

                return parts.Count == 0 ? Clean(json) : string.Join(" ", parts);
            }
            catch (JsonException)
            {
                return Clean(json);
            }
        }

        // ---------------------------------------------------------------------
        // UA: Discord
        // EN: Discord
        // ---------------------------------------------------------------------

        public static RequestSummary DiscordRequest(string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                    return new RequestSummary(Opaque(json), null, null);

                var parts = new List<string>();
                var content = GetString(root, "content");
                if (content != null)
                {
                    parts.Add(TextStats(content, MarkdownMarkerPattern()));
                    parts.Add($"mentions={MentionPattern().Matches(content).Count}");
                }

                string? embedUrl = null;
                if (root.TryGetProperty("embeds", out var embeds) && embeds.ValueKind == JsonValueKind.Array)
                {
                    parts.Add($"embeds={embeds.GetArrayLength()}");
                    foreach (var embed in embeds.EnumerateArray())
                    {
                        if (embed.ValueKind != JsonValueKind.Object) continue;
                        embedUrl = GetString(embed, "url");
                        if (embedUrl != null) break;
                    }
                }

                if (parts.Count == 0)
                    parts.Add($"keys={string.Join(",", root.EnumerateObject().Select(p => p.Name))}");

                return new RequestSummary(string.Join(" ", parts), FirstVideoId(embedUrl, content), null);
            }
            catch (JsonException)
            {
                return new RequestSummary(Opaque(json), null, null);
            }
        }

        public static string DiscordSuccess(string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                    return Opaque(json);

                var parts = new List<string> { "ok" };
                var id = GetString(root, "id");
                if (id != null) parts.Add($"message_id={id}");

                if (root.TryGetProperty("embeds", out var embeds) && embeds.ValueKind == JsonValueKind.Array)
                    parts.Add($"embeds={embeds.GetArrayLength()}");

                if (root.TryGetProperty("attachments", out var attachments) && attachments.ValueKind == JsonValueKind.Array)
                    parts.Add($"attachments={attachments.GetArrayLength()}");

                return string.Join(" ", parts);
            }
            catch (JsonException)
            {
                return Opaque(json);
            }
        }

        public static string DiscordError(string json) => Clean(json);

        // ---------------------------------------------------------------------
        // UA: Допоміжні функції
        // EN: Helpers
        // ---------------------------------------------------------------------

        private static string TextStats(string text, Regex markup)
            => $"len={text.Length.ToString(CultureInfo.InvariantCulture)} links={LinkPattern().Matches(text).Count} markup={markup.Matches(text).Count} hash={Hash(text)}";

        private static string Opaque(string json)
            => $"(json, {json.Length.ToString(CultureInfo.InvariantCulture)} chars)";

        // UA: @канал → "channel"; числовий ідентифікатор → "id…<останні 4
        //     цифри>", щоб розрізняти чати, не розкриваючи ідентифікатор
        // EN: @channel → "channel"; a numeric identifier → "id…<last 4
        //     digits>", to tell chats apart without exposing the identifier
        private static string ChatLabel(JsonElement chat)
        {
            var raw = chat.ValueKind == JsonValueKind.String ? chat.GetString() ?? string.Empty : chat.GetRawText();
            if (raw.StartsWith('@')) return "channel";
            var digits = new string(raw.Where(char.IsDigit).ToArray());
            return digits.Length > 4 ? $"id…{digits[^4..]}" : $"id…{digits}";
        }

        private static string DescribePreview(JsonElement preview)
        {
            if (GetBool(preview, "is_disabled")) return "off";

            var flags = new List<string> { "on" };
            if (GetBool(preview, "prefer_large_media")) flags.Add("large");
            if (GetBool(preview, "show_above_text")) flags.Add("above");
            if (GetString(preview, "url") != null) flags.Add("url");
            return string.Join(",", flags);
        }

        private static string? GetString(JsonElement element, string name)
            => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;

        private static bool GetBool(JsonElement element, string name)
            => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
    }
}
