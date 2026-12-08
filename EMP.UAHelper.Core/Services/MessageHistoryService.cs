// =============================================================================
// EMP UA Helper — MessageHistoryService.cs
// Автор / Author: EMP_UA (https://github.com/EMP-UA/EMP-UA-Helper)
// Підтримати / Donate: https://ko-fi.com/emp_ua
// Ліцензія / License: GPL-3.0
// =============================================================================
// UA: Історія надісланих повідомлень ручного режиму — файл history.json поруч
//     з exe (окремо від appsettings.json). Найновіші записи першими; кількість
//     обмежена налаштуванням AppSettings.MessageHistoryLimit. Той самий текст
//     для обох платформ не дублюється — запис піднімається нагору. Пошкоджений
//     файл не зупиняє програму: історія починається з порожньої.
// EN: Manual-mode sent message history — a history.json file next to the exe
//     (separate from appsettings.json). Newest entries first; the count is
//     capped by the AppSettings.MessageHistoryLimit setting. The same text for
//     both platforms is not duplicated — the entry moves to the top. A corrupted
//     file doesn't stop the app: history simply starts empty.
// =============================================================================
using EMP.UAHelper.Core.Models;
using System.Text.Json;

namespace EMP.UAHelper.Core.Services
{
    public class MessageHistoryService
    {
        // UA: Ім'я файлу історії — також у .gitignore і в перевірці релізу
        // EN: The history file name — also listed in .gitignore and the release check
        public const string FileName = "history.json";

        // UA: Типова й максимальна кількість записів (0 — історію вимкнено)
        // EN: Default and maximum number of entries (0 — history disabled)
        public const int DefaultLimit = 5;
        public const int MaxLimit = 20;

        // UA: Найбільша довжина тексту однієї платформи в записі (UTF-16).
        //     Discord приймає до 2000 символів, Telegram — до 4096 без тегів;
        //     запас покриває розмітку. Довший текст не зберігається.
        // EN: The maximum length of one platform's text in an entry (UTF-16).
        //     Discord accepts up to 2000 characters, Telegram up to 4096
        //     without tags; the margin covers the markup. Longer text is not stored.
        public const int MaxTextLength = 16384;

        // UA: Файл, більший за цей розмір, вважається пошкодженим
        // EN: A file larger than this is treated as corrupted
        private const long MaxFileBytes = 2 * 1024 * 1024;

        private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

        private readonly string _path;

        public MessageHistoryService()
            : this(Path.Combine(AppContext.BaseDirectory, FileName))
        {
        }

        public MessageHistoryService(string path)
        {
            _path = path;
        }

        // UA: Значення з налаштувань, приведене до діапазону 0…MaxLimit
        // EN: The setting value clamped to the 0…MaxLimit range
        public static int NormalizeLimit(int value) => Math.Clamp(value, 0, MaxLimit);

        // UA: Записи історії, найновіші першими, не більше limit
        // EN: History entries, newest first, at most limit of them
        public List<MessageHistoryEntry> GetAll(int limit)
        {
            limit = NormalizeLimit(limit);
            return limit == 0 ? new List<MessageHistoryEntry>() : Load().Take(limit).ToList();
        }

