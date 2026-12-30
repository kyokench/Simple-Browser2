using System;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

sealed partial class Browser
{
    static bool IsLocalMarkdown(Uri uri)
    {
        if (uri == null) return false;
        string extension = Path.GetExtension(uri.LocalPath);
        return extension.Equals(".md", StringComparison.OrdinalIgnoreCase) ||
            extension.Equals(".markdown", StringComparison.OrdinalIgnoreCase);
    }

    static bool IsPreviewFile(Uri file)
    {
        return IsLocalMarkdown(file) || (file != null && file.IsFile &&
            string.Equals(Path.GetExtension(file.LocalPath), ".txt", StringComparison.OrdinalIgnoreCase));
    }

    void ReloadCurrentPage()
    {
        if (activeTab.PreviewFile != null) ShowFilePreview(activeTab, activeTab.PreviewFile);
        else
        {
            RememberChangedZoom(activeTab);
            view.Reload();
        }
    }

    void ShowFilePreview(BrowserTab tab, Uri file)
    {
        try
        {
            var info = new FileInfo(file.LocalPath);
            bool markdown = IsLocalMarkdown(file);
            string html;
            if (markdown)
            {
                if (info.Length > 512 * 1024)
                {
                    SetTabStatus(tab, "この Markdown ファイルは大きすぎます（上限 512 KB）。");
                    return;
                }
                html = RenderMarkdown(info.Name, File.ReadAllText(info.FullName));
            }
            else
            {
                // NavigateToString is limited to 2 MB. Keep large files editable.
                if (info.Length > 4000000) { ShowFileEditor(file.LocalPath); return; }
                Encoding encoding;
                string text = DecodeSource(File.ReadAllBytes(info.FullName), out encoding);
                html = "<!doctype html><html lang='ja'><meta charset='utf-8'><title>" +
                    WebUtility.HtmlEncode(info.Name) + "</title><style>html{color-scheme:light dark}" +
                    "body{margin:18px;white-space:pre-wrap;overflow-wrap:anywhere;tab-size:4;" +
                    "font:16px/1.65 Consolas,'Meiryo UI',monospace}</style><body>" +
                    WebUtility.HtmlEncode(text) + "</body></html>";
            }
            if (Encoding.Unicode.GetByteCount(html) > 1900000)
            {
                if (!markdown) ShowFileEditor(file.LocalPath);
                else SetTabStatus(tab, "Markdown の表示内容が大きすぎます。");
                return;
            }
            tab.PreviewFile = file;
            tab.PreviewNavigationPending = true;
            tab.View.NavigateToString(html);
            if (activeTab == tab) address.Text = file.AbsoluteUri;
            UpdateTabTitle(tab);
            UpdateButtons();
        }
        catch (IOException error) { SetTabStatus(tab, error.Message); }
        catch (UnauthorizedAccessException) { SetTabStatus(tab, "ファイルにアクセスできません。"); }
    }

