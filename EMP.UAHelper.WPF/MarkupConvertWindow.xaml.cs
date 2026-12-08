// Author: EMP_UA | https://github.com/EMP-UA/EMP-UA-Helper
// Donate: https://ko-fi.com/emp_ua
// UA: Вікно перенесення тексту між платформами. Отримує готовий результат
//     MarkupConverter і лише показує його: текст, довжину відносно ліміту
//     та зрозумілі попередження. "Вставити" закриває вікно з DialogResult =
//     true — саме поле платформи змінює вікно-власник.
// EN: The text transfer window between platforms. It receives a finished
//     MarkupConverter result and only displays it: the text, the length
//     against the limit and readable warnings. "Insert" closes the window
//     with DialogResult = true — the owner window changes the platform field.

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using EMP.UAHelper.Core.Models;
using EMP.UAHelper.Core.Services;

namespace EMP.UAHelper.WPF
{
    public partial class MarkupConvertWindow : Window
    {
        // UA: Кольори рядків — ключі теми, тож вони оновлюються разом із темою
        // EN: Line colors are theme keys, so they follow the theme
        private const string Info = ThemeKeys.AccentText;
        private const string Risk = ThemeKeys.StatusAmber;
        private const string Over = ThemeKeys.StatusRed;
        private const string Normal = ThemeKeys.TextSec;
        private const string Clean = ThemeKeys.StatusGreen;

        private readonly LocalizationService _loc;
        private readonly MarkupConversionResult _result;
        private readonly string _targetName;

        internal MarkupConvertWindow(
            Window owner,
            LocalizationService loc,
            MarkupConversionResult result,
            string sourceName,
            string targetName,
            bool targetHasText)
        {
            InitializeComponent();

            Owner = owner;
            _loc = loc;
            _result = result;
            _targetName = targetName;

            Title = _loc.Get("send.raw.convert.title");
            TxtHeader.Text = $"{sourceName} → {targetName}";
            TxtResultLabel.Text = string.Format(_loc.Get("send.raw.convert.result_label"), targetName);
            ResultBox.Text = result.Text;

            // UA: Для Telegram довжина рахується без тегів (так рахує сам
            //     Telegram), для Discord — разом із розміткою
            // EN: For Telegram the length is counted without tags (the way
            //     Telegram itself counts it), for Discord — markup included
            var lengthKey = targetName == "Telegram" ? "send.raw.convert.length_telegram" : "send.raw.convert.length";
            TxtLength.Text = string.Format(_loc.Get(lengthKey), result.Length, result.Limit);
            TxtLength.SetResourceReference(TextBlock.ForegroundProperty, result.Length > result.Limit ? Over : Normal);

            TxtWarningsLabel.Text = _loc.Get("send.raw.convert.warnings_label");
            if (result.Warnings.Count == 0)
            {
                PanelWarnings.Children.Add(Line(_loc.Get("send.raw.convert.no_warnings"), Clean));
            }
            else
            {
                foreach (var warning in result.Warnings)
                    PanelWarnings.Children.Add(Line("• " + Describe(warning), KeyFor(warning.Kind)));
            }

            if (targetHasText)
            {
                TxtReplaceNote.Text = string.Format(_loc.Get("send.raw.convert.replace_note"), targetName);
                TxtReplaceNote.Visibility = Visibility.Visible;
            }

            BtnCopy.Content = _loc.Get("send.raw.convert.copy");
            BtnCancel.Content = _loc.Get("app.cancel");
            BtnApply.Content = string.Format(_loc.Get("send.raw.convert.apply"), targetName);

            TextBoxClipboard.Attach(ResultBox, _loc, null, ClipboardLog);
            Loaded += (_, _) => BtnApply.Focus();
        }

        // UA: Текст попередження за видом; приклади фрагментів — через кому
        // EN: The warning text by kind; sample fragments — comma-separated
        private string Describe(MarkupWarning warning)
        {
            var samples = string.Join(", ", warning.Samples);
            return warning.Kind switch
            {
                MarkupWarningKind.SourceMarkupInvalid => string.Format(_loc.Get("send.raw.convert.warn.source_invalid"), samples),
                MarkupWarningKind.MentionRemoved => string.Format(_loc.Get("send.raw.convert.warn.mention_removed"), samples),
                MarkupWarningKind.MassMention => string.Format(_loc.Get("send.raw.convert.warn.mass_mention"), samples),
                MarkupWarningKind.HeadingToBold => string.Format(_loc.Get("send.raw.convert.warn.heading"), samples),
                MarkupWarningKind.SubtextToPlain => _loc.Get("send.raw.convert.warn.subtext"),
                MarkupWarningKind.ExpandableQuoteFlattened => _loc.Get("send.raw.convert.warn.expandable_quote"),
                MarkupWarningKind.PremiumEmojiToText => string.Format(_loc.Get("send.raw.convert.warn.premium_emoji"), samples),
                MarkupWarningKind.TimeApproximated => string.Format(_loc.Get("send.raw.convert.warn.time_approximated"), samples),
                MarkupWarningKind.TimeToText => string.Format(_loc.Get("send.raw.convert.warn.time_to_text"), samples),
                MarkupWarningKind.TimeMovedOutOfFormatting => string.Format(_loc.Get("send.raw.convert.warn.time_moved"), samples),
                MarkupWarningKind.LinkToText => string.Format(_loc.Get("send.raw.convert.warn.link_to_text"), samples),
                MarkupWarningKind.CodeFenceInCode => _loc.Get("send.raw.convert.warn.code_fence"),
                MarkupWarningKind.NestingUncertain => string.Format(_loc.Get("send.raw.convert.warn.nesting"), samples),
                MarkupWarningKind.LimitExceeded => string.Format(_loc.Get("send.raw.limit.line"), _targetName, warning.Length, warning.Limit),
                MarkupWarningKind.ResultDiffers => _loc.Get("send.raw.convert.warn.result_differs"),
                _ => warning.Kind.ToString()
            };
        }

        // UA: Колір рядка: StatusRed — ліміт перевищено, StatusAmber — ризик для
        //     відправки або відображення, AccentText — очікувана зміна формату
        // EN: Line color: StatusRed — limit exceeded, StatusAmber — a risk for
        //     sending or display, AccentText — an expected format change
        private static string KeyFor(MarkupWarningKind kind) => kind switch
        {
            MarkupWarningKind.LimitExceeded => Over,
            MarkupWarningKind.SourceMarkupInvalid or MarkupWarningKind.MassMention or
                MarkupWarningKind.NestingUncertain or MarkupWarningKind.ResultDiffers => Risk,
            _ => Info
        };

        private static TextBlock Line(string text, string colorKey)
        {
            var line = new TextBlock
            {
                Text = text,
                FontSize = 14,
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 21,
                Margin = new Thickness(0, 2, 0, 2)
            };
            line.SetResourceReference(TextBlock.ForegroundProperty, colorKey);
            return line;
        }

        private void BtnCopy_Click(object sender, RoutedEventArgs e)
        {
            if (TextBoxClipboard.TrySetText(_result.Text, ClipboardLog))
                BtnCopy.Content = _loc.Get("send.raw.convert.copied");
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

        private void BtnApply_Click(object sender, RoutedEventArgs e) => DialogResult = true;

        // UA: Збої буфера обміну пишуться в лог
        // EN: Clipboard failures are written to the log
        private static void ClipboardLog(string message) =>
            _ = new CrashLogService().LogWarningAsync(message);
    }
}
