// =============================================================================
// EMP UA Helper — MarkupConverter.cs
// Автор / Author: EMP_UA (https://github.com/EMP-UA/EMP-UA-Helper)
// Підтримати / Donate: https://ko-fi.com/emp_ua
// Ліцензія / License: GPL-3.0
// =============================================================================
// UA: Перетворення розмітки між Telegram (HTML, ParseMode.Html) і Discord
//     (Markdown у content вебхука). Чиста функція без стану й мережі.
//     Схема: вихідний текст розбирається в спільне дерево, дерево
//     пристосовується до цільової платформи (з попередженнями про втрати),
//     потім друкується як текст цільової платформи. Результат одразу
//     розбирається повторно й звіряється з деревом — так розбіжність
//     (наприклад, неоднозначна розмітка) стає попередженням, а не тихою
//     зміною тексту в каналі.
//     Розбір Discord повторює правила його рушія розмітки: правила
//     перевіряються з поточної позиції в певному порядку, звичайний текст
//     обривається перед кожним спецсимволом, курсив/жирний/підкреслення
//     обираються за довжиною збігу.
// EN: Markup conversion between Telegram (HTML, ParseMode.Html) and Discord
//     (Markdown in the webhook content). A pure function with no state and
//     no network.
//     Pipeline: the source text is parsed into a shared tree, the tree is
//     adapted to the target platform (with warnings about losses), then
//     printed as the target platform's text. The result is immediately
//     parsed again and compared with the tree — so a mismatch (for example,
//     ambiguous markup) becomes a warning rather than a silent change of
//     the text in the channel.
//     Discord parsing follows the rules of its markup engine: rules are
//     tried from the current position in a fixed order, plain text stops
//     before every special character, italic/bold/underline are chosen by
//     match length.
// =============================================================================
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using EMP.UAHelper.Core.Models;

namespace EMP.UAHelper.Core.Services
{
    public static partial class MarkupConverter
    {
        // UA: Ліміти платформ (Telegram рахує текст після розбору тегів,
        //     Discord — увесь content разом із розміткою)
        // EN: Platform limits (Telegram counts the text after tag parsing,
        //     Discord counts the whole content including markup)
        public const int TelegramTextLimit = 4096;
        public const int TelegramCaptionLimit = 1024;
        public const int DiscordContentLimit = 2000;

        // UA: Обмеження сутності дати Telegram: текст усередині <tg-time> з
        //     форматом — до 31 одиниці UTF-16; дата — від 0 до "зараз + 1098 днів"
        // EN: Telegram date entity limits: text inside <tg-time> with a
        //     format — up to 31 UTF-16 units; date — from 0 to "now + 1098 days"
        private const int TelegramTimeTextLimit = 31;
        private const long TelegramTimeMaxSecondsAhead = 1098L * 86400;

        private const int MaxSamples = 5;
        private const char ZeroWidthSpace = '\u200B';

        private static readonly CultureInfo FallbackCulture = new("uk-UA");

        // =====================================================================
        // UA: Публічний інтерфейс
        // EN: Public interface
        // =====================================================================

        // UA: Telegram HTML → Discord Markdown
        // EN: Telegram HTML → Discord Markdown
        public static MarkupConversionResult TelegramToDiscord(string text, MarkupConversionOptions? options = null)
        {
            options ??= new MarkupConversionOptions();
            var warnings = new WarningBag();

            var source = ParseTelegram(NormalizeNewLines(text), warnings);
            var tree = PrepareForDiscord(LowerForDiscord(source, warnings));

            // UA: Спершу мінімальне екранування (текст лишається читабельним),
            //     за розбіжності — повне екранування звичайного тексту
            // EN: Minimal escaping first (the text stays readable), on a
            //     mismatch — full escaping of plain text
            var output = RenderDiscord(tree, escapeAll: false);
            if (!SameStructure(tree, ParseDiscordDocument(output), discordTarget: true))
            {
                output = RenderDiscord(tree, escapeAll: true);
                if (!SameStructure(tree, ParseDiscordDocument(output), discordTarget: true))
                    warnings.Add(MarkupWarningKind.ResultDiffers);
            }

            output = ApplyNewLine(output, options.NewLine);
            return Finish(output, output.Length, DiscordContentLimit, warnings);
        }

        // UA: Discord Markdown → Telegram HTML
        // EN: Discord Markdown → Telegram HTML
        public static MarkupConversionResult DiscordToTelegram(string text, MarkupConversionOptions? options = null)
        {
            options ??= new MarkupConversionOptions();
            var warnings = new WarningBag();

            var source = ParseDiscordDocument(NormalizeNewLines(text));
            var lowered = LowerForTelegram(source, warnings, options, TelegramContext.Root);
            var tree = Normalize(lowered);
            TrimDocumentEnd(tree);

            var output = RenderTelegram(tree);
            if (!SameStructure(tree, Normalize(ParseTelegram(output, null)), discordTarget: false))
                warnings.Add(MarkupWarningKind.ResultDiffers);

            output = ApplyNewLine(output, options.NewLine);
            var limit = options.TelegramHasAttachments ? TelegramCaptionLimit : TelegramTextLimit;
            return Finish(output, TelegramTextLength(output), limit, warnings);
        }

        // UA: Довжина Telegram-тексту так, як її рахує Telegram: видимий
        //     текст після розбору тегів і HTML-сутностей, в одиницях UTF-16
        // EN: The Telegram text length the way Telegram counts it: the
        //     visible text after parsing tags and HTML entities, in UTF-16 units
        public static int TelegramTextLength(string html) =>
            PlainText(ParseTelegram(html ?? string.Empty, null)).Length;

        private static MarkupConversionResult Finish(string output, int length, int limit, WarningBag warnings)
        {
            var list = warnings.ToList();
            if (length > limit)
                list.Add(new MarkupWarning(MarkupWarningKind.LimitExceeded, Array.Empty<string>(), length, limit));
            return new MarkupConversionResult(output, length, limit, list);
        }

