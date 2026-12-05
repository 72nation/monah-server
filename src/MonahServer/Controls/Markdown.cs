using System.Text.RegularExpressions;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;

namespace MonahServer.Controls;

/// <summary>Renders the common subset of Markdown used by model cards (headings, paragraphs, lists, code blocks,
/// tables, bold, inline code and links). HTML tags and images are dropped; links open in the browser.</summary>
public static class Markdown
{
    static readonly Regex Html = new(@"<[^>]+>", RegexOptions.Compiled);
    static readonly Regex Image = new(@"!\[[^\]]*\]\([^)]*\)", RegexOptions.Compiled);
    static readonly Regex Inline = new(@"\[(?<t>[^\]]+)\]\((?<u>[^)\s]+)[^)]*\)|\*\*(?<b>[^*]+)\*\*|__(?<b2>[^_]+)__|`(?<c>[^`]+)`", RegexOptions.Compiled);
    static readonly FontFamily Mono = new("Cascadia Mono, Consolas");

    public static StackPanel Render(string md, int maxLines = 600)
    {
        var root = new StackPanel { Spacing = 8 };
        var lines = md.Replace("\r\n", "\n").Split('\n');
        var para = new List<string>();
        bool inCode = false;
        var code = new List<string>();

        void FlushPara()
        {
            if (para.Count == 0) return;
            var text = string.Join(" ", para).Trim();
            para.Clear();
            if (text.Length > 0) root.Children.Add(Rich(text, 13, false));
        }

        int n = 0;
        foreach (var rawLine in lines)
        {
            if (++n > maxLines) { FlushPara(); root.Children.Add(Ui.Muted("…", 12)); break; }
            var line = rawLine.TrimEnd();
            if (line.TrimStart().StartsWith("```"))
            {
                if (inCode)
                {
                    root.Children.Add(CodeBlock(string.Join("\n", code)));
                    code.Clear();
                    inCode = false;
                }
                else { FlushPara(); inCode = true; }
                continue;
            }
            if (inCode) { code.Add(rawLine); continue; }

            line = Image.Replace(line, "");
            line = Html.Replace(line, "").Replace("&nbsp;", " ").Replace("&amp;", "&").Replace("&lt;", "<").Replace("&gt;", ">");
            var t = line.Trim();
            if (t.Length == 0) { FlushPara(); continue; }

            var h = Regex.Match(t, @"^(#{1,6})\s+(.*)$");
            if (h.Success)
            {
                FlushPara();
                int level = h.Groups[1].Value.Length;
                var tb = Rich(h.Groups[2].Value.Trim('#', ' '), level switch { 1 => 20, 2 => 17, 3 => 15, _ => 14 }, true);
                tb.Margin = new Thickness(0, level <= 2 ? 8 : 4, 0, 0);
                root.Children.Add(tb);
                continue;
            }
            if (Regex.IsMatch(t, @"^(-{3,}|\*{3,}|_{3,})$")) { FlushPara(); root.Children.Add(Ui.Divider()); continue; }
            if (t.StartsWith('|'))
            {
                FlushPara();
                if (Regex.IsMatch(t, @"^\|?[\s:\-|]+\|?$")) continue;    // table separator row
                var cells = t.Trim('|').Split('|').Select(c => c.Trim());
                var row = Rich(string.Join("   │   ", cells), 12, false);
                row.FontFamily = Mono;
                root.Children.Add(row);
                continue;
            }
            var li = Regex.Match(rawLine, @"^(\s*)([-*+]|\d+[.)])\s+(.*)$");
            if (li.Success)
            {
                FlushPara();
                int indent = li.Groups[1].Value.Replace("\t", "    ").Length / 2;
                var bullet = char.IsDigit(li.Groups[2].Value[0]) ? li.Groups[2].Value : "•";
                var g = new Grid { ColumnSpacing = 8, Margin = new Thickness(12 + indent * 16, 0, 0, 0) };
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                g.Children.Add(Ui.Text(bullet, 13, "AppAccent", true));
                var body = Rich(li.Groups[3].Value, 13, false);
                Grid.SetColumn(body, 1);
                g.Children.Add(body);
                root.Children.Add(g);
                continue;
            }
            if (t.StartsWith('>'))
            {
                FlushPara();
                var q = Rich(t.TrimStart('>', ' '), 13, false);
                root.Children.Add(new Border { BorderBrush = Ui.B("AppAccent"), BorderThickness = new Thickness(3, 0, 0, 0), Padding = new Thickness(10, 2, 0, 2), Child = q });
                continue;
            }
            para.Add(t);
        }
        if (inCode && code.Count > 0) root.Children.Add(CodeBlock(string.Join("\n", code)));
        FlushPara();
        return root;
    }

    static Border CodeBlock(string text) => new()
    {
        Background = Ui.B("AppSurfaceAlt"),
        CornerRadius = new CornerRadius(8),
        Padding = new Thickness(12, 8, 12, 8),
        Child = new TextBlock { Text = text.TrimEnd(), FontFamily = Mono, FontSize = 12, Foreground = Ui.B("AppText"), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true },
    };

    /// <summary>A text block with inline bold, code and links.</summary>
    static RichTextBlock Rich(string text, double size, bool bold)
    {
        var rtb = new RichTextBlock { FontSize = size, Foreground = Ui.B("AppText"), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        if (bold) rtb.FontWeight = FontWeights.SemiBold;
        var p = new Paragraph();
        int pos = 0;
        foreach (Match m in Inline.Matches(text))
        {
            if (m.Index > pos) p.Inlines.Add(new Run { Text = text[pos..m.Index] });
            if (m.Groups["t"].Success)
            {
                var url = m.Groups["u"].Value;
                if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == "https" || uri.Scheme == "http"))
                {
                    var link = new Hyperlink { NavigateUri = uri };
                    link.Inlines.Add(new Run { Text = m.Groups["t"].Value });
                    p.Inlines.Add(link);
                }
                else p.Inlines.Add(new Run { Text = m.Groups["t"].Value });
            }
            else if (m.Groups["b"].Success || m.Groups["b2"].Success)
            {
                var b = new Bold();
                b.Inlines.Add(new Run { Text = m.Groups["b"].Success ? m.Groups["b"].Value : m.Groups["b2"].Value });
                p.Inlines.Add(b);
            }
            else if (m.Groups["c"].Success)
                p.Inlines.Add(new Run { Text = m.Groups["c"].Value, FontFamily = Mono, Foreground = Ui.B("AppAccent2") });
            pos = m.Index + m.Length;
        }
        if (pos < text.Length) p.Inlines.Add(new Run { Text = text[pos..] });
        rtb.Blocks.Add(p);
        return rtb;
    }
}
