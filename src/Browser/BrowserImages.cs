using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

sealed partial class Browser
{
    static readonly string[] ImageTypes = {
        ".png", ".jpg", ".jpeg", ".jfif", ".gif", ".bmp", ".webp", ".ico", ".avif"
    };

    static bool IsLocalImage(Uri uri)
    {
        return uri != null && uri.IsFile &&
            Array.IndexOf(ImageTypes, Path.GetExtension(uri.LocalPath).ToLowerInvariant()) >= 0;
    }

    void ReportImageError(BrowserTab tab, string message)
    {
        SetTabStatus(tab, message);
        if (activeTab != tab || IsDisposed || !IsHandleCreated) return;
        BeginInvoke((Action)delegate {
            if (!IsDisposed && activeTab == tab && tab.Status == message)
                MessageBox.Show(this, message, "画像を開けません", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        });
    }

    static void ConfigureWebLinks()
    {
        try
        {
            const string name = "SimpleBrowser URL";
            const string caps = @"Software\SimpleBrowser\URL\Capabilities";
            const string progId = "SimpleBrowser.WebLink";
            string exe = "\"" + Application.ExecutablePath + "\"";
            using (var key = Registry.CurrentUser.CreateSubKey(@"Software\Classes\" + progId))
            {
                key.SetValue("", "シンプルブラウザ Web リンク");
                key.SetValue("URL Protocol", "");
                using (var icon = key.CreateSubKey("DefaultIcon")) icon.SetValue("", exe + ",0");
                using (var command = key.CreateSubKey(@"shell\open\command")) command.SetValue("", exe + " \"%1\"");
                using (var app = key.CreateSubKey("Application"))
                {
                    app.SetValue("ApplicationName", name);
                    app.SetValue("ApplicationIcon", exe + ",0");
                }
            }
            using (var key = Registry.CurrentUser.CreateSubKey(caps))
            {
                key.SetValue("ApplicationName", name);
                key.SetValue("ApplicationDescription", "Web リンクとインターネット ショートカットをシンプルブラウザで開きます。");
                key.SetValue("ApplicationIcon", exe + ",0");
                using (var links = key.CreateSubKey("URLAssociations"))
                {
                    links.SetValue("http", progId);
                    links.SetValue("https", progId);
                }
            }
            using (var key = Registry.CurrentUser.CreateSubKey(@"Software\RegisteredApplications"))
                key.SetValue(name,caps);
            using (var verb = Registry.CurrentUser.CreateSubKey(@"Software\Classes\InternetShortcut\shell\SimpleBrowserOpen"))
            {
                verb.SetValue("", "シンプルブラウザで開く");
                verb.SetValue("Icon",exe + ",0");
                using (var cmd = verb.CreateSubKey("command")) cmd.SetValue("",exe + " \"%1\"");
            }
            SHChangeNotify(0x08000000,0,IntPtr.Zero,IntPtr.Zero);
            System.Diagnostics.Process.Start("ms-settings:defaultapps?registeredAppUser=" + Uri.EscapeDataString(name));
        }
        catch (Exception error) { MessageBox.Show(error.Message,"Web リンクの設定"); }
    }

    [DllImport("shell32.dll")]
    static extern void SHChangeNotify(int change,uint flags,IntPtr first,IntPtr second);

    void RegisterImageViewer()
    {
        try
        {
            RegisterImageTypes(Application.ExecutablePath);
            System.Diagnostics.Process.Start("ms-settings:defaultapps?registeredAppUser=SimpleBrowser%20Images");
        }
        catch (Exception error)
        {
            if (!(error is UnauthorizedAccessException || error is IOException ||
                  error is System.Security.SecurityException || error is System.ComponentModel.Win32Exception)) throw;
            MessageBox.Show(this, error.Message, "画像の設定");
        }
    }

    static void RegisterImageTypes(string executable)
    {
        const string caps = @"Software\SimpleBrowser\Images\Capabilities";
        const string type = @"Software\Classes\SimpleBrowser.Image";
        const string name = "SimpleBrowser Images";
        string exe = "\"" + executable + "\"";
        using (var key = Registry.CurrentUser.CreateSubKey(type))
        {
            key.SetValue("", "画像ファイル");
            using (var icon = key.CreateSubKey("DefaultIcon")) icon.SetValue("", exe + ",0");
            using (var command = key.CreateSubKey(@"shell\open\command")) command.SetValue("", exe + " \"%1\"");
            using (var app = key.CreateSubKey("Application")) app.SetValue("ApplicationName", name);
        }
        using (var key = Registry.CurrentUser.CreateSubKey(caps))
        {
            key.SetValue("ApplicationName", name);
            key.SetValue("ApplicationDescription", "画像をシンプルブラウザで開きます。");
            key.SetValue("ApplicationIcon", exe + ",0");
            using (var files = key.CreateSubKey("FileAssociations"))
                foreach (string ext in ImageTypes) files.SetValue(ext, "SimpleBrowser.Image");
        }
        using (var key = Registry.CurrentUser.CreateSubKey(@"Software\RegisteredApplications"))
            key.SetValue(name, caps);
    }

    enum DocumentKind { NewTab, Pdf, Image, Markdown, Page }

    static DocumentKind FileKind(string source)
    {
        if (string.IsNullOrEmpty(source) || source == "about:blank") return DocumentKind.NewTab;
        Uri uri;
        if (!Uri.TryCreate(source, UriKind.Absolute, out uri) ||
            !(uri.IsFile || uri.Scheme == "https" || uri.Scheme == "http")) return DocumentKind.Page;
        if (uri.AbsolutePath.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) return DocumentKind.Pdf;
        if (IsLocalImage(uri)) return DocumentKind.Image;
        if (uri.IsFile && IsLocalMarkdown(uri)) return DocumentKind.Markdown;
        return DocumentKind.Page;
    }

    async void DetectDocumentIcon(BrowserTab tab)
    {
        try
        {
            var core = tab.View.CoreWebView2;
            string source = core.Source;
            if (!IsWebAddress(source)) return;
            string mime = await core.ExecuteScriptAsync("document.contentType");
            if (tab.View.IsDisposed || core.Source != source || mime == null) return;
            if (mime == "\"application/pdf\"") tab.Kind = DocumentKind.Pdf;
            else if (mime.StartsWith("\"image/", StringComparison.Ordinal)) tab.Kind = DocumentKind.Image;
            else if (mime == "\"text/markdown\"") tab.Kind = DocumentKind.Markdown;
            else tab.Kind = FileKind(source);
            tabList.Invalidate();
        }
        catch (InvalidOperationException) { }
        catch (COMException) { }
    }

    readonly Bitmap[] documentIcons = new Bitmap[4];

    Bitmap DocumentIcon(DocumentKind kind)
    {
        int index = (int)kind;
        if (documentIcons[index] != null) return documentIcons[index];
        Bitmap bitmap = null;
        if (kind == DocumentKind.Pdf)
        {
            using (var stream = typeof(Browser).Assembly.GetManifestResourceStream("PdfTab.png"))
            if (stream != null)
                using (var icon = Image.FromStream(stream)) bitmap = new Bitmap(icon, 64, 64);
        }
        if (bitmap == null)
        {
            bitmap = new Bitmap(64,64);
            using (var g = Graphics.FromImage(bitmap))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                if (kind == DocumentKind.NewTab)
                {
                    using (var p = new Pen(Color.FromArgb(47,55,64),4.8f))
                    using (var outline = new GraphicsPath())
                    {
                        outline.AddArc(5,5,14,14,180,90);
                        outline.AddArc(45,5,14,14,270,90);
                        outline.AddArc(45,45,14,14,0,90);
                        outline.AddArc(5,45,14,14,90,90);
                        outline.CloseFigure();
                        g.DrawPath(p,outline);
                        p.LineJoin = LineJoin.Round;
                        g.DrawLines(p,new[] { new Point(20,5),new Point(26,17),new Point(59,17) });
                        for (int x=18; x<=46; x+=14) g.FillEllipse(p.Brush,x-4,32,8,8);
                    }
                }
                else if (kind == DocumentKind.Image)
                {
                    g.FillRectangle(Brushes.Teal,2,6,60,52);
                    g.FillEllipse(Brushes.Gold,39,12,13,13);
                    g.FillPolygon(Brushes.White,new[] {new Point(7,51),new Point(24,21),
                        new Point(36,40),new Point(45,31),new Point(58,51)});
                }
                else if (kind == DocumentKind.Markdown)
                {
                    g.FillRectangle(Brushes.SlateBlue,1,9,62,46);
                    using (var pen = new Pen(Color.White,6))
                    {
                        g.DrawLines(pen, new[] {new Point(10,46),new Point(10,19),new Point(21,33),
                            new Point(32,19),new Point(32,46)});
                        g.DrawLine(pen,47,18,47,41);
                        g.FillPolygon(Brushes.White,new[] {new Point(36,34),new Point(58,34),new Point(47,47)});
                    }
                }
            }
        }
        documentIcons[index] = bitmap;
        Disposed += delegate { bitmap.Dispose(); };
        return bitmap;
    }
}