        private static string NormalizeNewLines(string? text) =>
            (text ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n');

        private static string ApplyNewLine(string text, string newLine) =>
            newLine == "\n" ? text : text.Replace("\n", newLine);

        // =====================================================================
        // UA: Дерево розмітки — спільне для обох платформ
        // EN: The markup tree — shared by both platforms
        // =====================================================================
        private enum NodeKind
        {
            Text,
            Bold,
            Italic,
            Underline,
            Strike,
            Spoiler,
            Code,
            CodeBlock,
            Link,
            Quote,
            Heading,
            Subtext,
            Time,
            Mention,
            Emoji
        }

        // UA: Вузол дерева. Значення полів залежить від виду:
        //     Text/Code/CodeBlock/Mention/Emoji — Text (вміст або сирий токен);
        //     CodeBlock/Code — Value (мова); Link — Value (адреса);
        //     Emoji — Value (ID); Time — Unix, Value (стиль Discord),
        //     Format (формат Telegram), Text (запасний текст);
        //     Heading — Level; Quote — Expandable; контейнери — Children
        // EN: A tree node. The meaning of the fields depends on the kind:
        //     Text/Code/CodeBlock/Mention/Emoji — Text (content or raw token);
        //     CodeBlock/Code — Value (language); Link — Value (address);
        //     Emoji — Value (ID); Time — Unix, Value (Discord style),
        //     Format (Telegram format), Text (fallback text);
        //     Heading — Level; Quote — Expandable; containers — Children
        private sealed class Node
        {
            public NodeKind Kind;
            public string Text = string.Empty;
            public string? Value;
            public string? Format;
            public long Unix;
            public int Level;
            public bool Expandable;
            public List<Node> Children = new();

            public static Node Plain(string text) => new() { Kind = NodeKind.Text, Text = text };

            public static Node Container(NodeKind kind, List<Node> children) =>
                new() { Kind = kind, Children = children };

            public Node With(List<Node> children) => new()
            {
                Kind = Kind,
                Text = Text,
                Value = Value,
                Format = Format,
                Unix = Unix,
                Level = Level,
                Expandable = Expandable,
                Children = children
            };
        }

        private static bool IsStyle(NodeKind kind) =>
            kind is NodeKind.Bold or NodeKind.Italic or NodeKind.Underline or NodeKind.Strike or NodeKind.Spoiler;

        private static bool IsContainer(NodeKind kind) =>
            IsStyle(kind) || kind is NodeKind.Link or NodeKind.Quote or NodeKind.Heading or NodeKind.Subtext;

        // UA: Видимий текст піддерева (як його побачить читач)
        // EN: The visible text of a subtree (as the reader sees it)
        private static string PlainText(List<Node> nodes)
        {
            var sb = new StringBuilder();
            AppendPlainText(nodes, sb);
            return sb.ToString();
        }

        private static void AppendPlainText(List<Node> nodes, StringBuilder sb)
        {
            foreach (var node in nodes)
            {
                if (IsContainer(node.Kind)) AppendPlainText(node.Children, sb);
                else sb.Append(node.Text);
            }
        }

        private static bool ContainsKind(List<Node> nodes, NodeKind kind) =>
            nodes.Any(n => n.Kind == kind || (IsContainer(n.Kind) && ContainsKind(n.Children, kind)));

        // =====================================================================
        // UA: Збирач попереджень: вид + до кількох прикладів без повторів,
        //     у порядку появи
        // EN: Warning collector: a kind + up to a few unique samples, in
        //     order of appearance
        // =====================================================================
        private sealed class WarningBag
        {
            private readonly List<MarkupWarningKind> _order = new();
            private readonly Dictionary<MarkupWarningKind, List<string>> _samples = new();

            public void Add(MarkupWarningKind kind, string? sample = null)
            {
                if (!_samples.TryGetValue(kind, out var list))
                {
                    list = new List<string>();
                    _samples[kind] = list;
                    _order.Add(kind);
                }

                if (!string.IsNullOrEmpty(sample) && list.Count < MaxSamples && !list.Contains(sample))
                    list.Add(sample);
            }

            public List<MarkupWarning> ToList() =>
                _order.Select(k => new MarkupWarning(k, _samples[k].ToArray())).ToList();
        }

        // =====================================================================
        // UA: Нормалізація дерева. Застосовується і до дерева, з якого
        //     друкується результат, і до повторно розібраного результату —
        //     обидва приводяться до однієї канонічної форми:
        //     - порожні вузли прибираються, сусідній текст зливається;
        //     - пробіли на краях стилю виносяться за його межі (у Discord
        //       *курсив* не може починатися чи закінчуватися пробілом);
        //     - однакові вкладені стилі зливаються, ланцюжок стилів над тим
        //       самим вмістом сортується (***x*** = жирний+курсив у будь-якому
        //       порядку);
        //     - сусідні однакові стилі й рядковий код зливаються;
        //     - у блоці коду відкидаються крайні порожні рядки (Discord їх
        //       не показує).
        // EN: Tree normalization. Applied both to the tree the result is
        //     printed from and to the re-parsed result — both are brought to
        //     the same canonical form:
        //     - empty nodes are removed, adjacent text is merged;
        //     - spaces at the edges of a style move outside it (in Discord
        //       *italic* cannot start or end with a space);
        //     - identical nested styles merge, a chain of styles over the same
        //       content is sorted (***x*** = bold+italic in any order);
        //     - adjacent identical styles and inline code merge;
        //     - a code block drops leading/trailing empty lines (Discord does
        //       not show them).
        // =====================================================================
        private static List<Node> Normalize(List<Node> nodes)
        {
            var result = new List<Node>();
            foreach (var node in nodes)
            {
                switch (node.Kind)
                {
                    case NodeKind.Text:
                        AppendText(result, node.Text);
                        break;

                    case NodeKind.Code:
                        if (node.Text.Length == 0) break;
                        if (result.Count > 0 && result[^1].Kind == NodeKind.Code)
                            result[^1] = new Node { Kind = NodeKind.Code, Text = result[^1].Text + node.Text };
                        else
                            result.Add(new Node { Kind = NodeKind.Code, Text = node.Text });
                        break;

                    case NodeKind.CodeBlock:
                        var code = node.Text.Trim('\n');
                        if (code.Length == 0) break;
                        result.Add(new Node
                        {
                            Kind = NodeKind.CodeBlock,
                            Text = code,
                            Value = string.IsNullOrEmpty(node.Value) ? null : node.Value
                        });
                        break;

                    default:
                        if (IsStyle(node.Kind)) AppendNormalizedStyle(result, node.Kind, node.Children);
                        else if (IsContainer(node.Kind))
                        {
                            var children = Normalize(node.Children);
                            if (children.Count > 0) result.Add(node.With(children));
                        }
                        else result.Add(node);
                        break;
                }
            }

            return result;
        }

        private static void AppendText(List<Node> result, string text)
        {
            if (text.Length == 0) return;
            if (result.Count > 0 && result[^1].Kind == NodeKind.Text)
                result[^1] = Node.Plain(result[^1].Text + text);
            else
                result.Add(Node.Plain(text));
        }

        private static void AppendNormalizedStyle(List<Node> result, NodeKind kind, List<Node> rawChildren)
        {
            var children = Normalize(RemoveNestedKind(rawChildren, kind));
            if (children.Count == 0) return;

            if (children.All(c => c.Kind == NodeKind.Text && string.IsNullOrWhiteSpace(c.Text)))
            {
                foreach (var child in children) AppendText(result, child.Text);
                return;
            }

            var leading = TakeEdgeWhitespace(children, fromStart: true);
            var trailing = TakeEdgeWhitespace(children, fromStart: false);

            AppendText(result, leading);

            var styled = SortStyleChain(kind, children);
            if (result.Count > 0 && result[^1].Kind == styled.Kind)
            {
                var merged = new List<Node>(result[^1].Children);
                merged.AddRange(styled.Children);
                result.RemoveAt(result.Count - 1);
                AppendNormalizedStyle(result, styled.Kind, merged);
            }
            else
            {
                result.Add(styled);
            }

            AppendText(result, trailing);
        }

        // UA: Прибирає вкладені вузли того самого стилю (жирний усередині
        //     жирного нічого не змінює), окрім вмісту коду
        // EN: Removes nested nodes of the same style (bold inside bold
        //     changes nothing), except code content
        private static List<Node> RemoveNestedKind(List<Node> nodes, NodeKind kind)
        {
            var result = new List<Node>();
            foreach (var node in nodes)
            {
                if (node.Kind == kind) result.AddRange(RemoveNestedKind(node.Children, kind));
                else if (IsContainer(node.Kind)) result.Add(node.With(RemoveNestedKind(node.Children, kind)));
                else result.Add(node);
            }
            return result;
        }

        private static string TakeEdgeWhitespace(List<Node> children, bool fromStart)
        {
            if (children.Count == 0) return string.Empty;
            var index = fromStart ? 0 : children.Count - 1;
            var node = children[index];
            if (node.Kind != NodeKind.Text) return string.Empty;

            var trimmed = fromStart ? node.Text.TrimStart() : node.Text.TrimEnd();
            var taken = fromStart
                ? node.Text[..(node.Text.Length - trimmed.Length)]
                : node.Text[trimmed.Length..];

            if (trimmed.Length == 0) children.RemoveAt(index);
            else children[index] = Node.Plain(trimmed);
            return taken;
        }

        // UA: Ланцюжок стилів над одним вмістом (лише один дочірній вузол на
        //     кожному рівні) будується в порядку переліку NodeKind
        // EN: A chain of styles over one content (a single child at each
        //     level) is rebuilt in NodeKind declaration order
        private static Node SortStyleChain(NodeKind kind, List<Node> children)
        {
            var kinds = new List<NodeKind> { kind };
            var content = children;
            while (content.Count == 1 && IsStyle(content[0].Kind))
            {
                kinds.Add(content[0].Kind);
                content = content[0].Children;
            }

            kinds.Sort();
            var node = Node.Container(kinds[^1], content);
            for (var i = kinds.Count - 2; i >= 0; i--)
                node = Node.Container(kinds[i], new List<Node> { node });
            return node;
        }

        // UA: Прибирає пробіли й розриви рядків наприкінці документа
        //     (відправка все одно обрізає їх)
        // EN: Removes spaces and line breaks at the end of the document
        //     (sending trims them anyway)
        private static void TrimDocumentEnd(List<Node> nodes)
        {
            while (nodes.Count > 0 && nodes[^1].Kind == NodeKind.Text)
            {
                var trimmed = nodes[^1].Text.TrimEnd();
                if (trimmed.Length > 0)
                {
                    nodes[^1] = Node.Plain(trimmed);
                    return;
                }
                nodes.RemoveAt(nodes.Count - 1);
            }
        }

        // =====================================================================
        // UA: Порівняння структур (для самоперевірки)
        // EN: Structure comparison (for the self-check)
        // =====================================================================
        private static bool SameStructure(List<Node> expected, List<Node> actual, bool discordTarget)
        {
            var actualNormalized = Normalize(discordTarget ? RemoveSeparators(actual) : actual);
            TrimDocumentEnd(actualNormalized);
            return Canonical(expected, discordTarget) == Canonical(actualNormalized, discordTarget);
        }

        // UA: Символ нульової ширини у звичайному тексті Discord-результату —
        //     службовий роздільник розмітки (див. друк курсиву), на вигляд не
        //     впливає, тож перед порівнянням прибирається
        // EN: A zero-width character in the plain text of a Discord result is
        //     a markup separator (see italic printing), it does not affect the
        //     look, so it is removed before comparison
        private static List<Node> RemoveSeparators(List<Node> nodes) =>
            nodes.Select(n => n.Kind == NodeKind.Text
                    ? Node.Plain(n.Text.Replace(ZeroWidthSpace.ToString(), string.Empty))
                    : IsContainer(n.Kind) ? n.With(RemoveSeparators(n.Children)) : n)
                .ToList();

        private static string Canonical(List<Node> nodes, bool discordTarget)
        {
            var sb = new StringBuilder();
            AppendCanonical(nodes, sb, discordTarget);
            return sb.ToString();
        }

        private static void AppendCanonical(List<Node> nodes, StringBuilder sb, bool discordTarget)
        {
            foreach (var node in nodes)
            {
                sb.Append(node.Kind switch
                {
                    NodeKind.Text => "t",
                    NodeKind.Code => "c",
                    NodeKind.CodeBlock => "pre:" + (node.Value ?? string.Empty).ToLowerInvariant(),
                    NodeKind.Link => "a:" + Quoted(node.Value ?? string.Empty),
                    NodeKind.Quote => node.Expandable ? "q+" : "q",
                    NodeKind.Heading => "h" + node.Level.ToString(CultureInfo.InvariantCulture),
                    NodeKind.Time => "time:" + node.Unix.ToString(CultureInfo.InvariantCulture) + ":" +
                                     (discordTarget ? node.Value : node.Format),
                    NodeKind.Emoji => "emoji:" + node.Value,
                    _ => node.Kind.ToString()
                });

                if (node.Kind is NodeKind.Text or NodeKind.Code or NodeKind.CodeBlock or NodeKind.Mention or NodeKind.Emoji)
                    sb.Append(Quoted(node.Text));

                if (IsContainer(node.Kind))
                {
                    sb.Append('[');
                    AppendCanonical(node.Children, sb, discordTarget);
                    sb.Append(']');
                }

                sb.Append(';');
            }
        }

        private static string Quoted(string text) =>
            "\"" + text.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

        // =====================================================================
        // UA: Telegram HTML — розбір.
        //     Підтримуються лише теги з документації Bot API; решта лишається
        //     буквальним текстом із попередженням (Telegram такий текст
        //     відхилив би). Іменовані сутності — лише &lt; &gt; &amp; &quot;,
        //     числові — усі. Закривальний тег має збігатися з відкривальним
        //     дослівно.
        // EN: Telegram HTML — parsing.
        //     Only the tags from the Bot API documentation are supported; the
        //     rest stays literal text with a warning (Telegram would reject
        //     such text). Named entities — only &lt; &gt; &amp; &quot;,
        //     numeric — all. A closing tag must match the opening one exactly.
        // =====================================================================
        [GeneratedRegex(@"\G<(?<close>/)?(?<name>[A-Za-z][A-Za-z0-9-]*)(?<attrs>(?:\s+[A-Za-z][A-Za-z0-9-]*(?:\s*=\s*(?:""[^""]*""|'[^']*'|[^\s""'>]+))?)*)\s*(?<self>/)?>")]
        private static partial Regex HtmlTagPattern();

        [GeneratedRegex(@"(?<key>[A-Za-z][A-Za-z0-9-]*)(?:\s*=\s*(?:""(?<value>[^""]*)""|'(?<value>[^']*)'|(?<value>[^\s""'>]+)))?")]
        private static partial Regex HtmlAttributePattern();

        [GeneratedRegex(@"\G&(?:(?<named>lt|gt|amp|quot)|#(?<dec>[0-9]{1,7})|#[xX](?<hex>[0-9A-Fa-f]{1,6}));")]
        private static partial Regex HtmlEntityPattern();

        [GeneratedRegex(@"^(?:r|w?[dD]?[tT]?)$")]
        private static partial Regex TelegramTimeFormatPattern();

        private sealed class HtmlFrame
        {
            public string Tag = string.Empty;
            public NodeKind Kind;
            public Dictionary<string, string> Attributes = new(StringComparer.OrdinalIgnoreCase);
            public List<Node> Children = new();
        }

        private static List<Node> ParseTelegram(string html, WarningBag? warnings)
        {
            var root = new HtmlFrame();
            var stack = new List<HtmlFrame> { root };
            var text = new StringBuilder();
            var i = 0;

            void Flush()
            {
                if (text.Length == 0) return;
                stack[^1].Children.Add(Node.Plain(text.ToString()));
                text.Clear();
            }

            void CloseTop()
            {
                var frame = stack[^1];
                stack.RemoveAt(stack.Count - 1);
                stack[^1].Children.AddRange(BuildTelegramNode(frame, warnings));
            }

            while (i < html.Length)
            {
                var c = html[i];

                if (c == '<')
                {
                    var tag = HtmlTagPattern().Match(html, i);
                    if (!tag.Success)
                    {
                        warnings?.Add(MarkupWarningKind.SourceMarkupInvalid, "<");
                        text.Append(c);
                        i++;
                        continue;
                    }

                    var name = tag.Groups["name"].Value.ToLowerInvariant();

                    if (tag.Groups["close"].Success)
                    {
                        var index = stack.FindLastIndex(f => f.Tag == name);
                        if (index <= 0)
                        {
                            warnings?.Add(MarkupWarningKind.SourceMarkupInvalid, "</" + name + ">");
                            text.Append(tag.Value);
                        }
                        else
                        {
                            Flush();
                            while (stack.Count - 1 > index)
                            {
                                warnings?.Add(MarkupWarningKind.SourceMarkupInvalid, "<" + stack[^1].Tag + ">");
                                CloseTop();
                            }
                            CloseTop();
                        }

                        i += tag.Length;
                        continue;
                    }

                    var attributes = ParseHtmlAttributes(tag.Groups["attrs"].Value);
                    var kind = TelegramTagKind(name, attributes);
                    if (kind == null)
                    {
                        warnings?.Add(MarkupWarningKind.SourceMarkupInvalid, "<" + name + ">");
                        text.Append(tag.Value);
                        i += tag.Length;
                        continue;
                    }

                    Flush();
                    stack.Add(new HtmlFrame { Tag = name, Kind = kind.Value, Attributes = attributes });
                    if (tag.Groups["self"].Success) CloseTop();
                    i += tag.Length;
                    continue;
                }

                if (c == '&')
                {
                    var entity = HtmlEntityPattern().Match(html, i);
                    if (entity.Success)
                    {
                        text.Append(DecodeEntity(entity));
                        i += entity.Length;
                        continue;
                    }
                }

                text.Append(c);
                i++;
            }

            Flush();
            while (stack.Count > 1)
            {
                warnings?.Add(MarkupWarningKind.SourceMarkupInvalid, "<" + stack[^1].Tag + ">");
                CloseTop();
            }

            return root.Children;
        }

        private static NodeKind? TelegramTagKind(string name, Dictionary<string, string> attributes) => name switch
        {
            "b" or "strong" => NodeKind.Bold,
            "i" or "em" => NodeKind.Italic,
            "u" or "ins" => NodeKind.Underline,
            "s" or "strike" or "del" => NodeKind.Strike,
            "tg-spoiler" => NodeKind.Spoiler,
            "span" => attributes.TryGetValue("class", out var cls) && cls == "tg-spoiler" ? NodeKind.Spoiler : null,
            "a" => NodeKind.Link,
            "code" => NodeKind.Code,
            "pre" => NodeKind.CodeBlock,
            "blockquote" => NodeKind.Quote,
            "tg-time" => NodeKind.Time,
            "tg-emoji" => NodeKind.Emoji,
            _ => null
        };

        private static Dictionary<string, string> ParseHtmlAttributes(string raw)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match m in HtmlAttributePattern().Matches(raw))
                result[m.Groups["key"].Value] = DecodeEntities(m.Groups["value"].Value);
            return result;
        }

