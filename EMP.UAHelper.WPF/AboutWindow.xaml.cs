// =============================================================================
// EMP UA Helper — AboutWindow.xaml.cs
// Автор / Author: EMP_UA (https://github.com/EMP-UA/EMP-UA-Helper)
// Підтримати / Donate: https://ko-fi.com/emp_ua
// Ліцензія / License: GPL-3.0
// =============================================================================
// UA: Код вікна «Про програму». OpenLink — спільний для цього вікна й рядка
//     з версією та посиланнями у вікні налаштувань
// EN: The About window code-behind. OpenLink is shared by this window and the
//     version-and-links line in the settings window
// =============================================================================
using EMP.UAHelper.Core.Services;
using System.Diagnostics;
using System.Windows;

namespace EMP.UAHelper.WPF
{
    public partial class AboutWindow : Window
    {
        private readonly LocalizationService _loc;

        public AboutWindow(LocalizationService loc)
        {
            InitializeComponent();
            _loc = loc;
            _loc.LanguageChanged += ApplyLocalization;
            Closed += (_, _) => _loc.LanguageChanged -= ApplyLocalization;

            ApplyLocalization();
        }

        private void ApplyLocalization()
        {
            Title = _loc.Get("about.title");
            TxtVersion.Text = string.Format(_loc.Get("about.version"), AppInfo.Version);
            TxtDescription.Text = _loc.Get("about.description");
            TxtAuthor.Text = _loc.Get("about.author");

            BtnGitHub.Content = _loc.Get("about.github");
            BtnChangelog.Content = _loc.Get("about.changelog");
            BtnSite.Content = _loc.Get("about.site");
            BtnClose.Content = _loc.Get("about.close");

            BtnGitHub.ToolTip = AppInfo.RepositoryUrl;
            BtnChangelog.ToolTip = AppInfo.ChangelogUrl;
            BtnSite.ToolTip = AppInfo.SiteUrl(_loc.Language);
        }

        private void BtnGitHub_Click(object sender, RoutedEventArgs e) => OpenLink(AppInfo.RepositoryUrl);

        private void BtnChangelog_Click(object sender, RoutedEventArgs e) => OpenLink(AppInfo.ChangelogUrl);

        private void BtnSite_Click(object sender, RoutedEventArgs e) => OpenLink(AppInfo.SiteUrl(_loc.Language));

        private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

        // UA: Відкриває адресу в браузері за замовчуванням; збій пишеться в лог
        //     без адреси (адреси тут сталі й відомі)
        // EN: Opens the address in the default browser; a failure is logged
        //     without the address (the addresses here are fixed and known)
        internal static void OpenLink(string url)
        {
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                _ = new CrashLogService().LogWarningAsync($"[About] link open failed ({ex.GetType().Name})");
            }
        }
    }
}
