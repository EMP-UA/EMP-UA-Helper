// =============================================================================
// EMP UA Helper — AppInfo.cs
// Автор / Author: EMP_UA (https://github.com/EMP-UA/EMP-UA-Helper)
// Підтримати / Donate: https://ko-fi.com/emp_ua
// Ліцензія / License: GPL-3.0
// =============================================================================
// UA: Відомості про програму: версія (з Directory.Build.props через версію
//     збірки) і посилання на репозиторій, історію змін і сторінку на сайті
// EN: Information about the app: the version (from Directory.Build.props via
//     the assembly version) and links to the repository, the change history
//     and the page on the website
// =============================================================================
namespace EMP.UAHelper.Core.Services
{
    public static class AppInfo
    {
        // UA: Версія у форматі X.Y.Z
        // EN: The version in the X.Y.Z format
        public static string Version { get; } =
            typeof(AppInfo).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

        public const string RepositoryUrl = "https://github.com/EMP-UA/EMP-UA-Helper";
        public const string ChangelogUrl = RepositoryUrl + "/blob/main/CHANGELOG.md";
        public const string SiteUrlUa = "https://emp-ua.com/tools/emp-ua-helper/";
        public const string SiteUrlEn = "https://emp-ua.com/en/tools/emp-ua-helper/";

        // UA: Сторінка на сайті мовою інтерфейсу
        // EN: The website page in the UI language
        public static string SiteUrl(UiLanguage language) =>
            language == UiLanguage.EN ? SiteUrlEn : SiteUrlUa;

        // UA: Підпис програми в HTTP-запитах
        // EN: The app's signature in HTTP requests
        public static string UserAgent => $"EMP-UA-Helper/{Version} (+{RepositoryUrl})";
    }
}