        private static string DecodeEntities(string text)
        {
            if (text.IndexOf('&') < 0) return text;
            var sb = new StringBuilder();
            var i = 0;
            while (i < text.Length)
            {
                if (text[i] == '&')
                {
                    var m = HtmlEntityPattern().Match(text, i);
                    if (m.Success)
                    {
                        sb.Append(DecodeEntity(m));
                        i += m.Length;
                        continue;
                    }
                }
                sb.Append(text[i]);
                i++;
            }
            return sb.ToString();
        }

        private static string DecodeEntity(Match m)
        {
            if (m.Groups["named"].Success)
            {
                return m.Groups["named"].Value switch
                {
                    "lt" => "<",
                    "gt" => ">",
                    "amp" => "&",
                    _ => "\""
                };
            }

            var code = m.Groups["dec"].Success
                ? int.Parse(m.Groups["dec"].Value, CultureInfo.InvariantCulture)
                : int.Parse(m.Groups["hex"].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);

            return code is > 0 and <= 0x10FFFF and not (>= 0xD800 and <= 0xDFFF)
                ? char.ConvertFromUtf32(code)
                : m.Value;
        }

        // UA: Перетворює закритий тег на вузли. Вміст коду, мітки часу й
        //     емодзі — лише текст: вкладені теги там Telegram не дозволяє,
        //     тому вони сплющуються з попередженням
        // EN: Turns a closed tag into nodes. Code, timestamp and emoji
        //     content is text only: Telegram does not allow nested tags
        //     there, so they are flattened with a warning
        private static IEnumerable<Node> BuildTelegramNode(HtmlFrame frame, WarningBag? warnings)
        {
            var children = frame.Children;

            string FlatText()
            {
                var nested = children.FirstOrDefault(n => n.Kind != NodeKind.Text);
                if (nested != null)
                    warnings?.Add(MarkupWarningKind.SourceMarkupInvalid, "<" + frame.Tag + "> + " + nested.Kind.ToString().ToLowerInvariant());
                return PlainText(children);
            }

            switch (frame.Kind)
            {
                case NodeKind.Link:
                    if (!frame.Attributes.TryGetValue("href", out var href) || href.Length == 0)
                    {
                        warnings?.Add(MarkupWarningKind.SourceMarkupInvalid, "<a>");
                        return children;
                    }
                    return new[] { new Node { Kind = NodeKind.Link, Value = href, Children = children } };

                case NodeKind.Code:
                    return new[] { new Node { Kind = NodeKind.Code, Text = FlatText(), Value = CodeLanguage(frame.Attributes) } };

                case NodeKind.CodeBlock:
                    if (children.Count == 1 && children[0].Kind == NodeKind.Code)
                        return new[] { new Node { Kind = NodeKind.CodeBlock, Text = children[0].Text, Value = children[0].Value } };
                    return new[] { new Node { Kind = NodeKind.CodeBlock, Text = FlatText() } };

                case NodeKind.Quote:
                    if (children.Any(n => n.Kind == NodeKind.Quote))
                    {
                        warnings?.Add(MarkupWarningKind.SourceMarkupInvalid, "<blockquote> + blockquote");
                        children = children.SelectMany(n => n.Kind == NodeKind.Quote ? n.Children : new List<Node> { n }).ToList();
                    }
                    return new[]
                    {
                        new Node { Kind = NodeKind.Quote, Expandable = frame.Attributes.ContainsKey("expandable"), Children = children }
                    };

                case NodeKind.Time:
                    var timeText = FlatText();
                    if (!frame.Attributes.TryGetValue("unix", out var unixText) ||
                        !long.TryParse(unixText, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var unix))
                    {
                        warnings?.Add(MarkupWarningKind.SourceMarkupInvalid, "<tg-time>");
                        return new[] { Node.Plain(timeText) };
                    }
                    frame.Attributes.TryGetValue("format", out var format);
                    return new[] { new Node { Kind = NodeKind.Time, Unix = unix, Format = format, Text = timeText } };

                case NodeKind.Emoji:
                    frame.Attributes.TryGetValue("emoji-id", out var emojiId);
                    return new[] { new Node { Kind = NodeKind.Emoji, Value = emojiId, Text = FlatText() } };

                default:
                    return new[] { Node.Container(frame.Kind, children) };
            }
        }

