// =============================================================================
// EMP UA Helper — MessageHistoryEntry.cs
// Автор / Author: EMP_UA (https://github.com/EMP-UA/EMP-UA-Helper)
// Підтримати / Donate: https://ko-fi.com/emp_ua
// Ліцензія / License: GPL-3.0
// =============================================================================
// UA: Один запис історії повідомлень ручного режиму — текст кожної
//     платформи рівно в тому вигляді, у якому його отримав API (з розміткою
//     Telegram HTML / Discord Markdown). Токени, адреси вебхуків, ID чатів і
//     шляхи до зображень не зберігаються.
// EN: A single manual-mode message history entry — each platform's text
//     exactly as the API received it (with Telegram HTML / Discord Markdown
//     markup). Tokens, webhook URLs, chat IDs and image paths are not stored.
// =============================================================================
namespace EMP.UAHelper.Core.Models
{
    public class MessageHistoryEntry
    {
        // UA: Unix-час відправки (UTC)
        // EN: Send time as Unix time (UTC)
        public long SentAt { get; set; }

        // UA: Текст для Telegram (HTML) або null, якщо в Telegram не надсилалось
        // EN: The Telegram text (HTML), or null if nothing went to Telegram
        public string? TelegramText { get; set; }

        // UA: Текст для Discord (Markdown) або null, якщо в Discord не надсилалось
        // EN: The Discord text (Markdown), or null if nothing went to Discord
        public string? DiscordText { get; set; }

        // UA: Короткий хеш тексту — той самий, що в полі hash= технічного логу
        //     ([TG-HTTP]/[DC-HTTP]), для зв'язку запису з рядком логу
        // EN: A short text hash — the same as the hash= field of the technical
        //     log ([TG-HTTP]/[DC-HTTP]), linking the entry to its log line
        public string? TelegramHash { get; set; }
        public string? DiscordHash { get; set; }

        // UA: Чи підтвердила платформа доставку
        // EN: Whether the platform confirmed delivery
        public bool TelegramSent { get; set; }
        public bool DiscordSent { get; set; }

        // UA: Скільки зображень було прикріплено (самі файли не зберігаються)
        // EN: How many images were attached (the files themselves are not stored)
        public int Attachments { get; set; }
    }
}