        // UA: Додає запис про відправку. telegramText/discordText — текст, який
        //     отримав API (null — платформа не брала участі). Повертає false,
        //     якщо історію вимкнено або зберігати нічого.
        // EN: Adds a send entry. telegramText/discordText is the text the API
        //     received (null — the platform didn't take part). Returns false if
        //     history is disabled or there is nothing to store.
        public bool Add(string? telegramText, bool telegramSent,
                        string? discordText, bool discordSent,
                        int attachments, int limit)
        {
            limit = NormalizeLimit(limit);
            if (limit == 0) return false;

            var entry = new MessageHistoryEntry
            {
                SentAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                TelegramText = Storable(telegramText),
                DiscordText = Storable(discordText),
                TelegramHash = string.IsNullOrEmpty(telegramText) ? null : HttpLogSummary.Hash(telegramText),
                DiscordHash = string.IsNullOrEmpty(discordText) ? null : HttpLogSummary.Hash(discordText),
                TelegramSent = telegramSent && !string.IsNullOrEmpty(telegramText),
                DiscordSent = discordSent && !string.IsNullOrEmpty(discordText),
                Attachments = Math.Max(0, attachments)
            };

            if (entry.TelegramText == null && entry.DiscordText == null) return false;

            var entries = Load();

            // UA: Той самий вміст (обидва тексти) — попередній запис замінюється
            //     новим, підтвердження доставки об'єднуються
            // EN: The same content (both texts) — the previous entry is replaced
            //     by the new one, delivery confirmations are merged
            var same = entries.FindIndex(e =>
                string.Equals(e.TelegramText, entry.TelegramText, StringComparison.Ordinal) &&
                string.Equals(e.DiscordText, entry.DiscordText, StringComparison.Ordinal));
            if (same >= 0)
            {
                entry.TelegramSent |= entries[same].TelegramSent;
                entry.DiscordSent |= entries[same].DiscordSent;
                entries.RemoveAt(same);
            }

            entries.Insert(0, entry);
            Save(entries.Take(limit).ToList());
            return true;
        }

        // UA: Обрізає збережену історію до limit записів; 0 видаляє файл
        // EN: Trims the stored history to limit entries; 0 deletes the file
        public void Trim(int limit)
        {
            limit = NormalizeLimit(limit);
            if (!File.Exists(_path)) return;

            if (limit == 0)
            {
                Save(new List<MessageHistoryEntry>());
                return;
            }

            var entries = Load();
            if (entries.Count > limit) Save(entries.Take(limit).ToList());
        }

        private static string? Storable(string? text)
            => string.IsNullOrEmpty(text) || text.Length > MaxTextLength ? null : text;

        private List<MessageHistoryEntry> Load()
        {
            if (!File.Exists(_path)) return new List<MessageHistoryEntry>();

            try
            {
                if (new FileInfo(_path).Length > MaxFileBytes)
                    throw new InvalidDataException("history file is too large");

                var json = File.ReadAllText(_path);
                var entries = JsonSerializer.Deserialize<List<MessageHistoryEntry?>>(json) ?? new List<MessageHistoryEntry?>();

                // UA: Записи без тексту або з надто довгим текстом відкидаються
                // EN: Entries without text or with overly long text are dropped
                return entries
                    .OfType<MessageHistoryEntry>()
                    .Select(e =>
                    {
                        e.TelegramText = Storable(e.TelegramText);
                        e.DiscordText = Storable(e.DiscordText);
                        return e;
                    })
                    .Where(e => e.TelegramText != null || e.DiscordText != null)
                    .OrderByDescending(e => e.SentAt)
                    .Take(MaxLimit)
                    .ToList();
            }
            catch (Exception ex)
            {
                // UA: Пошкоджений/нечитабельний файл — не критично: історія
                //     починається з порожньої, файл перезапишеться при наступній
                //     відправці. У лог іде лише тип помилки, без вмісту.
                // EN: A corrupted/unreadable file is not critical: history starts
                //     empty and the file is overwritten on the next send. Only the
                //     error type goes to the log, never the content.
                _ = new CrashLogService().LogWarningAsync($"[History] {FileName} unreadable ({ex.GetType().Name}), starting empty");
                return new List<MessageHistoryEntry>();
            }
        }

        private void Save(List<MessageHistoryEntry> entries)
        {
            try
            {
                if (entries.Count == 0)
                {
                    if (File.Exists(_path)) File.Delete(_path);
                    return;
                }

                // UA: Запис через тимчасовий файл — обрив посеред запису не
                //     залишає напівзаписаний history.json
                // EN: Writing via a temporary file — an interruption mid-write
                //     doesn't leave a half-written history.json
                var temp = _path + ".tmp";
                File.WriteAllText(temp, JsonSerializer.Serialize(entries, JsonOptions));
                File.Move(temp, _path, overwrite: true);
            }
            catch (Exception ex)
            {
                // UA: Історія — допоміжна функція: збій запису не впливає на відправку
                // EN: History is an auxiliary feature: a write failure doesn't affect sending
                _ = new CrashLogService().LogWarningAsync($"[History] {FileName} not saved ({ex.GetType().Name})");
            }
        }
    }
}