        private static string? CodeLanguage(Dictionary<string, string> attributes)
        {
            if (!attributes.TryGetValue("class", out var cls)) return null;
            const string prefix = "language-";
            return cls.StartsWith(prefix, StringComparison.Ordinal) && cls.Length > prefix.Length
                ? cls[prefix.Length..]
                : null;
        }

        // =====================================================================
        // UA: Telegram HTML — друк
        // EN: Telegram HTML — printing
        // =====================================================================
        private static string RenderTelegram(List<Node> nodes)
        {
            var sb = new StringBuilder();
            RenderTelegram(nodes, sb);
            return sb.ToString();
        }

        private static void RenderTelegram(List<Node> nodes, StringBuilder sb)
        {
            foreach (var node in nodes)
            {
                switch (node.Kind)
                {
                    case NodeKind.Text:
                        sb.Append(EscapeHtml(node.Text, attribute: false));
                        break;

                    case NodeKind.Code:
                        sb.Append("<code>").Append(EscapeHtml(node.Text, false)).Append("</code>");
                        break;

                    case NodeKind.CodeBlock:
                        var language = SafeLanguage(node.Value);
                        sb.Append("<pre>");
                        if (language != null) sb.Append("<code class=\"language-").Append(language).Append("\">");
                        sb.Append(EscapeHtml(node.Text, false));
                        if (language != null) sb.Append("</code>");
                        sb.Append("</pre>");
                        break;

                    case NodeKind.Link:
                        sb.Append("<a href=\"").Append(EscapeHtml(node.Value ?? string.Empty, attribute: true)).Append("\">");
                        RenderTelegram(node.Children, sb);
                        sb.Append("</a>");
                        break;

                    case NodeKind.Quote:
                        sb.Append(node.Expandable ? "<blockquote expandable>" : "<blockquote>");
                        RenderTelegram(node.Children, sb);
                        sb.Append("</blockquote>");
                        break;

                    case NodeKind.Time:
                        sb.Append("<tg-time unix=\"").Append(node.Unix.ToString(CultureInfo.InvariantCulture)).Append('"');
                        if (!string.IsNullOrEmpty(node.Format)) sb.Append(" format=\"").Append(node.Format).Append('"');
                        sb.Append('>').Append(EscapeHtml(node.Text, false)).Append("</tg-time>");
                        break;

                    case NodeKind.Emoji:
                        sb.Append("<tg-emoji emoji-id=\"").Append(EscapeHtml(node.Value ?? string.Empty, true)).Append("\">")
                          .Append(EscapeHtml(node.Text, false)).Append("</tg-emoji>");
                        break;

                    case NodeKind.Mention:
                        sb.Append(EscapeHtml(node.Text, false));
                        break;

                    default:
                        var tag = TelegramTagFor(node.Kind);
                        if (tag != null) sb.Append('<').Append(tag).Append('>');
                        RenderTelegram(node.Children, sb);
                        if (tag != null) sb.Append("</").Append(tag).Append('>');
                        break;
                }
            }
        }

        private static string? TelegramTagFor(NodeKind kind) => kind switch
        {
            NodeKind.Bold => "b",
            NodeKind.Italic => "i",
            NodeKind.Underline => "u",
            NodeKind.Strike => "s",
            NodeKind.Spoiler => "tg-spoiler",
            _ => null
        };

        private static string EscapeHtml(string text, bool attribute)
        {
            var sb = new StringBuilder(text.Length);
            foreach (var c in text)
            {
                sb.Append(c switch
                {
                    '&' => "&amp;",
                    '<' => "&lt;",
                    '>' => "&gt;",
                    '"' when attribute => "&quot;",
                    _ => c.ToString()
                });
            }
            return sb.ToString();
        }

        [GeneratedRegex(@"^[A-Za-z0-9_+\-.#]+$")]
        private static partial Regex CodeLanguagePattern();

        // UA: Мова блоку коду — лише символи, які приймають обидві платформи
        // EN: A code block language — only characters both platforms accept
        private static string? SafeLanguage(string? language) =>
            !string.IsNullOrEmpty(language) && CodeLanguagePattern().IsMatch(language) ? language : null;

        // =====================================================================
        // UA: Discord Markdown — розбір.
        //     Правила (з поточної позиції, у такому порядку): блок коду
        //     (будь-де); на початку рядка — цитата (>>> до кінця, > рядки),
        //     заголовок, дрібний текст; екранування \x; <URL>; URL;
        //     [текст](URL); курсив/жирний/підкреслення (перемагає довший
        //     збіг); ~~; рядковий код; ||; згадки й мітки часу; текст.
        //     Списки й нумерація — звичайний текст (в обох платформах
        //     виглядають як рядки з маркером).
        // EN: Discord Markdown — parsing.
        //     Rules (from the current position, in this order): code block
        //     (anywhere); at a line start — quote (>>> to the end, > lines),
        //     heading, small text; \x escape; <URL>; URL; [text](URL);
        //     italic/bold/underline (the longer match wins); ~~; inline code;
        //     ||; mentions and timestamps; text.
        //     Lists and numbering are plain text (on both platforms they look
        //     like lines with a marker).
        // =====================================================================
        [GeneratedRegex(@"^```(?:([a-z0-9_+\-.#]+?)\n)?\n*([^\n][\s\S]*?)\n*```", RegexOptions.IgnoreCase)]
        private static partial Regex DiscordCodeBlockPattern();

        [GeneratedRegex(@"^ *>>> ([\s\S]*)")]
        private static partial Regex DiscordQuoteToEndPattern();

        [GeneratedRegex(@"^ *>(?!>>) ([^\n]*)")]
        private static partial Regex DiscordQuoteLinePattern();

        [GeneratedRegex(@"^(#{1,3}) +([^\n]+)")]
        private static partial Regex DiscordHeadingPattern();

        [GeneratedRegex(@"^-# +([^\n]+)")]
        private static partial Regex DiscordSubtextPattern();

        [GeneratedRegex(@"^\\([^0-9A-Za-z\s])")]
        private static partial Regex DiscordEscapePattern();

        [GeneratedRegex(@"^<(https?://[^ >]+)>")]
        private static partial Regex DiscordAutolinkPattern();

        [GeneratedRegex(@"^https?://[^\s<]+[^<.,:;""')\]\s]")]
        private static partial Regex DiscordUrlPattern();

        [GeneratedRegex(@"^\[((?:\[[^\]]*\]|[^\[\]]|\](?=[^\[]*\]))*)\]\(\s*<?((?:\([^)]*\)|[^\s\\]|\\.)*?)>?(?:\s+['""]([\s\S]*?)['""])?\s*\)")]
        private static partial Regex DiscordLinkPattern();

        [GeneratedRegex(@"^\*\*((?:\\[\s\S]|[^\\])+?)\*\*(?!\*)")]
        private static partial Regex DiscordStrongPattern();

        [GeneratedRegex(@"^__((?:\\[\s\S]|[^\\])+?)__(?!_)")]
        private static partial Regex DiscordUnderlinePattern();

        [GeneratedRegex(@"^\*(?=\S)((?:\*\*|\\[\s\S]|\s+(?:\\[\s\S]|[^\s\*\\]|\*\*)|[^\s\*\\])+?)\*(?!\*)")]
        private static partial Regex DiscordEmStarPattern();

        [GeneratedRegex(@"^_((?:__|\\[\s\S]|[^\\_])+?)_(?![A-Za-z0-9_])")]
        private static partial Regex DiscordEmUnderscorePattern();

        [GeneratedRegex(@"^~~([\s\S]+?)~~(?!_)")]
        private static partial Regex DiscordStrikePattern();

        [GeneratedRegex(@"^(`+)([\s\S]*?[^`])\1(?!`)")]
        private static partial Regex DiscordInlineCodePattern();

        [GeneratedRegex(@"^ (?= *`)|(` *) $")]
        private static partial Regex DiscordInlineCodeEdgePattern();

        [GeneratedRegex(@"^\|\|([\s\S]+?)\|\|")]
        private static partial Regex DiscordSpoilerPattern();

        [GeneratedRegex(@"^<t:(-?\d{1,17})(?::([tTdDfFsSR]))?>")]
        private static partial Regex DiscordTimePattern();

        [GeneratedRegex(@"^(?:<@[!&]?\d+>|<#\d+>|</[^:<>\n]+:\d+>|<a?:\w+:\d+>|<id:[\w:-]+>|@everyone|@here)")]
        private static partial Regex DiscordMentionPattern();

