// =============================================================================
// EMP UA Helper — ThemeKeys.cs
// Автор / Author: EMP_UA (https://github.com/EMP-UA/EMP-UA-Helper)
// Підтримати / Donate: https://ko-fi.com/emp_ua
// Ліцензія / License: GPL-3.0
// =============================================================================
// UA: Імена ключів кольорів теми (Themes/Dark.xaml, Themes/Light.xaml) для
//     коду. Елементи, створені в коді, отримують колір через
//     SetResourceReference(властивість, ThemeKeys.X) — так він оновлюється
//     разом із темою, а помилка в імені ключа ловиться компілятором
// EN: Theme color key names (Themes/Dark.xaml, Themes/Light.xaml) for code.
//     Elements built in code take their color via
//     SetResourceReference(property, ThemeKeys.X) — that way it follows the
//     theme, and a typo in a key name is caught by the compiler
// =============================================================================
namespace EMP.UAHelper.WPF
{
    public static class ThemeKeys
    {
        public const string BgBase = "BgBase";
        public const string InputBg = "InputBg";
        public const string BgCard = "BgCard";
        public const string BgCardHov = "BgCardHov";
        public const string BdNorm = "BdNorm";
        public const string InputBd = "InputBd";
        public const string TextPrim = "TextPrim";
        public const string TextSec = "TextSec";
        public const string TextMuted = "TextMuted";
        public const string TextDim = "TextDim";
        public const string TextDisabled = "TextDisabled";
        public const string TextFaint = "TextFaint";
        public const string Accent = "Accent";
        public const string AccentBtn = "AccentBtn";
        public const string AccentBtnMuted = "AccentBtnMuted";
        public const string AccentHov = "AccentHov";
        public const string AccentText = "AccentText";
        public const string TextOnAccent = "TextOnAccent";
        public const string TextOnActive = "TextOnActive";
        public const string StatusGreen = "StatusGreen";
        public const string StatusRed = "StatusRed";
        public const string StatusRedSoft = "StatusRedSoft";
        public const string StatusAmber = "StatusAmber";
        public const string StatusOrange = "StatusOrange";
        public const string BannerWarnFg = "BannerWarnFg";
        public const string BannerWarnBd = "BannerWarnBd";
        public const string BannerWarnBg = "BannerWarnBg";
        public const string BannerErrFg = "BannerErrFg";
        public const string BannerErrBd = "BannerErrBd";
        public const string BannerErrBg = "BannerErrBg";
        public const string BannerOkFg = "BannerOkFg";
        public const string BannerOkBd = "BannerOkBd";
        public const string BannerOkBg = "BannerOkBg";
    }
}