    static string RenderMarkdown(string name, string markdown)
    {
        var html = new StringBuilder(@"<!doctype html><html lang='ja'><meta charset='utf-8'>
<meta name='viewport' content='width=device-width,initial-scale=1'><title>");
        html.Append(WebUtility.HtmlEncode(name)).Append(@"</title><style>
html{color-scheme:light dark}body{font:16px/1.75 'Segoe UI','Meiryo UI',sans-serif;margin:0;color:light-dark(#172234,#e1e8f2);background:light-dark(#f5f7fa,#111722)}
main{max-width:850px;margin:32px auto;padding:24px 38px 42px;background:light-dark(white,#19212e);border:1px solid light-dark(#dde4ed,#344257);border-radius:12px}
header{color:light-dark(#526077,#9faec2);font-size:.85em;border-bottom:1px solid light-dark(#dce3ec,#344257);padding-bottom:10px}
h1,h2,h3,h4,h5,h6{line-height:1.35;margin:1.35em 0 .5em}p,ul,ol{margin:.7em 0}
code{font: .9em Consolas,monospace;background:light-dark(#edf1f6,#263247);padding:.15em .3em;border-radius:4px}pre{overflow:auto;background:light-dark(#edf1f6,#263247);padding:16px;border-radius:8px}pre code{padding:0}
blockquote{margin:1em 0;border-left:3px solid #718bad;padding:4px 16px;color:light-dark(#475873,#b7c5d9)}a{color:light-dark(#1755aa,#8eb9ff)}
@media(max-width:680px){main{margin:10px;padding:18px}}
</style><main><header>").Append(WebUtility.HtmlEncode(name)).Append("</header>");
        string list = null;
        string fence = null;
        var paragraph = new StringBuilder();
        Action flushParagraph = delegate {
            if (paragraph.Length == 0) return;
            html.Append("<p>").Append(InlineMarkdown(paragraph.ToString())).Append("</p>");
            paragraph.Clear();
        };
        Action closeList = delegate {
            if (list == null) return;
            html.Append("</").Append(list).Append('>');
            list = null;
        };
        foreach (string raw in markdown.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            string line = raw.Trim();
            var marker = Regex.Match(line, @"^(\x60{3,}|~{3,})");
            if (fence != null)
            {
                if (line.Length >= fence.Length && line.Trim(fence[0]).Length == 0)
                {
                    html.Append("</code></pre>");
                    fence = null;
                }
                else html.Append(WebUtility.HtmlEncode(raw)).Append('\n');
                continue;
            }
            var item = Regex.Match(line, @"^([-+*]|\d+[.)])\s+(.+)$");
            var heading = Regex.Match(line, @"^(#{1,6})\s+(.+)$");
            if (item.Success)
            {
                flushParagraph();
                string tag = char.IsDigit(item.Groups[1].Value[0]) ? "ol" : "ul";
                if (list != tag)
                {
                    closeList();
                    list = tag;
                    html.Append('<').Append(list).Append('>');
                }
                html.Append("<li>").Append(InlineMarkdown(item.Groups[2].Value)).Append("</li>");
                continue;
            }
            closeList();
            if (marker.Success || heading.Success || line.Length == 0 || line.StartsWith(">"))
            {
                flushParagraph();
                if (marker.Success)
                {
                    fence = marker.Value;
                    html.Append("<pre><code>");
                }
                else if (heading.Success)
                {
                    string tag = "h" + heading.Groups[1].Length;
                    html.Append('<').Append(tag).Append('>').Append(InlineMarkdown(heading.Groups[2].Value))
                        .Append("</").Append(tag).Append('>');
                }
                else if (line.StartsWith(">"))
                    html.Append("<blockquote>").Append(InlineMarkdown(line.Substring(1).TrimStart())).Append("</blockquote>");
            }
            else
            {
                if (paragraph.Length > 0) paragraph.Append(' ');
                paragraph.Append(line);
            }
        }
        flushParagraph();
        closeList();
        if (fence != null) html.Append("</code></pre>");
        return html.Append("</main></html>").ToString();
    }

    static string InlineMarkdown(string text)
    {
        var output = new StringBuilder();
        int from = 0;
        foreach (Match match in Regex.Matches(text, @"\x60([^\x60]+)\x60|\*\*([^*]+)\*\*|\*([^*]+)\*|\[([^\]]+)\]\((https?://[^\s)]+)\)",
            RegexOptions.IgnoreCase))
        {
            output.Append(WebUtility.HtmlEncode(text.Substring(from, match.Index - from)));
            if (match.Groups[4].Success)
                output.Append("<a target='_blank' rel='noopener' href=\"").Append(WebUtility.HtmlEncode(match.Groups[5].Value))
                    .Append("\">").Append(WebUtility.HtmlEncode(match.Groups[4].Value)).Append("</a>");
            else
            {
                string tag = match.Groups[1].Success ? "code" : match.Groups[2].Success ? "strong" : "em";
                string value = match.Groups[1].Success ? match.Groups[1].Value :
                    match.Groups[2].Success ? match.Groups[2].Value : match.Groups[3].Value;
                output.Append('<').Append(tag).Append('>').Append(WebUtility.HtmlEncode(value)).Append("</").Append(tag).Append('>');
            }
            from = match.Index + match.Length;
        }
        return output.Append(WebUtility.HtmlEncode(text.Substring(from))).ToString();
    }
}