        [GeneratedRegex(@"\\(.)")]
        private static partial Regex DiscordUrlEscapePattern();

        private static List<Node> ParseDiscordDocument(string text) =>
            ParseDiscord(text, blocks: true, inQuote: false);

        private static List<Node> ParseDiscord(string s, bool blocks, bool inQuote)
        {
            var nodes = new List<Node>();
            var text = new StringBuilder();
            var pos = 0;

            void Flush()
            {
                if (text.Length == 0) return;
                nodes.Add(Node.Plain(text.ToString()));
                text.Clear();
            }

            void Add(Node node)
            {
                Flush();
                nodes.Add(node);
            }

            while (pos < s.Length)
            {
                var length = s.Length - pos;
                var lineStart = pos == 0 || s[pos - 1] == '\n';
                var c = s[pos];
                Match m;

                if (c == '`' && (m = DiscordCodeBlockPattern().Match(s, pos, length)).Success)
                {
                    Add(new Node
                    {
                        Kind = NodeKind.CodeBlock,
                        Value = m.Groups[1].Success ? m.Groups[1].Value : null,
                        Text = m.Groups[2].Value
                    });
                    pos += m.Length;
                    continue;
                }

                if (blocks && lineStart)
                {
                    if (!inQuote && (m = DiscordQuoteToEndPattern().Match(s, pos, length)).Success)
                    {
                        Add(Node.Container(NodeKind.Quote, ParseDiscord(m.Groups[1].Value, blocks: true, inQuote: true)));
                        pos = s.Length;
                        continue;
                    }

                    if (!inQuote && DiscordQuoteLinePattern().Match(s, pos, length).Success)
                    {
                        var lines = new List<string>();
                        var p = pos;
                        while (true)
                        {
                            var line = DiscordQuoteLinePattern().Match(s, p, s.Length - p);
                            if (!line.Success) break;
                            lines.Add(line.Groups[1].Value);
                            var end = p + line.Length;
                            if (end < s.Length && s[end] == '\n' &&
                                DiscordQuoteLinePattern().Match(s, end + 1, s.Length - end - 1).Success)
                            {
                                p = end + 1;
                                continue;
                            }
                            p = end;
                            break;
                        }

                        Add(Node.Container(NodeKind.Quote, ParseDiscord(string.Join("\n", lines), blocks: true, inQuote: true)));
                        pos = p;
                        continue;
                    }

                    if (c == '#' && (m = DiscordHeadingPattern().Match(s, pos, length)).Success)
                    {
                        Add(new Node
                        {
                            Kind = NodeKind.Heading,
                            Level = m.Groups[1].Length,
                            Children = ParseDiscord(m.Groups[2].Value, blocks: false, inQuote)
                        });
                        pos += m.Length;
                        continue;
                    }

                    if (c == '-' && (m = DiscordSubtextPattern().Match(s, pos, length)).Success)
                    {
                        Add(Node.Container(NodeKind.Subtext, ParseDiscord(m.Groups[1].Value, blocks: false, inQuote)));
                        pos += m.Length;
                        continue;
                    }
                }

                if (c == '\\' && (m = DiscordEscapePattern().Match(s, pos, length)).Success)
                {
                    text.Append(m.Groups[1].Value);
                    pos += m.Length;
                    continue;
                }

                if (c == '<' && (m = DiscordAutolinkPattern().Match(s, pos, length)).Success)
                {
                    text.Append(m.Groups[1].Value);
                    pos += m.Length;
                    continue;
                }

                if (c == 'h' && (m = DiscordUrlPattern().Match(s, pos, length)).Success)
                {
                    text.Append(m.Value);
                    pos += m.Length;
                    continue;
                }

                if (c == '[' && (m = DiscordLinkPattern().Match(s, pos, length)).Success)
                {
                    var url = DiscordUrlEscapePattern().Replace(m.Groups[2].Value, "$1");
                    if (IsHttpUrl(url))
                    {
                        Add(new Node
                        {
                            Kind = NodeKind.Link,
                            Value = url,
                            Children = ParseDiscord(m.Groups[1].Value, blocks: false, inQuote)
                        });
                        pos += m.Length;
                        continue;
                    }
                }

                if (c is '*' or '_' && TryParseEmphasis(s, pos, inQuote, out var emphasis, out var consumed))
                {
                    Add(emphasis);
                    pos += consumed;
                    continue;
                }

                if (c == '~' && (m = DiscordStrikePattern().Match(s, pos, length)).Success)
                {
                    Add(Node.Container(NodeKind.Strike, ParseDiscord(m.Groups[1].Value, blocks: false, inQuote)));
                    pos += m.Length;
                    continue;
                }

                if (c == '`' && (m = DiscordInlineCodePattern().Match(s, pos, length)).Success)
                {
                    Add(new Node
                    {
                        Kind = NodeKind.Code,
                        Text = DiscordInlineCodeEdgePattern().Replace(m.Groups[2].Value, "$1")
                    });
                    pos += m.Length;
                    continue;
                }

                if (c == '|' && (m = DiscordSpoilerPattern().Match(s, pos, length)).Success)
                {
                    Add(Node.Container(NodeKind.Spoiler, ParseDiscord(m.Groups[1].Value, blocks: false, inQuote)));
                    pos += m.Length;
                    continue;
                }

                if (c == '<' && (m = DiscordTimePattern().Match(s, pos, length)).Success)
                {
                    Add(new Node
                    {
                        Kind = NodeKind.Time,
                        Unix = long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture),
                        Value = m.Groups[2].Success ? m.Groups[2].Value : null,
                        Text = m.Value
                    });
                    pos += m.Length;
                    continue;
                }

                if (c is '<' or '@' && (m = DiscordMentionPattern().Match(s, pos, length)).Success)
                {
                    Add(new Node { Kind = NodeKind.Mention, Text = m.Value });
                    pos += m.Length;
                    continue;
                }

                var next = DiscordTextEnd(s, pos);
                text.Append(s, pos, next - pos);
                pos = next;
            }

