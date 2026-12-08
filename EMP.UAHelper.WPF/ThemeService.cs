// =============================================================================
// EMP UA Helper — ThemeService.cs
// Автор / Author: EMP_UA (https://github.com/EMP-UA/EMP-UA-Helper)
// Підтримати / Donate: https://ko-fi.com/emp_ua
// Ліцензія / License: GPL-3.0
// =============================================================================
// UA: Перемикання теми інтерфейсу. Словник кольорів теми (Themes/*.xaml)
//     лежить у MergedDictionaries застосунку; заміна цього словника
//     оновлює всі відкриті вікна, бо кольори в них підключені через
//     DynamicResource / SetResourceReference — перезапуск не потрібен
// EN: UI theme switching. The theme color dictionary (Themes/*.xaml) sits in
//     the application's MergedDictionaries; replacing that dictionary updates
//     every open window, because their colors are wired via DynamicResource /
//     SetResourceReference — no restart needed
// =============================================================================
using EMP.UAHelper.Core.Services;
using System.Windows;
using Application = System.Windows.Application;

namespace EMP.UAHelper.WPF
{
    public static class ThemeService
    {
        // UA: Ознака словника теми серед MergedDictionaries (шлях Themes/…)
        // EN: Marks the theme dictionary among MergedDictionaries (a Themes/… path)
        private const string ThemeFolder = "Themes/";

        // UA: Тема, застосована зараз (значення AppThemeMode); типово — темна з App.xaml
        // EN: The theme applied right now (an AppThemeMode value); dark from App.xaml by default
        public static string Current { get; private set; } = AppThemeMode.Dark;

        // UA: Застосовує тему; невідоме значення — темна. Повторне застосування
        //     тієї самої теми нічого не змінює
        // EN: Applies a theme; an unknown value means dark. Re-applying the
        //     same theme changes nothing
        public static void Apply(string? mode)
        {
            var normalized = AppThemeMode.Normalize(mode);
            var dictionaries = Application.Current?.Resources.MergedDictionaries;
            if (dictionaries is null) return;

            var index = FindThemeIndex(dictionaries);
            if (index >= 0 && normalized == Current) return;

            var fileName = normalized == AppThemeMode.Light ? "Light.xaml" : "Dark.xaml";
            var theme = new ResourceDictionary
            {
                Source = new Uri($"pack://application:,,,/{ThemeFolder}{fileName}", UriKind.Absolute)
            };

            if (index >= 0)
                dictionaries[index] = theme;
            else
                dictionaries.Insert(0, theme);

            Current = normalized;
        }

        // UA: Позначає кнопку мови (UA/EN): активна — заливка AccentBtn,
        //     неактивна — BgCard. Колір тексту задається разом із фоном, бо
        //     у світлій темі AccentText і AccentBtn збігаються
        // EN: Marks a language button (UA/EN): the active one gets the
        //     AccentBtn fill, the inactive one BgCard. The text color is set
        //     together with the background, because AccentText and AccentBtn
        //     coincide in the light theme
        public static void MarkLanguageButton(System.Windows.Controls.Control button, bool active)
        {
            button.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty,
                active ? ThemeKeys.AccentBtn : ThemeKeys.BgCard);
            button.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty,
                active ? ThemeKeys.TextOnActive : ThemeKeys.AccentText);
        }

        private static int FindThemeIndex(IList<ResourceDictionary> dictionaries)
        {
            for (var i = 0; i < dictionaries.Count; i++)
            {
                var source = dictionaries[i].Source?.OriginalString;
                if (source is not null && source.Contains(ThemeFolder, StringComparison.OrdinalIgnoreCase))
                    return i;
            }
            return -1;
        }
    }
}
