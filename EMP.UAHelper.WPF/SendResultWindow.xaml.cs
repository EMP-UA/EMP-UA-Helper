// Author: EMP_UA | https://github.com/EMP-UA/EMP-UA-Helper
// Donate: https://ko-fi.com/emp_ua
// UA: Вікно результату відправки. Отримує вже підготовлені рядки
//     (SendResultRow) і лише відображає їх: на кожну платформу картка з
//     кольоровою рамкою, великим статусом, приміткою та ID повідомлення.
// EN: The send-result window. It receives ready-made rows (SendResultRow)
//     and only displays them: one card per platform with a colored border,
//     a large status, a note and the message ID.

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Orientation = System.Windows.Controls.Orientation;

namespace EMP.UAHelper.WPF
{
    // UA: Один рядок результату: платформа, статус, успіх, примітка/помилка, ID
    // EN: One result row: platform, status, success flag, note/error, ID
    internal sealed record SendResultRow(
        string Platform,
        string Status,
        bool Success,
        string? Detail,
        string? IdText);

    public partial class SendResultWindow : Window
    {
        internal SendResultWindow(
            Window owner,
            string title,
            string header,
            bool allOk,
            IReadOnlyList<SendResultRow> rows,
            string? sourceNote,
            string okText)
        {
            InitializeComponent();

            Owner = owner;
            Title = title;
            BtnOk.Content = okText;

            TxtHeader.Text = header;
            TxtHeader.SetResourceReference(TextBlock.ForegroundProperty,
                allOk ? ThemeKeys.StatusGreen : ThemeKeys.StatusRed);

            foreach (var row in rows)
                PanelRows.Children.Add(BuildCard(row));

            if (!string.IsNullOrEmpty(sourceNote))
            {
                TxtSource.Text = $"ℹ {sourceNote}";
                TxtSource.Visibility = Visibility.Visible;
            }

            Loaded += (_, _) => BtnOk.Focus();
        }

        // UA: Картка платформи: у першому рядку назва та статус, далі —
        //     примітка/помилка та ID. Відступи між рядками збільшені для читабельності.
        // EN: A platform card: name and status on the first line, then the
        //     note/error and the ID. Line spacing is increased for readability.
        private static Border BuildCard(SendResultRow row)
        {
            var accentKey = row.Success ? ThemeKeys.StatusGreen : ThemeKeys.StatusRed;

            var head = new StackPanel { Orientation = Orientation.Horizontal };
            head.Children.Add(WithForeground(new TextBlock
            {
                Text = row.Platform,
                FontSize = 19,
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 0, 14, 0)
            }, ThemeKeys.TextPrim));
            head.Children.Add(WithForeground(new TextBlock
            {
                Text = row.Status,
                FontSize = 19,
                FontWeight = FontWeights.SemiBold
            }, accentKey));

            var body = new StackPanel();
            body.Children.Add(head);

            if (!string.IsNullOrEmpty(row.Detail))
                body.Children.Add(WithForeground(new TextBlock
                {
                    Text = row.Success ? $"ℹ {row.Detail}" : row.Detail,
                    FontSize = 15,
                    TextWrapping = TextWrapping.Wrap,
                    LineHeight = 22,
                    Margin = new Thickness(0, 8, 0, 0)
                }, row.Success ? ThemeKeys.AccentText : ThemeKeys.StatusRedSoft));

            if (!string.IsNullOrEmpty(row.IdText))
                body.Children.Add(WithForeground(new TextBlock
                {
                    Text = row.IdText,
                    FontSize = 14,
                    Margin = new Thickness(0, 8, 0, 0)
                }, ThemeKeys.TextSec));

            var card = new Border
            {
                BorderThickness = new Thickness(3, 1, 1, 1),
                Padding = new Thickness(18, 14, 18, 16),
                Margin = new Thickness(0, 0, 0, 12),
                Child = body
            };
            card.SetResourceReference(Border.BackgroundProperty, ThemeKeys.BgCard);
            card.SetResourceReference(Border.BorderBrushProperty, accentKey);
            return card;
        }

        private void BtnOk_Click(object sender, RoutedEventArgs e) => Close();

        // UA: Esc і Enter закривають вікно
        // EN: Esc and Enter close the window
        private void Window_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == Key.Escape || e.Key == Key.Enter) Close();
        }

        // UA: Колір тексту з теми (ThemeKeys) — оновлюється разом із темою
        // EN: Text color from the theme (ThemeKeys) — follows the theme
        private static TextBlock WithForeground(TextBlock text, string key)
        {
            text.SetResourceReference(TextBlock.ForegroundProperty, key);
            return text;
        }
    }
}