            Flush();
            return nodes;
        }

        // UA: Курсив (* або _), жирний (**) і підкреслення (__) — з усіх
        //     збігів перемагає найдовший; за рівної довжини — курсив
        // EN: Italic (* or _), bold (**) and underline (__) — the longest of
        //     all matches wins; on equal length — italic
        private static bool TryParseEmphasis(string s, int pos, bool inQuote, out Node node, out int consumed)
        {
            var length = s.Length - pos;
            var best = (Kind: NodeKind.Text, Match: (Match?)null, Quality: double.MinValue);

            void Consider(Regex regex, NodeKind kind, double bonus)
            {
                var m = regex.Match(s, pos, length);
                if (m.Success && m.Length + bonus > best.Quality)
                    best = (kind, m, m.Length + bonus);
            }

            Consider(DiscordEmStarPattern(), NodeKind.Italic, 0.2);
            Consider(DiscordEmUnderscorePattern(), NodeKind.Italic, 0.2);
            Consider(DiscordStrongPattern(), NodeKind.Bold, 0.1);
            Consider(DiscordUnderlinePattern(), NodeKind.Underline, 0.1);

            if (best.Match == null)
            {
                node = Node.Plain(string.Empty);
                consumed = 0;
                return false;
            }

            node = Node.Container(best.Kind, ParseDiscord(best.Match.Groups[1].Value, blocks: false, inQuote));
            consumed = best.Match.Length;
            return true;
        }

        // UA: Межа звичайного тексту: обривається перед кожним спецсимволом
        //     (усе, крім латинських літер/цифр, пробілів і символів від
        //     U+00C0, куди входить кирилиця й емодзі), після розриву рядка і
        //     перед словом, за яким іде ":" (початок URL)
        // EN: The plain text boundary: stops before every special character
        //     (anything except Latin letters/digits, whitespace and characters
        //     from U+00C0, which covers Cyrillic and emoji), after a line
        //     break and before a word followed by ":" (a URL start)
        private static int DiscordTextEnd(string s, int pos)
        {
            var k = pos + 1;
            while (k < s.Length)
            {
                if (s[k - 1] == '\n') break;
                var c = s[k];
                if (IsDiscordSpecial(c)) break;
                if (IsAsciiWord(c) && SchemeAhead(s, k)) break;
                k++;
            }
            return k;
        }

        private static bool IsDiscordSpecial(char c) =>
            !(char.IsAsciiLetterOrDigit(c) || char.IsWhiteSpace(c) || c >= 'À');

        private static bool IsAsciiWord(char c) => char.IsAsciiLetterOrDigit(c) || c == '_';

        private static bool SchemeAhead(string s, int k)
        {
            var j = k;
            while (j < s.Length && IsAsciiWord(s[j])) j++;
            return j > k && j + 1 < s.Length && s[j] == ':' && !char.IsWhiteSpace(s[j + 1]);
        }

        private static bool IsHttpUrl(string url) =>
            url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

        // =====================================================================
        // UA: Discord Markdown — друк
        // EN: Discord Markdown — printing
        // =====================================================================
        private static string RenderDiscord(List<Node> nodes, bool escapeAll)
        {
            var sb = new StringBuilder();
            RenderDiscordList(nodes, sb, escapeAll, linkText: false, root: true);
            return sb.ToString();
        }

        private static void RenderDiscordList(List<Node> nodes, StringBuilder sb, bool escapeAll, bool linkText, bool root)
        {
            for (var i = 0; i < nodes.Count; i++)
            {
                var node = nodes[i];
                switch (node.Kind)
                {
                    case NodeKind.Text:
                        AppendDiscordText(sb, node.Text, escapeAll, linkText);
                        break;

                    case NodeKind.Italic:
                        // UA: Курсив поруч із * (жирний, інший курсив) записується
                        //     через _, інакше Discord прочитає *** неоднозначно.
                        //     Якщо й _ не підходить (поруч __ або літера), між
                        //     позначками ставиться символ нульової ширини
                        // EN: Italic next to * (bold, another italic) is written
                        //     with _, otherwise Discord would read *** ambiguously.
                        //     If _ does not fit either (__ or a letter nearby), a
                        //     zero-width character goes between the marks
                        var prev = sb.Length > 0 ? sb[^1] : '\0';
                        var nextFirst = i + 1 < nodes.Count ? FirstChar(RenderDiscordNode(nodes[i + 1], escapeAll, linkText)) : '\0';
                        var starConflict = prev == '*' || nextFirst == '*';

                        var starContent = RenderDiscordChildren(node.Children, escapeAll, linkText);
                        var underscoreContent = RenderDiscordChildren(node.Children, escapeAll: true, linkText);
                        var starFits = WholeMatch(DiscordEmStarPattern(), "*" + starContent + "*");
                        var underscoreFits = prev != '_' && nextFirst != '_' && !IsAsciiWord(nextFirst) &&
                                             WholeMatch(DiscordEmUnderscorePattern(), "_" + underscoreContent + "_");

                        if (underscoreFits && (starConflict || !starFits))
                        {
                            // UA: Закриття ~~ не діє перед _ (див. закреслення)
                            // EN: A closing ~~ does not work before _ (see strikethrough)
                            if (sb.Length > 1 && sb[^1] == '~' && sb[^2] == '~') sb.Append(ZeroWidthSpace);
                            sb.Append('_').Append(underscoreContent).Append('_');
                        }
                        else
                        {
                            if (prev == '*') sb.Append(ZeroWidthSpace);
                            sb.Append('*').Append(starContent).Append('*');
                            if (nextFirst == '*') sb.Append(ZeroWidthSpace);
                        }
                        break;

                    case NodeKind.Bold:
                    case NodeKind.Underline:
                    case NodeKind.Strike:
                    case NodeKind.Spoiler:
                        var pair = node.Kind switch
                        {
                            NodeKind.Bold => "**",
                            NodeKind.Underline => "__",
                            NodeKind.Strike => "~~",
                            _ => "||"
                        };
                        var styled = RenderDiscordChildren(node.Children, escapeAll, linkText);
                        sb.Append(pair).Append(styled);

                        // UA: Закриття ~~ і || Discord шукає без урахування \,
                        //     тож вміст, що закінчується тим самим символом,
                        //     відділяється від закривальної пари символом
                        //     нульової ширини
                        // EN: Discord looks for the closing ~~ and || without
                        //     regard to \, so content ending with the same
                        //     character is separated from the closing pair by a
                        //     zero-width character
                        if (node.Kind is NodeKind.Strike or NodeKind.Spoiler && styled.EndsWith(pair[0]))
                            sb.Append(ZeroWidthSpace);

                        sb.Append(pair);

                        // UA: Закриття ~~ у Discord не діє, якщо за ним іде _
                        // EN: In Discord a closing ~~ does not work when _ follows it
                        if (node.Kind == NodeKind.Strike && i + 1 < nodes.Count &&
                            FirstChar(RenderDiscordNode(nodes[i + 1], escapeAll, linkText)) == '_')
                            sb.Append(ZeroWidthSpace);
                        break;

                    case NodeKind.Code:
                        sb.Append(DiscordInlineCode(node.Text));
                        break;

                    case NodeKind.CodeBlock:
                        // UA: Рядковий код упритул до ``` злився б з огорожею
                        //     блоку — між ними ставиться символ нульової ширини
                        //     (два блоки поспіль Discord розділяє сам)
                        // EN: Inline code right next to ``` would merge with the
                        //     block fence — a zero-width character goes between
                        //     (Discord separates two consecutive blocks itself)
                        if (i > 0 && nodes[i - 1].Kind == NodeKind.Code) sb.Append(ZeroWidthSpace);
                        sb.Append("```").Append(SafeLanguage(node.Value) ?? string.Empty).Append('\n')
                          .Append(node.Text).Append("\n```");
                        if (i + 1 < nodes.Count && nodes[i + 1].Kind == NodeKind.Code) sb.Append(ZeroWidthSpace);
                        break;

                    case NodeKind.Link:
                        sb.Append('[');
                        RenderDiscordList(node.Children, sb, escapeAll: true, linkText: true, root: false);
                        sb.Append("](").Append(node.Value).Append(')');
                        break;

                    case NodeKind.Quote:
                        var inner = new StringBuilder();
                        RenderDiscordList(node.Children, inner, escapeAll, linkText, root: false);
                        var content = inner.ToString();
                        if (root && i == nodes.Count - 1 && content.Contains('\n'))
                            sb.Append(">>> ").Append(content);
                        else
                            sb.Append(string.Join("\n", content.Split('\n').Select(line => "> " + line)));
                        break;

                    case NodeKind.Time:
                        sb.Append("<t:").Append(node.Unix.ToString(CultureInfo.InvariantCulture));
                        if (!string.IsNullOrEmpty(node.Value)) sb.Append(':').Append(node.Value);
                        sb.Append('>');
                        break;

                    case NodeKind.Mention:
                        sb.Append(node.Text);
                        break;

                    default:
                        if (IsContainer(node.Kind)) RenderDiscordList(node.Children, sb, escapeAll, linkText, root: false);
                        else AppendDiscordText(sb, node.Text, escapeAll, linkText);
                        break;
                }
            }
        }

        private static string RenderDiscordNode(Node node, bool escapeAll, bool linkText) =>
            RenderDiscordChildren(new List<Node> { node }, escapeAll, linkText);

        private static string RenderDiscordChildren(List<Node> nodes, bool escapeAll, bool linkText)
        {
            var sb = new StringBuilder();
            RenderDiscordList(nodes, sb, escapeAll, linkText, root: false);
            return sb.ToString();
        }

        private static char FirstChar(string text) => text.Length > 0 ? text[0] : '\0';

        private static bool WholeMatch(Regex regex, string text)
        {
            var m = regex.Match(text);
            return m.Success && m.Length == text.Length;
        }

        // UA: Рядковий код: огорожа — найкоротша серія зворотних лапок, якої
        //     немає всередині (закривальною стає лише серія точно такої
        //     довжини). Огорожа з трьох і більше лапок перетворилась би на
        //     блок коду, тож за потреби вона довша, а розбіжність покаже
        //     самоперевірка. Пробіл-відступ — лише з боку, де вміст
        //     починається/закінчується лапкою, можливо після пробілів
        //     (Discord прибирає рівно один такий пробіл)
        // EN: Inline code: the fence is the shortest backtick run that does
        //     not occur inside (only a run of exactly that length closes it).
        //     A fence of three or more backticks would turn into a code block,
        //     so when needed it is longer and the self-check reports the
        //     mismatch. A padding space only on the side where the content
        //     starts/ends with a backtick, possibly after spaces (Discord
        //     removes exactly one such space)
        private static string DiscordInlineCode(string code)
        {
            var runs = new HashSet<int>();
            var run = 0;
            foreach (var c in code)
            {
                if (c == '`')
                {
                    run++;
                    continue;
                }
                if (run > 0) runs.Add(run);
                run = 0;
            }
            if (run > 0) runs.Add(run);

            var length = 1;
            while (runs.Contains(length)) length++;

            var fence = new string('`', length);
            var lead = code.TrimStart(' ').StartsWith('`') ? " " : string.Empty;
            var trail = code.TrimEnd(' ').EndsWith('`') ? " " : string.Empty;
            return fence + lead + code + trail + fence;
        }

        // UA: Звичайний текст. Без повного екранування текст лишається як є,
        //     якщо Discord сам прочитає його як звичайний текст; інакше
        //     екрануються символи розмітки (URL — без змін)
        // EN: Plain text. Without full escaping, text stays as is when
        //     Discord itself reads it as plain text; otherwise markup
        //     characters are escaped (URLs stay unchanged)
        private static void AppendDiscordText(StringBuilder sb, string text, bool escapeAll, bool linkText)
        {
            if (!escapeAll && !linkText && IsPlainDiscordText(text))
            {
                sb.Append(text);
                return;
            }

            var lineStart = sb.Length == 0 || sb[^1] == '\n';
            var i = 0;
            while (i < text.Length)
            {
                if (text[i] == 'h')
                {
                    var url = DiscordUrlPattern().Match(text, i, text.Length - i);
                    if (url.Success)
                    {
                        sb.Append(url.Value);
                        i += url.Length;
                        lineStart = false;
                        continue;
                    }
                }

                if (lineStart)
                {
                    var j = i;
                    while (j < text.Length && text[j] == ' ') j++;
                    if (StartsWithLineMarker(text, j))
                    {
                        sb.Append(text, i, j - i).Append('\\').Append(text[j]);
                        i = j + 1;
                        lineStart = false;
                        continue;
                    }
                }

                var c = text[i];
                switch (c)
                {
                    // UA: Зворотна скісна риска наприкінці тексту теж
                    //     екранується: наступним у результаті може стояти
                    //     символ розмітки (наприклад, ** кінця жирного)
                    // EN: A backslash at the end of the text is escaped too:
                    //     a markup character may follow it in the result
                    //     (for example, the ** closing bold)
                    case '\\':
                        sb.Append(i + 1 == text.Length || IsDiscordEscapable(text[i + 1]) ? "\\\\" : "\\");
                        break;
                    case '*' or '_' or '~' or '`' or '|' or '[':
                        sb.Append('\\').Append(c);
                        break;
                    // UA: < екранується лише там, де з нього почалася б
                    //     згадка, мітка часу чи <URL>: \< одразу після URL
                    //     Discord приєднав би до адреси
                    // EN: < is escaped only where a mention, a timestamp or
                    //     a <URL> would start: Discord would attach \<
                    //     right after a URL to the address
                    case '<' when StartsDiscordToken(text, i):
                        sb.Append("\\<");
                        break;
                    case ']' when linkText:
                        sb.Append("\\]");
                        break;
                    default:
                        sb.Append(c);
                        break;
                }

                lineStart = c == '\n';
                i++;
            }
        }

        // UA: Маркери, що діють лише на початку рядка: "> ", ">>> ",
        //     "# "–"### ", "-# "
        // EN: Markers that only work at a line start: "> ", ">>> ",
        //     "# "–"### ", "-# "
        private static bool StartsWithLineMarker(string text, int j)
        {
            if (j >= text.Length) return false;
            var rest = text.AsSpan(j);
            if (rest.StartsWith("> ") || rest.StartsWith(">>> ")) return true;
            if (rest.StartsWith("-# ")) return true;
            var hashes = 0;
            while (hashes < rest.Length && rest[hashes] == '#') hashes++;
            return hashes is >= 1 and <= 3 && hashes < rest.Length && rest[hashes] == ' ';
        }

        private static bool StartsDiscordToken(string text, int i)
        {
            var length = text.Length - i;
            return DiscordAutolinkPattern().Match(text, i, length).Success ||
                   DiscordTimePattern().Match(text, i, length).Success ||
                   DiscordMentionPattern().Match(text, i, length).Success;
        }

        private static bool IsDiscordEscapable(char c) =>
            !(char.IsAsciiLetterOrDigit(c) || char.IsWhiteSpace(c));

        private static bool IsPlainDiscordText(string text)
        {
            if (text.Length == 0) return true;
            if (text.EndsWith('\\')) return false;
            var parsed = Normalize(ParseDiscordDocument(text));
            return parsed.Count == 1 && parsed[0].Kind == NodeKind.Text && parsed[0].Text == text;
        }

        // =====================================================================
        // UA: Пристосування дерева Telegram до Discord
        // EN: Adapting a Telegram tree to Discord
        // =====================================================================
        [GeneratedRegex(@"@(?:everyone|here)")]
        private static partial Regex MassMentionPattern();

        private static List<Node> LowerForDiscord(List<Node> nodes, WarningBag warnings)
        {
            var result = new List<Node>();
            foreach (var node in nodes)
            {
                switch (node.Kind)
                {
                    case NodeKind.Text:
                        // UA: @everyone/@here у Discord — реальне сповіщення
                        //     всіх учасників; лишаються як є, з попередженням
                        // EN: @everyone/@here in Discord is a real notification
                        //     of all members; kept as is, with a warning
                        var last = 0;
                        foreach (Match m in MassMentionPattern().Matches(node.Text))
                        {
                            if (m.Index > last) result.Add(Node.Plain(node.Text[last..m.Index]));
                            result.Add(new Node { Kind = NodeKind.Mention, Text = m.Value });
                            warnings.Add(MarkupWarningKind.MassMention, m.Value);
                            last = m.Index + m.Length;
                        }
                        if (last < node.Text.Length) result.Add(Node.Plain(node.Text[last..]));
                        break;

                    case NodeKind.Quote:
                        if (node.Expandable) warnings.Add(MarkupWarningKind.ExpandableQuoteFlattened);
                        result.Add(Node.Container(NodeKind.Quote, LowerForDiscord(node.Children, warnings)));
                        break;

                    case NodeKind.Emoji:
                        warnings.Add(MarkupWarningKind.PremiumEmojiToText, node.Text);
                        result.Add(Node.Plain(node.Text));
                        break;

                    case NodeKind.Link:
                        var children = LowerForDiscord(node.Children, warnings);
                        if (IsHttpUrl(node.Value ?? string.Empty) && !(node.Value ?? string.Empty).Any(char.IsWhiteSpace))
                        {
                            result.Add(new Node { Kind = NodeKind.Link, Value = node.Value, Children = children });
                        }
                        else
                        {
                            warnings.Add(MarkupWarningKind.LinkToText, node.Value);
                            result.AddRange(children);
                        }
                        break;

                    case NodeKind.Time:
                        result.Add(LowerTimeForDiscord(node, warnings));
                        break;

                    case NodeKind.CodeBlock:
                        var code = node.Text;
                        if (code.Contains("```"))
                        {
                            warnings.Add(MarkupWarningKind.CodeFenceInCode);
                            while (code.Contains("``"))
                                code = code.Replace("``", "`" + ZeroWidthSpace + "`");
                        }
                        result.Add(new Node { Kind = NodeKind.CodeBlock, Text = code, Value = SafeLanguage(node.Value) });
                        break;

                    default:
                        result.Add(IsContainer(node.Kind) ? node.With(LowerForDiscord(node.Children, warnings)) : node);
                        break;
                }
            }
            return result;
        }

        // UA: Формат Telegram → стиль Discord. Точні пари: t, T, d, D,
        //     Dt→f, wDt→F, dt→s, dT→S, r→R. Інші сполучення — найближчий
        //     стиль із попередженням. Без формату — звичайний текст
        // EN: Telegram format → Discord style. Exact pairs: t, T, d, D,
        //     Dt→f, wDt→F, dt→s, dT→S, r→R. Other combinations — the closest
        //     style with a warning. No format — plain text
        private static Node LowerTimeForDiscord(Node node, WarningBag warnings)
        {
            var format = node.Format ?? string.Empty;
            if (format.Length == 0) return Node.Plain(node.Text);

            if (!TelegramTimeFormatPattern().IsMatch(format))
            {
                warnings.Add(MarkupWarningKind.SourceMarkupInvalid, "format=\"" + format + "\"");
                return Node.Plain(node.Text);
            }

            string style = format switch
            {
                "t" or "T" or "d" or "D" => format,
                "Dt" => "f",
                "wDt" => "F",
                "dt" => "s",
                "dT" => "S",
                "r" => "R",
                _ => string.Empty
            };

            if (style.Length == 0)
            {
                var hasLongDate = format.Contains('D');
                var hasShortDate = format.Contains('d');
                var hasLongTime = format.Contains('T');
                var hasTime = hasLongTime || format.Contains('t');

                style = hasLongDate
                    ? hasTime ? (format.Contains('w') ? "F" : "f") : "D"
                    : hasShortDate
                        ? hasTime ? (hasLongTime ? "S" : "s") : "d"
                        : hasTime ? (hasLongTime ? "T" : "t") : "D";

                warnings.Add(MarkupWarningKind.TimeApproximated, format + " → " + style);
            }

            return new Node { Kind = NodeKind.Time, Unix = node.Unix, Value = style, Format = format, Text = node.Text };
        }

        // UA: Підготовка до друку для Discord: нормалізація; цитата — з
        //     нового рядка й до кінця рядка (у Telegram це блок, у Discord
        //     цитата діє лише з початку рядка); дві цитати поспіль
        //     розділяються порожнім рядком (інакше Discord злив би їх в одну).
        //     Блок коду Discord і так показує окремим блоком, тож розриви
        //     навколо нього не додаються
        // EN: Preparing to print for Discord: normalization; a quote starts
        //     on a new line and ends the line (in Telegram it is a block, in
        //     Discord a quote only works from a line start); two consecutive
        //     quotes are separated by an empty line (otherwise Discord would
        //     merge them into one). Discord already shows a code block as a
        //     separate block, so no line breaks are added around it
        private static List<Node> PrepareForDiscord(List<Node> nodes)
        {
            var tree = Normalize(EnsureBlockBreaks(Normalize(nodes)));
            TrimDocumentEnd(tree);
            return tree;
        }

        private static List<Node> EnsureBlockBreaks(List<Node> nodes)
        {
            var result = new List<Node>();
            for (var i = 0; i < nodes.Count; i++)
            {
                var node = nodes[i];
                if (node.Kind != NodeKind.Quote)
                {
                    result.Add(node);
                    continue;
                }

                var previousIsQuote = result.Count > 0 && result[^1].Kind == NodeKind.Quote;
                var gapAfterQuote = result.Count > 1 && result[^2].Kind == NodeKind.Quote &&
                                    result[^1].Kind == NodeKind.Text && string.IsNullOrWhiteSpace(result[^1].Text);
                if (previousIsQuote)
                    result.Add(Node.Plain("\n\n"));
                else if (gapAfterQuote && result[^1].Text.Count(ch => ch == '\n') < 2)
                    result[^1] = Node.Plain("\n\n");

                if (result.Count > 0 && !(result[^1].Kind == NodeKind.Text && result[^1].Text.EndsWith('\n')))
                    result.Add(Node.Plain("\n"));

                result.Add(node);

                if (i + 1 < nodes.Count && !(nodes[i + 1].Kind == NodeKind.Text && nodes[i + 1].Text.StartsWith('\n')))
                    result.Add(Node.Plain("\n"));
            }
            return result;
        }

        // =====================================================================
        // UA: Пристосування дерева Discord до Telegram
        // EN: Adapting a Discord tree to Telegram
        // =====================================================================

        // UA: Контекст вузла: усередині стилю, цитати чи посилання — від цього
        //     залежить доля мітки часу; LineStart — чи починається список
        //     вузлів з нового рядка (для прибирання згадок разом із рядком)
        // EN: Node context: inside a style, a quote or a link — the fate of a
        //     timestamp depends on it; LineStart — whether the node list begins
        //     on a new line (for removing mentions together with their line)
        private readonly record struct TelegramContext(bool InStyle, bool InQuote, bool InLink, bool LineStart)
        {
            public static TelegramContext Root => new(false, false, false, true);
        }

        private static List<Node> LowerForTelegram(List<Node> nodes, WarningBag warnings,
            MarkupConversionOptions options, TelegramContext context)
        {
            var result = new List<Node>();
            var skipNextText = string.Empty;

            for (var i = 0; i < nodes.Count; i++)
            {
                var node = nodes[i];
                switch (node.Kind)
                {
                    case NodeKind.Text:
                        var text = node.Text;
                        if (skipNextText.Length > 0 && text.StartsWith(skipNextText, StringComparison.Ordinal))
                            text = text[skipNextText.Length..];
                        skipNextText = string.Empty;

                        // UA: Символ нульової ширини на межі з розміткою —
                        //     роздільник Discord, у Telegram зайвий
                        // EN: A zero-width character at a markup boundary is a
                        //     Discord separator, unnecessary in Telegram
                        var atStart = result.Count > 0 ? result[^1].Kind != NodeKind.Text : context.InStyle;
                        var atEnd = i + 1 < nodes.Count ? nodes[i + 1].Kind != NodeKind.Text : context.InStyle;
                        if (atStart && text.StartsWith(ZeroWidthSpace)) text = text[1..];
                        if (atEnd && text.EndsWith(ZeroWidthSpace)) text = text[..^1];

                        AppendText(result, text);
                        break;

                    case NodeKind.Mention:
                        warnings.Add(MarkupWarningKind.MentionRemoved, node.Text);
                        skipNextText = MentionGap(result, i + 1 < nodes.Count ? nodes[i + 1] : null, context.LineStart);
                        break;

                    case NodeKind.Heading:
                        warnings.Add(MarkupWarningKind.HeadingToBold, new string('#', node.Level));
                        result.AddRange(SplitAroundTimes(NodeKind.Bold,
                            LowerForTelegram(node.Children, warnings, options, context with { InStyle = true, LineStart = false }),
                            warnings));
                        break;

                    case NodeKind.Subtext:
                        warnings.Add(MarkupWarningKind.SubtextToPlain);
                        foreach (var child in LowerForTelegram(node.Children, warnings, options, context with { LineStart = false }))
                            AppendNode(result, child);
                        break;

                    case NodeKind.Link:
                        var linkChildren = LowerForTelegram(node.Children, warnings, options,
                            context with { InLink = true, LineStart = false });
                        if (ContainsKind(linkChildren, NodeKind.Code) || ContainsKind(linkChildren, NodeKind.CodeBlock))
                            warnings.Add(MarkupWarningKind.NestingUncertain, "<a> + <code>");
                        result.Add(new Node { Kind = NodeKind.Link, Value = node.Value, Children = linkChildren });
                        break;

                    case NodeKind.Quote:
                        var quoteChildren = LowerForTelegram(node.Children, warnings, options,
                            context with { InQuote = true, LineStart = true });
                        if (ContainsKind(quoteChildren, NodeKind.CodeBlock))
                            warnings.Add(MarkupWarningKind.NestingUncertain, "<blockquote> + <pre>");
                        result.Add(Node.Container(NodeKind.Quote, quoteChildren));
                        break;

                    case NodeKind.Time:
                        result.Add(LowerTimeForTelegram(node, warnings, options, context));
                        break;

                    default:
                        if (IsStyle(node.Kind))
                        {
                            result.AddRange(SplitAroundTimes(node.Kind,
                                LowerForTelegram(node.Children, warnings, options, context with { InStyle = true, LineStart = false }),
                                warnings));
                        }
                        else
                        {
                            result.Add(node);
                        }
                        break;
                }
            }

            return result;
        }

        private static void AppendNode(List<Node> result, Node node)
        {
            if (node.Kind == NodeKind.Text) AppendText(result, node.Text);
            else result.Add(node);
        }

        // UA: Що прибрати разом зі згадкою, щоб не лишилось подвійних
        //     пробілів чи порожнього рядка: пробіл після неї (або перед нею,
        //     якщо після нічого немає); якщо згадка займала весь рядок —
        //     розрив рядка після неї
        // EN: What to remove together with a mention so no double spaces or
        //     an empty line remain: the space after it (or before it when
        //     nothing follows); if the mention took the whole line — the line
        //     break after it
        private static string MentionGap(List<Node> result, Node? next, bool listStartsLine)
        {
            var previousEndsLine = result.Count == 0
                ? listStartsLine
                : result[^1].Kind == NodeKind.Text && result[^1].Text.EndsWith('\n');

            if (next is { Kind: NodeKind.Text })
            {
                if (next.Text.StartsWith(' ')) return " ";
                if (previousEndsLine && next.Text.StartsWith('\n')) return "\n";
            }
            else if (next is { Kind: NodeKind.Mention })
            {
                return string.Empty;
            }

            if (result.Count > 0 && result[^1].Kind == NodeKind.Text && result[^1].Text.EndsWith(' '))
                result[^1] = Node.Plain(result[^1].Text[..^1]);

            return string.Empty;
        }

        // UA: Мітка часу в Telegram не вкладається в інші сутності: зі стилю
        //     її виносимо (стиль ділиться на дві частини навколо неї)
        // EN: In Telegram a timestamp cannot be nested in other entities: it
        //     is moved out of a style (the style splits into two parts
        //     around it)
        private static IEnumerable<Node> SplitAroundTimes(NodeKind kind, List<Node> children, WarningBag warnings)
        {
            var parts = new List<Node>();
            var current = new List<Node>();
            foreach (var child in children)
            {
                if (child.Kind != NodeKind.Time)
                {
                    current.Add(child);
                    continue;
                }

                warnings.Add(MarkupWarningKind.TimeMovedOutOfFormatting, DiscordTimeToken(child));
                if (current.Count > 0) parts.Add(Node.Container(kind, current));
                current = new List<Node>();
                parts.Add(child);
            }

            if (current.Count > 0) parts.Add(Node.Container(kind, current));
            return parts;
        }

        private static string DiscordTimeToken(Node time) =>
            "<t:" + time.Unix.ToString(CultureInfo.InvariantCulture) +
            (string.IsNullOrEmpty(time.Value) ? string.Empty : ":" + time.Value) + ">";

        // UA: Стиль Discord → формат Telegram (t, T, d, D, f→Dt, F→wDt,
        //     s→dt, S→dT, R→r; без стилю — як f). Поза діапазоном Telegram
        //     або всередині цитати/посилання — запасний текст замість сутності
        // EN: Discord style → Telegram format (t, T, d, D, f→Dt, F→wDt,
        //     s→dt, S→dT, R→r; no style — same as f). Outside Telegram's range
        //     or inside a quote/link — fallback text instead of the entity
        private static Node LowerTimeForTelegram(Node node, WarningBag warnings,
            MarkupConversionOptions options, TelegramContext context)
        {
            var format = (node.Value ?? "f") switch
            {
                "t" => "t",
                "T" => "T",
                "d" => "d",
                "D" => "D",
                "F" => "wDt",
                "s" => "dt",
                "S" => "dT",
                "R" => "r",
                _ => "Dt"
            };

            var token = DiscordTimeToken(node);
            var maxUnix = options.Now.ToUnixTimeSeconds() + TelegramTimeMaxSecondsAhead;
            var fallback = TelegramTimeFallback(node.Unix, format, options.TimeZone) ?? token;

            if (node.Unix < 0 || node.Unix > maxUnix || context.InQuote || context.InLink)
            {
                warnings.Add(MarkupWarningKind.TimeToText, token);
                return Node.Plain(fallback);
            }

            return new Node { Kind = NodeKind.Time, Unix = node.Unix, Value = node.Value, Format = format, Text = fallback };
        }

        // UA: Запасний текст усередині <tg-time> — для клієнтів без
        //     підтримки міток часу: дата/час у вказаному поясі, українською
        //     (як у шаблонах), не довше 31 одиниці UTF-16
        // EN: The fallback text inside <tg-time> — for clients without
        //     timestamp support: the date/time in the given zone, in
        //     Ukrainian (as in the templates), at most 31 UTF-16 units
        private static string? TelegramTimeFallback(long unix, string format, TimeZoneInfo zone)
        {
            DateTimeOffset local;
            try
            {
                local = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeSeconds(unix), zone);
            }
            catch (ArgumentOutOfRangeException)
            {
                return null;
            }

            var longDate = format.Contains('D') || format == "r";
            var shortDate = format.Contains('d');
            var longTime = format.Contains('T');
            var shortTime = format.Contains('t') || format == "r";

            var date = longDate ? "d MMMM" : shortDate ? "dd.MM.yyyy" : null;
            var time = longTime ? "HH:mm:ss" : shortTime ? "HH:mm" : null;
            var pattern = date != null && time != null ? date + " о " + time : date ?? time ?? "d MMMM о HH:mm";

            var text = local.ToString(pattern, FallbackCulture);
            return text.Length <= TelegramTimeTextLimit ? text : local.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture);
        }
    }
}
