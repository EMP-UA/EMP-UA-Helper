// =============================================================================
// EMP UA Helper — MarkupConversion.cs
// Автор / Author: EMP_UA (https://github.com/EMP-UA/EMP-UA-Helper)
// Підтримати / Donate: https://ko-fi.com/emp_ua
// Ліцензія / License: GPL-3.0
// =============================================================================
// UA: Моделі перетворення розмітки між Telegram (HTML) і Discord (Markdown):
//     параметри, результат і попередження. Тексти попереджень формує
//     інтерфейс за видом попередження, тож модель не залежить від мови UI.
// EN: Models for markup conversion between Telegram (HTML) and Discord
//     (Markdown): options, result and warnings. Warning texts are built by
//     the UI from the warning kind, so the model does not depend on the UI
//     language.
// =============================================================================
namespace EMP.UAHelper.Core.Models
{
    // UA: Вид попередження. Кожен вид описує одну втрату або ризик, який
    //     користувач має побачити до відправки
    // EN: A warning kind. Each kind describes one loss or risk the user
    //     should see before sending
    public enum MarkupWarningKind
    {
        // UA: Вихідний Telegram-текст має помилки розмітки: непідтримувані,
        //     незакриті або зайві теги, неекранований символ <
        // EN: The source Telegram text has markup errors: unsupported,
        //     unclosed or stray tags, an unescaped < character
        SourceMarkupInvalid,

        // UA: Згадки, емодзі сервера й команди Discord прибрано — у Telegram
        //     аналога немає
        // EN: Discord mentions, server emoji and commands were removed —
        //     Telegram has no equivalent
        MentionRemoved,

        // UA: Результат для Discord містить @everyone або @here
        // EN: The Discord result contains @everyone or @here
        MassMention,

        // UA: Заголовки Discord стали жирним текстом
        // EN: Discord headings became bold text
        HeadingToBold,

        // UA: Дрібний текст Discord (-#) став звичайним
        // EN: Discord small text (-#) became plain text
        SubtextToPlain,

        // UA: Розкривна цитата Telegram стала звичайною
        // EN: A Telegram expandable quote became a regular quote
        ExpandableQuoteFlattened,

        // UA: Premium-емодзі Telegram замінено звичайним емодзі з тегу
        // EN: A Telegram premium emoji was replaced with the plain emoji
        //     from the tag
        PremiumEmojiToText,

        // UA: Формат мітки часу без точного відповідника замінено найближчим
        // EN: A timestamp format without an exact match was replaced with
        //     the closest one
        TimeApproximated,

        // UA: Мітку часу замінено звичайним текстом (поза допустимим
        //     діапазоном Telegram або всередині цитати чи посилання)
        // EN: A timestamp was replaced with plain text (outside Telegram's
        //     allowed range or inside a quote or a link)
        TimeToText,

        // UA: Мітку часу винесено за межі стилю тексту — у Telegram вона не
        //     вкладається в інші сутності
        // EN: A timestamp was moved outside a text style — in Telegram it
        //     cannot be nested in other entities
        TimeMovedOutOfFormatting,

        // UA: Посилання з адресою не http/https залишено звичайним текстом
        // EN: A link with a non-http/https address was left as plain text
        LinkToText,

        // UA: Блок коду містить ``` — між зворотними лапками вставлено
        //     символ нульової ширини, щоб блок не обірвався
        // EN: A code block contains ``` — a zero-width character was
        //     inserted between the backticks so the block is not cut short
        CodeFenceInCode,

        // UA: Вкладення, яке Telegram за документацією може не прийняти —
        //     варто перевірити тестовою відправкою
        // EN: Nesting that Telegram may reject according to its
        //     documentation — worth checking with a test send
        NestingUncertain,

        // UA: Після перетворення текст довший за ліміт платформи
        // EN: After conversion the text is longer than the platform limit
        LimitExceeded,

        // UA: Самоперевірка: повторний розбір результату не збігся з
        //     очікуваною структурою — текст треба переглянути вручну
        // EN: Self-check: parsing the result back did not match the
        //     expected structure — the text needs a manual review
        ResultDiffers
    }

    // UA: Попередження з прикладами фрагментів (без повторів, не більше
    //     кількох). Для LimitExceeded заповнені Length і Limit
    // EN: A warning with sample fragments (no duplicates, at most a few).
    //     Length and Limit are set for LimitExceeded
    public sealed record MarkupWarning(
        MarkupWarningKind Kind,
        IReadOnlyList<string> Samples,
        int Length = 0,
        int Limit = 0);

    // UA: Результат перетворення: готовий текст, його довжина за правилами
    //     цільової платформи, ліміт і попередження
    // EN: The conversion result: the finished text, its length by the target
    //     platform's rules, the limit and the warnings
    public sealed record MarkupConversionResult(
        string Text,
        int Length,
        int Limit,
        IReadOnlyList<MarkupWarning> Warnings);

    // UA: Параметри перетворення.
    //     TimeZone — часовий пояс для запасного тексту всередині <tg-time>.
    //     Now — поточний момент для перевірки діапазону міток часу Telegram.
    //     TelegramHasAttachments — ліміт Telegram 1024 (підпис) замість 4096.
    //     NewLine — розрив рядка в результаті (у полі WPF — "\r\n")
    // EN: Conversion options.
    //     TimeZone — the time zone for the fallback text inside <tg-time>.
    //     Now — the current moment for Telegram's timestamp range check.
    //     TelegramHasAttachments — Telegram limit 1024 (caption) instead of 4096.
    //     NewLine — the line break in the result (a WPF field uses "\r\n")
    public sealed record MarkupConversionOptions
    {
        public TimeZoneInfo TimeZone { get; init; } = TimeZoneInfo.Utc;
        public DateTimeOffset Now { get; init; } = DateTimeOffset.UtcNow;
        public bool TelegramHasAttachments { get; init; }
        public string NewLine { get; init; } = "\n";
    }
}
