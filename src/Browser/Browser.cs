using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

sealed partial class Browser : Form
{
    const string AppName = "シンプルブラウザ";
    const string PageInteractions = @"
        (() => {
            window.addEventListener('dragover', event => {
                if (!event.isTrusted || event.defaultPrevented || !event.dataTransfer.types.includes('Files') ||
                    event.target.isContentEditable || event.target.closest?.('input,textarea,[contenteditable=true]')) return;
                event.preventDefault();
                event.dataTransfer.dropEffect = 'copy';
            });
            window.addEventListener('drop', event => {
                if (!event.isTrusted || event.defaultPrevented || window !== top ||
                    event.target.isContentEditable || event.target.closest?.('input,textarea,[contenteditable=true]')) return;
                const files = Array.from(event.dataTransfer.files);
                if (!files.length || !files.every(f => /\.(png|jpe?g|jfif|gif|webp|bmp|ico|avif|md|markdown|txt|html?|url|pdf)$/i.test(f.name))) return;
                if (!window.chrome.webview.postMessageWithAdditionalObjects) return;
                window.chrome.webview.postMessageWithAdditionalObjects('simplebrowser:drop',files);
                event.preventDefault();
            });
            window.addEventListener('pointerdown', event => {
                if (event.isTrusted) window.chrome.webview.postMessage(event.ctrlKey && event.button === 0
                    ? 'simplebrowser:ctrl-press' : 'simplebrowser:dismiss-popup');
            }, true);

            const loopback = ['localhost', '127.0.0.1', '[::1]'];
            const localWeb = loopback.includes(location.hostname) &&
                ['http:', 'https:'].includes(location.protocol);
            const localFile = location.protocol === 'file:' && location.hostname === '';
            if (window !== window.top || (!localWeb && !localFile)) return;

            document.addEventListener('click', event => {
                if (!event.isTrusted || event.defaultPrevented ||
                    !(event.target instanceof Element)) return;
                const link = event.target.closest('a[href]');
                if (!link) return;
                const href = link.getAttribute('href').trim();
                const rawShare = /^\\{2,}(?:a7\\share|h-220827-01\\共通)(?:\\|$)/i.test(href);
                const shareUrl = /^file:\/\/(?:a7|h-220827-01)\//i.test(href);
                if (!rawShare && !shareUrl && !(localWeb && /^file:/i.test(href))) return;

                event.preventDefault();
                window.chrome.webview.postMessage(rawShare ? href : link.href);
            });
        })();";
    readonly TextBox address = new TextBox { Dock = DockStyle.Fill, AccessibleName = "URL または検索語", MaxLength = 8192 };
    readonly Font interfaceFont = new Font("Meiryo UI", 10.5f);
    readonly Font toolbarFont = new Font("Meiryo UI", 13f);
    readonly Font addressFont = new Font("Segoe UI Variable Text", 11.5f);
    readonly Font memoFont = new Font("Meiryo UI", 11.5f);
    readonly Button back = MakeButton("‹", "戻る");
    readonly Button forward = MakeButton("›", "進む");
    readonly Button reload = MakeButton("↻", "再読み込み");
    static readonly Uri InputModePage = new Uri(Path.GetFullPath(Path.Combine(Application.StartupPath, @"..\入力切替ページ\input-mode.html")));
    readonly ToolStripStatusLabel status = new ToolStripStatusLabel("起動中…");
    Task<CoreWebView2Environment> environmentTask;
    WebView2 view { get { return activeTab == null ? null : activeTab.View; } }
    bool ready { get { return activeTab != null && activeTab.Ready; } }

    [STAThread]
    static void Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--configure-web-links")
        {
            ConfigureWebLinks();
            return;
        }
        if (args.Length == 2 && args[0] == "--edit-in-folder")
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            if (!File.Exists(args[1]))
            {
                MessageBox.Show("ファイルが見つからないか、アクセスできません。\n" + args[1], "フォルダ編集");
                return;
            }
            string path = Path.GetFullPath(args[1]);
            using (var window = new FolderEditor(Path.GetDirectoryName(path), path))
            {
                window.Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                window.StartPosition = FormStartPosition.CenterScreen;
                Application.Run(new BrowserLifetime(window));
            }
            return;
        }
        string initialAddress = args.Length == 0 ? "" : string.Join(" ", args);
        Uri launchTarget = GetExternalLaunchTarget(initialAddress);
        if (launchTarget != null && ForwardDocumentToOpenBrowser(launchTarget)) return;
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new BrowserLifetime(new Browser(initialAddress)));
    }

    // Editors and popup windows can remain open after the first browser closes.
    sealed class BrowserLifetime : ApplicationContext
    {
        public BrowserLifetime(Form browser) : base(browser) { }
        protected override void OnMainFormClosed(object sender, EventArgs e)
        {
            foreach (Form window in Application.OpenForms)
                if (window.TopLevel && window != MainForm && !window.IsDisposed && !window.Disposing &&
                    (window is Browser || window is FolderEditor || window is TextEditorWindow || window is ScreenshotWindow))
                {
                    MainForm = window;
                    return;
                }
            base.OnMainFormClosed(sender, e);
        }
    }

    readonly bool popupWindow;
    Browser(string initialAddress) : this(initialAddress, false) { }
    Browser(string initialAddress, bool popup)
    {
        popupWindow = popup;
        Text = AppName;
        // Select the native system icon size instead of scaling a fixed shell icon.
        using (var icons = typeof(Browser).Assembly.GetManifestResourceStream("SimpleBrowser.ico"))
            Icon = icons == null ? Icon.ExtractAssociatedIcon(Application.ExecutablePath)
                : new Icon(icons, SystemInformation.IconSize);
        ClientSize = new Size(Math.Min(1260, Screen.PrimaryScreen.WorkingArea.Width - 32), 740);
        MinimumSize = new Size(388, 360);
        StartPosition = FormStartPosition.CenterScreen;
        Font = interfaceFont;
        address.Font = addressFont;
        Disposed += delegate {
            memoFont.Dispose();
            addressFont.Dispose();
            toolbarFont.Dispose();
            interfaceFont.Dispose();
        };

        var bar = new TableLayoutPanel {
            Dock = DockStyle.Top, Height = 55, Padding = new Padding(9, 8, 9, 8),
            ColumnCount = 13, RowCount = 1, BackColor = Color.FromArgb(235, 241, 248)
        };
        const int toolbarButtonWidth = 49;
        for (int i = 0; i < 4; i++) bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, toolbarButtonWidth));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 89));
        for (int i = 0; i < 6; i++) bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, toolbarButtonWidth));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 11));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, toolbarButtonWidth));
        address.Margin = new Padding(5, 6, 5, 0);
        bar.Controls.Add(back, 0, 0);
        bar.Controls.Add(forward, 1, 0);
        bar.Controls.Add(reload, 2, 0);
        bar.Controls.Add(address, 4, 0);
        AddBrowserTools(bar);
        EnableDocumentDrop(bar);
        EnableDocumentDrop(address);
        EnableDocumentDrop(tabList);
        EnableDocumentDrop(pageHost);
        foreach (Control control in bar.Controls)
            if (control is Button) control.Font = toolbarFont;
        Controls.Add(CreateBrowserContent());
        Controls.Add(bar);

        bool middleHandled = false;
        back.MouseDown += (sender, args) => {
            if (args.Button == MouseButtons.Middle) middleHandled = false;
        };
        back.Click += delegate {
            middleHandled = (Control.MouseButtons & MouseButtons.Middle) != 0;
            if ((ModifierKeys & Keys.Control) != 0 || middleHandled)
                OpenPreviousPage((ModifierKeys & Keys.Control) == 0);
            else view.GoBack();
        };
        back.MouseUp += (sender, args) => {
            if (args.Button == MouseButtons.Middle && !middleHandled && back.ClientRectangle.Contains(args.Location))
                OpenPreviousPage();
        };
        forward.Click += delegate { view.GoForward(); };
        reload.Click += delegate { ReloadCurrentPage(); };
        address.KeyDown += (sender, args) => {
            if (args.KeyCode != Keys.Enter) return;
            args.SuppressKeyPress = true;
            Navigate();
        };
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        UpdateButtons();
        Shown += delegate {
            ApplyTabDpi();
            EnableNarrowLayout(bar);
            if (popupWindow) return;
            StartDocumentListener();
            RestoreTabGroups(initialAddress);
        };
    }

    void EnableNarrowLayout(TableLayoutPanel bar)
    {
        var actions = new Control[] { back, forward, reload, home, notes, googleSearch,
            favorites, pdfButton, screenshotButton, editButton };
        int originalHeight = bar.Height;
        float buttonWidth = bar.ColumnStyles[0].Width;
        bool stacked = false, autoCompact = false;
        Action fit = delegate {
            if (WindowState == FormWindowState.Minimized || IsDisposed || Disposing) return;
            bool narrow = ClientSize.Width < TabPixel(715);
            if (narrow != stacked)
            {
                stacked = narrow;
                bar.SuspendLayout();
                try
                {
                    bar.RowCount = narrow ? 2 : 1;
                    bar.Height = narrow ? originalHeight + TabPixel(40) : originalHeight;
                    bar.RowStyles.Clear();
                    bar.RowStyles.Add(new RowStyle(SizeType.Percent, narrow ? 50 : 100));
                    if (narrow) bar.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
                    for (int i = 0; i < 13; i++)
                    {
                        var col = bar.ColumnStyles[i];
                        if (narrow)
                        {
                            col.SizeType = i < 10 ? SizeType.Percent : SizeType.Absolute;
                            col.Width = i < 10 ? 10 : 0;
                        }
                        else
                        {
                            col.SizeType = i == 4 || i == 11 ? SizeType.Percent : SizeType.Absolute;
                            col.Width = i == 4 ? 89 : i == 11 ? 11 : buttonWidth;
                        }
                    }
                    bar.SetColumnSpan(address, narrow ? 9 : 1);
                    bar.SetColumn(address, narrow ? 0 : 4);
                    bar.SetColumn(homeOptions, narrow ? 9 : 12);
                    for (int i = 0; i < actions.Length; i++)
                        bar.SetCellPosition(actions[i], new TableLayoutPanelCellPosition(
                            narrow || i < 4 ? i : i + 1, narrow ? 1 : 0));
                }
                finally { bar.ResumeLayout(true); }
            }

            bool compact = ClientSize.Width < TabPixel(445);
            if (compact && !compactTabSidebar && !tabLayout.Panel1Collapsed)
            {
                autoCompact = true;
                ToggleTabSidebar();
            }
            else if (!compact && autoCompact)
            {
                autoCompact = false;
                if (compactTabSidebar) ToggleTabSidebar();
            }
            sidebarButton.Enabled = !compact;
        };
        ClientSizeChanged += delegate { fit(); };
        fit();
    }

    void ToggleMobileView()
    {
        var tab = activeTab;
        if (tab == null || !ready || !IsWebAddress(tab.View.CoreWebView2.Source)) return;
        var core = tab.View.CoreWebView2;
        if (tab.DesktopAgent == null)
        {
            string agent = core.Settings.UserAgent;
            string mobile = new Regex(@"\([^)]*\)").Replace(agent, "(Linux; Android 10; K)", 1);
            mobile = Regex.Replace(mobile, @" Edg/[\d.]+", "").Replace(" Safari/", " Mobile Safari/");
            core.Settings.UserAgent = mobile;
            tab.DesktopAgent = agent;
        }
        else
        {
            core.Settings.UserAgent = tab.DesktopAgent;
            tab.DesktopAgent = null;
        }
        core.Reload();
    }

    static Button MakeButton(string text, string label)
    {
        return new NeutralButton {
            Text = text, AccessibleName = label, Dock = DockStyle.Fill,
            Margin = new Padding(2, 3, 2, 3)
        };
    }

    sealed class NeutralButton : Button
    {
        public void KeepInputFocus()
        {
            SetStyle(ControlStyles.Selectable, false);
            TabStop = false;
        }

        public NeutralButton()
        {
            FlatStyle = FlatStyle.Flat;
            UseVisualStyleBackColor = false;
            SetStyle(ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            FlatAppearance.BorderSize = 0;
            FlatAppearance.MouseOverBackColor = Color.FromArgb(230, 230, 230);
            FlatAppearance.MouseDownBackColor = Color.FromArgb(213, 213, 213);
        }

        protected override bool ShowFocusCues { get { return false; } }

        public override void NotifyDefault(bool value)
        {
            base.NotifyDefault(false);
        }
    }

    [DllImport("user32.dll")]
    static extern IntPtr GetForegroundWindow();

    void ToggleInputMode()
    {
        if (GetForegroundWindow() != Handle) return;
        const byte kanjiKey = (byte)Keys.KanjiMode;
        keybd_event(kanjiKey, 0x29, 0, UIntPtr.Zero);
        keybd_event(kanjiKey, 0x29, 2, UIntPtr.Zero);
    }

    [DllImport("user32.dll")]
    static extern void keybd_event(byte key, byte scan, uint flags, UIntPtr extraInfo);

    // A live WebView can move between browser windows. Resolve its owner at event time.
    static async Task BindTabEvents(BrowserTab tab, string initialAddress)
    {
        var tabView = tab.View;
        var core = tabView.CoreWebView2;
        core.Settings.IsWebMessageEnabled = true;
        core.Settings.AreHostObjectsAllowed = false;
        core.ContextMenuRequested += (sender, args) => {
            var target = args.ContextMenuTarget;
            if (!target.HasLinkUri) return;
            Uri folder;
            if (!Uri.TryCreate(target.LinkUri,UriKind.Absolute,out folder) || !folder.IsFile) return;
            if (LocalUri(target.LinkUri) == null && !IsLocalHtml(DocumentUri(core.Source)) &&
                !(IsWebAddress(core.Source) && new Uri(core.Source).IsLoopback)) return;
            if (!Directory.Exists(folder.LocalPath)) return;
            foreach (bool embed in new[] { false, true })
            {
                var item = core.Environment.CreateContextMenuItem(
                    embed ? "フォルダを開いて編集（タブ組み込み）" : "フォルダを開いて編集（別ウィンドウ）", null,
                    CoreWebView2ContextMenuItemKind.Command);
                item.CustomItemSelected += delegate {
                    var owner = tab.Owner;
                    if (!owner.IsDisposed) owner.BeginInvoke((Action)(() => owner.ShowFolderEditor(folder.LocalPath,embed)));
                };
                args.MenuItems.Insert(0, item);
            }
        };
        DateTime ctrlPress = DateTime.MinValue;
        core.WebMessageReceived += (s, e) => {
            if (tab.Owner.activeTab != tab) return;
            string target;
            try { target = e.TryGetWebMessageAsString(); }
            catch (ArgumentException) { return; }
            if (target == "simplebrowser:drop")
            {
                if (e.AdditionalObjects == null) return;
                foreach (var item in e.AdditionalObjects)
                {
                    var file = item as CoreWebView2File;
                    Uri dropped = file == null ? null : DocumentUri(file.Path);
                    if (IsLaunchableDocument(dropped) && File.Exists(dropped.LocalPath))
                        tab.Owner.AddTab(dropped.AbsoluteUri);
                }
                return;
            }
            if (target == "simplebrowser:dismiss-popup" || target == "simplebrowser:ctrl-press")
            {
                ctrlPress = target == "simplebrowser:ctrl-press" ? DateTime.UtcNow : DateTime.MinValue;
                tab.Owner.CloseToolbarPopup();
                return;
            }

            Uri senderPage;
            if (!Uri.TryCreate(e.Source, UriKind.Absolute, out senderPage) ||
                !senderPage.Equals(tabView.Source)) return;
            if (target != null && target.StartsWith("simplebrowser:credential:", StringComparison.Ordinal))
            {
                tab.Owner.ShowCredentialChoice(tab, target);
                return;
            }
            if (target == "simplebrowser:toggle-ime" && senderPage.Equals(InputModePage))
            {
                if (tabView.ContainsFocus) tab.Owner.ToggleInputMode();
                return;
            }
            bool localWeb = IsWebAddress(e.Source) && senderPage.IsLoopback;
            if (!localWeb && !IsLocalHtml(LocalUri(e.Source))) return;

            Uri share = ManualShareUri(target);
            if (share != null)
            {
                if (IsLocalPdf(share) || IsInternetShortcut(share) || IsViewerFile(share))
                    tab.Owner.AddTab(share.AbsoluteUri, null, (ModifierKeys & Keys.Control) == 0 &&
                        (DateTime.UtcNow - ctrlPress).TotalMilliseconds > 500);
                else tab.Owner.OpenFolder(tab, share.LocalPath, true);
                return;
            }
            Uri local = localWeb ? LocalUri(target) : null;
            if (IsLocalHtml(local) &&
                (senderPage.AbsolutePath.Equals("/manual2", StringComparison.OrdinalIgnoreCase) ||
                 senderPage.AbsolutePath.StartsWith("/manual2/", StringComparison.OrdinalIgnoreCase)))
            {
                tab.Owner.Navigate(tab, local.AbsoluteUri, false);
                return;
            }
            if (local == null || !Directory.Exists(local.LocalPath))
            {
                tab.Owner.SetTabStatus(tab, "リンク先のフォルダを開けませんでした。");
                return;
            }

            tab.Owner.OpenFolder(tab, local.LocalPath);
        };
        core.FrameCreated += (s, e) => {
            e.Frame.WebMessageReceived += (frame, message) => {
                if (tab.Owner.activeTab != tab || (tab.Owner.activePopup == null && !tab.Owner.toolbarMenu.Visible)) return;
                try
                {
                    if (message.TryGetWebMessageAsString() == "simplebrowser:dismiss-popup")
                        tab.Owner.CloseToolbarPopup();
                }
                catch (ArgumentException) { }
            };
        };
        await core.AddScriptToExecuteOnDocumentCreatedAsync(PageInteractions);
        if (string.IsNullOrWhiteSpace(initialAddress) && core.Source == "about:blank")
            await core.ExecuteScriptAsync(PageInteractions);
        if (tab.Owner.IsDisposed || tabView.IsDisposed) return;
        core.HistoryChanged += delegate { tab.Owner.UpdateButtons(); };
        core.DocumentTitleChanged += delegate { tab.Owner.UpdateTabTitle(tab); };
        core.FaviconChanged += delegate { tab.Owner.UpdateTabFavicon(tab); };
        ulong? zoomNavigation = null;
        tabView.ZoomFactorChanged += delegate {
            // WebView2 can notify after Ctrl is released. Ignore its temporary zoom during navigation.
            if (!zoomNavigation.HasValue && tab == tab.Owner.activeTab)
                tab.Owner.RememberChangedZoom(tab);
            ApplyFixedZoom(tab);
            if (tab == tab.Owner.activeTab) tab.Owner.UpdateZoomDisplay();
        };
        core.SourceChanged += delegate {
            tab.Owner.RestoreSiteZoom(tab);
            if (core.Source != "about:blank" && !core.Source.StartsWith("data:text/html", StringComparison.OrdinalIgnoreCase))
                tab.PreviewFile = null;
            if (tab.Owner.activeTab == tab)
            {
                tab.Owner.address.Text = TabAddress(tab);
                if (tab.Owner.refreshFavoritePage != null) tab.Owner.refreshFavoritePage();
            }
            tab.Owner.UpdateTabTitle(tab);
            string page = TabAddress(tab);
            if (page.Length > 0 && page != tab.GroupPage)
            {
                tab.GroupPage = page;
                if (tab.Group != null) tab.Owner.SaveTabGroups(new[] { tab.Group });
            }
        };
        core.LaunchingExternalUriScheme += (s, e) => {
            e.Cancel = tab.Owner.activeTab != tab || !e.IsUserInitiated || !IsAppLink(e.Uri);
        };
        ulong? imageNavigation = null;
        core.NavigationStarting += (s, e) => {
            tab.CredentialVersion++;
            tab.CredentialToken = null;
            if (tab.Owner.activeTab == tab) tab.Owner.CloseCredentialChoice();
            if (tab.Owner.activeTab == tab && e.IsUserInitiated && !e.IsRedirected && IsAppLink(e.Uri)) return;
            bool filePreview = tab.PreviewNavigationPending &&
                (e.Uri == "about:blank" || e.Uri.StartsWith("data:text/html", StringComparison.OrdinalIgnoreCase));
            tab.PreviewNavigationPending = false;
            var explicitlyRequested = tab.RequestedLocalPage;
            tab.RequestedLocalPage = null;
            Uri local = LocalUri(e.Uri);
            bool fromLocalPage = IsLocalHtml(LocalUri(core.Source));
            bool localClick = fromLocalPage && e.IsUserInitiated && !e.IsRedirected;
            if (tab.Owner.activeTab == tab && (IsLocalPdf(local) || IsLocalImage(local) || IsPreviewFile(local)) &&
                !local.Equals(explicitlyRequested) &&
                !e.IsRedirected && e.NavigationKind == CoreWebView2NavigationKind.NewDocument &&
                e.IsUserInitiated && File.Exists(local.LocalPath))
            {
                e.Cancel = true;
                tab.Owner.BeginInvoke((Action)delegate { if (!tab.Owner.IsDisposed) tab.Owner.AddTab(local.AbsoluteUri); });
                return;
            }
            if (localClick && local != null && Directory.Exists(local.LocalPath))
            {
                e.Cancel = true;
                if (tab.Owner.activeTab == tab) tab.Owner.OpenFolder(tab, local.LocalPath);
                return;
            }
            Uri document = DocumentUri(e.Uri);
            bool requestedFileAllowed = (IsLocalImage(document) || IsLocalHtml(document) || IsLocalPdf(document)) &&
                !e.IsRedirected &&
                (document.Equals(explicitlyRequested) || e.NavigationKind == CoreWebView2NavigationKind.BackOrForward ||
                 (e.NavigationKind == CoreWebView2NavigationKind.Reload && document.Equals(tabView.Source)));
            bool localPageAllowed = (IsLocalHtml(local) || IsLocalPdf(local) || IsLocalImage(local)) && !e.IsRedirected &&
                (local.Equals(explicitlyRequested) || localClick ||
                 e.NavigationKind == CoreWebView2NavigationKind.BackOrForward ||
                 (e.NavigationKind == CoreWebView2NavigationKind.Reload && local.Equals(tabView.Source)));
            if (filePreview || e.Uri == "about:blank" || IsWebAddress(e.Uri) || localPageAllowed || requestedFileAllowed)
            {
                zoomNavigation = e.NavigationId;
                tab.FaviconReset = false;
                imageNavigation = IsLocalImage(document) ? (ulong?)e.NavigationId : null;
                tab.Owner.SetTabStatus(tab, "読み込み中…");
                return;
            }
            e.Cancel = true;
            tab.Owner.SetTabStatus(tab, "このリンクを開けませんでした。フォルダや HTML ファイルの場所を確認してください。");
        };
        tabView.KeyDown += (sender, args) => {
            if (args.KeyData == (Keys.Control | Keys.Shift | Keys.T))
            {
                args.SuppressKeyPress = true;
                tab.Owner.BeginInvoke((Action)tab.Owner.ReopenTab);
            }
        };
        core.NavigationCompleted += (s, e) => {
            if (zoomNavigation == e.NavigationId) zoomNavigation = null;
            tab.Owner.RestoreSiteZoom(tab);
            if (e.IsSuccess)
            {
                tab.Owner.SetTabStatus(tab, "準備完了");
                tab.Owner.DetectDocumentIcon(tab);
                tab.Owner.UpdateTabFavicon(tab);
                tab.Owner.FillSavedCredential(tab);
            }
            else if (e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
            {
                if (imageNavigation == e.NavigationId)
                    tab.Owner.ReportImageError(tab, "画像を読み込めませんでした（" + e.WebErrorStatus + "）。");
                else tab.Owner.SetTabStatus(tab, "ページを読み込めませんでした（" + e.WebErrorStatus + "）");
            }
            tab.Owner.UpdateTabTitle(tab);
            if (e.IsSuccess) tab.Owner.RecordVisit(tab);
            if (e.IsSuccess && core.Source == "https://luzzblog.com/calender/index.php#manual-week")
                ShowManualWeek(core);
            tab.Owner.UpdateButtons();
        };
        core.NewWindowRequested += async (s, e) => {
            e.Handled = true;
            if (!e.IsUserInitiated) return;
            bool activate = (ModifierKeys & Keys.Control) == 0 && (DateTime.UtcNow - ctrlPress).TotalMilliseconds > 500;
            ctrlPress = DateTime.MinValue;
            if (IsAppLink(e.Uri) && tab.Owner.activeTab == tab)
            {
                e.Handled = false;
                return;
            }
            if (IsWebAddress(e.Uri) || e.Uri == "about:blank")
            {
                var deferral = e.GetDeferral();
                BrowserTab popup = null;
                Browser opener = tab.Owner;
                Browser host = opener;
                bool connected = false;
                try
                {
                    var features = e.WindowFeatures;
                    if (features.HasSize || features.HasPosition || !features.ShouldDisplayToolbar)
                    {
                        host = new Browser("", true) { hideSingleTab = true };
                        host.environmentTask = tab.Owner.environmentTask;
                        var area = Screen.FromControl(opener).WorkingArea;
                        int width = features.HasSize ? (int)Math.Min(4096u, features.Width) + 90 : 920;
                        int height = features.HasSize ? (int)Math.Min(4096u, features.Height) + 110 : 720;
                        host.StartPosition = FormStartPosition.Manual;
                        host.Size = new Size(Math.Min(area.Width, Math.Max(620,width)),
                            Math.Min(area.Height, Math.Max(420,height)));
                        host.Location = new Point(area.Left + (area.Width-host.Width)/2, area.Top + (area.Height-host.Height)/2);
                        host.Show();
                    }
                    popup = host.CreateTab("", null, host != opener || activate);
                    if (await host.InitializeTab(popup, "") && !tabView.IsDisposed && !popup.View.IsDisposed)
                    {
                        e.NewWindow = popup.View.CoreWebView2;
                        connected = true;
                    }
                }
                catch (COMException)
                {
                    tab.Owner.SetTabStatus(tab, "ログイン用のウィンドウを開けませんでした。");
                }
                catch (InvalidOperationException)
                {
                    tab.Owner.SetTabStatus(tab, "ポップアップを元のタブに接続できませんでした。");
                }
                finally
                {
                    try { deferral.Complete(); }
                    catch (COMException) { tab.Owner.SetTabStatus(tab, "ポップアップの処理を完了できませんでした。"); }
                    catch (InvalidOperationException) { }
                    if (!connected && !host.IsDisposed)
                    {
                        if (host != opener) host.Close();
                        else if (popup != null && host.openTabs.Contains(popup)) host.CloseTab(popup);
                    }
                }
            }
            else if (tab.Owner.activeTab == tab && tab.Owner.OpenPdfFile(e.Uri, activate)) return;
            else if (tab.Owner.activeTab == tab && IsLocalHtml(LocalUri(core.Source)))
            {
                Uri local = LocalUri(e.Uri);
                if (local != null && Directory.Exists(local.LocalPath))
                    tab.Owner.OpenFolder(tab, local.LocalPath);
                else if (IsLocalHtml(local) || IsLocalImage(local) || IsPreviewFile(local))
                    tab.Owner.AddTab(local.AbsoluteUri, null, activate);
            }
        };
        core.WindowCloseRequested += delegate {
            if (tab.Owner.IsDisposed || !tab.Owner.IsHandleCreated) return;
            tab.Owner.BeginInvoke((Action)delegate {
                if (!tab.Owner.IsDisposed && tab.Owner.openTabs.Contains(tab)) tab.Owner.CloseTab(tab);
            });
        };
    }

    async Task<bool> InitializeTab(BrowserTab tab, string initialAddress)
    {
        WebView2 tabView = tab.View;
        try
        {
            string profile = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SimpleBrowser", "WebView2");
            if (environmentTask == null) environmentTask = CoreWebView2Environment.CreateAsync(null, profile);
            var environment = await environmentTask;
            if (IsDisposed || tabView.IsDisposed) return false;
            await tabView.EnsureCoreWebView2Async(environment);
            if (IsDisposed || tabView.IsDisposed) return false;
            tabView.AllowExternalDrop = true;

            await BindTabEvents(tab, initialAddress);
            if (IsDisposed || tabView.IsDisposed) return false;
            tab.Ready = true;
            SetTabStatus(tab, "URL、検索語、またはファイルのパスを入力してください。");
            if (activeTab == tab)
            {
                UpdateButtons();
                tabView.Focus();
                if (tab.FindRequested) FocusPageSearch(tab);
            }
            Navigate(tab, initialAddress, false);
            return true;
        }
        catch (Exception error)
        {
            if (IsDisposed || Disposing || tabView.IsDisposed) return false;
            if (environmentTask != null && environmentTask.IsFaulted) environmentTask = null;
            SetTabStatus(tab, "WebView2 を起動できませんでした。");
            if (activeTab == tab) MessageBox.Show(this, tab.Status + Environment.NewLine + error.Message, AppName);
            return false;
        }
    }

    void UpdateButtons()
    {
        pdfButton.Enabled = ready && !savingPdf && !string.IsNullOrEmpty(CurrentPage());
        editButton.Enabled = EditableFile() != null;
        address.Enabled = ready;
        home.Enabled = homeOptions.Enabled = favorites.Enabled = googleSearch.Enabled = ready;
        reload.Enabled = ready && (activeTab.PreviewFile != null || IsWebAddress(view.CoreWebView2.Source) ||
            IsLocalHtml(DocumentUri(view.CoreWebView2.Source)) || IsLocalImage(DocumentUri(view.CoreWebView2.Source)) ||
            IsLocalPdf(DocumentUri(view.CoreWebView2.Source)));
        UpdateZoomDisplay();
        back.Enabled = ready && view.CanGoBack;
        forward.Enabled = ready && view.CanGoForward;
    }

    static bool IsAppLink(string value)
    {
        Uri uri;
        if (!Uri.TryCreate(value, UriKind.Absolute, out uri)) return false;
        return value == "claude://claude.ai/new" ||
            uri.Scheme == "codex" || uri.Scheme == "chatgpt" ||
            uri.Scheme == "mailto" || uri.Scheme == "tel";
    }

    static bool IsWebAddress(string value)
    {
        Uri uri;
        return Uri.TryCreate(value, UriKind.Absolute, out uri) &&
            (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) &&
            !string.IsNullOrEmpty(uri.Host);
    }

    static string Destination(string input, out bool isSearch)
    {
        isSearch = false;
        string value = input.Trim();
        if (value.Length == 0) return null;
        if (Regex.IsMatch(value, @"^https?://", RegexOptions.IgnoreCase))
            return IsWebAddress(value) ? value : null;

        string host = value.Split(new[] { '/', ':', '?', '#' }, 2)[0];
        bool looksLikeHost = host.Contains(".") || host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || value.StartsWith("[");
        if (looksLikeHost && !Regex.IsMatch(value, @"\s") && IsWebAddress("https://" + value))
            return "https://" + value;
        if (Regex.IsMatch(value, @"^[a-z][a-z0-9+.-]*:", RegexOptions.IgnoreCase))
            return null;
        isSearch = true;
        return GoogleSearchUrl(value);
    }

    static Uri LocalUri(string value)
    {
        Uri uri;
        if (!Uri.TryCreate(value, UriKind.Absolute, out uri) || !uri.IsFile ||
            uri.IsUnc || uri.Host.Length != 0)
            return null;

        string path = uri.LocalPath;
        if (!Regex.IsMatch(path, @"^[a-z]:[\\/]", RegexOptions.IgnoreCase)) return null;

        var drive = new DriveInfo(path.Substring(0, 3));
        return drive.DriveType == DriveType.Network ? null : uri;
    }

    static Uri ManualShareUri(string value)
    {
        if (value == null) return null;
        if (value.StartsWith(@"\\", StringComparison.Ordinal))
            value = @"\\" + value.TrimStart('\\');
        Uri uri;
        if (!Uri.TryCreate(value, UriKind.Absolute, out uri) || !uri.IsFile || !uri.IsUnc)
            return null;

        string share;
        if (uri.Host.Equals("A7", StringComparison.OrdinalIgnoreCase)) share = @"\\A7\Share";
        else if (uri.Host.Equals("H-220827-01", StringComparison.OrdinalIgnoreCase)) share = @"\\H-220827-01\共通";
        else return null;
        string path = uri.LocalPath.TrimEnd('\\');
        return path.Equals(share, StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith(share + @"\", StringComparison.OrdinalIgnoreCase) ? uri : null;
    }

    static bool IsLocalHtml(Uri uri)
    {
        if (uri == null) return false;
        string extension = Path.GetExtension(uri.LocalPath);
        return string.Equals(extension, ".html", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(extension, ".htm", StringComparison.OrdinalIgnoreCase);
    }

    static bool IsLocalPdf(Uri uri)
    {
        return uri != null && string.Equals(Path.GetExtension(uri.LocalPath), ".pdf", StringComparison.OrdinalIgnoreCase);
    }

    static bool IsInternetShortcut(Uri uri)
    {
        return uri != null && string.Equals(Path.GetExtension(uri.LocalPath), ".url", StringComparison.OrdinalIgnoreCase);
    }

    // Shared files are viewable on explicit request, not trusted local pages.
    static bool IsViewerFile(Uri file)
    {
        return IsLocalImage(file) || IsPreviewFile(file) || IsLocalHtml(file);
    }

    static Uri DocumentUri(string value)
    {
        Uri local = LocalUri(value);
        if (local != null) return local;
        Uri remote;
        if (!Uri.TryCreate(value, UriKind.Absolute, out remote) || !remote.IsFile) return null;
        if (remote.IsUnc)
            return remote.Segments.Length >= 3 && (IsLocalPdf(remote) || IsInternetShortcut(remote) ||
                IsViewerFile(remote)) ? remote : null;
        // LocalUri excludes mapped network drives. Use the same viewer formats for mapped drives.
        return remote.Host.Length == 0 && Regex.IsMatch(remote.LocalPath, @"^[a-z]:[\\/]", RegexOptions.IgnoreCase) &&
            IsLaunchableDocument(remote) ? remote : null;
    }

    static string ReadInternetShortcut(string path)
    {
        using (var reader = new StreamReader(path, System.Text.Encoding.Default, true))
        {
            if (reader.BaseStream.Length > 64 * 1024) return null;
            bool inShortcut = false;
            string line;
            while ((line = reader.ReadLine()) != null)
            {
                line = line.Trim();
                if (line.StartsWith("[", StringComparison.Ordinal))
                    inShortcut = line.Equals("[InternetShortcut]", StringComparison.OrdinalIgnoreCase);
                int equals = line.IndexOf('=');
                if (!inShortcut || equals < 0 ||
                    !line.Substring(0, equals).Trim().Equals("URL", StringComparison.OrdinalIgnoreCase)) continue;
                string target = line.Substring(equals + 1).Trim();
                Uri uri;
                return IsWebAddress(target) && Uri.TryCreate(target, UriKind.Absolute, out uri) &&
                    uri.UserInfo.Length == 0 ? uri.AbsoluteUri : null;
            }
        }
        return null;
    }

    void OpenFolder(BrowserTab tab, string path, bool networkShare = false)
    {
        try
        {
            using (Process.Start(new ProcessStartInfo {
                FileName = path, Verb = "open", UseShellExecute = true
            })) { }
            SetTabStatus(tab, networkShare ? "共有フォルダをエクスプローラーに渡しました。" :
                "エクスプローラーでフォルダを開きました。");
        }
        catch (Win32Exception error)
        {
            SetTabStatus(tab, "フォルダを開けませんでした（" + error.Message + "）");
        }
    }

    void Navigate()
    {
        if (ready) Navigate(activeTab, address.Text, true);
    }

    void Navigate(BrowserTab tab, string input, bool recordSearch)
    {
        if (string.IsNullOrWhiteSpace(input)) return;
        Uri local = DocumentUri(input.Trim());
        if (local != null)
        {
            if (IsInternetShortcut(local))
            {
                string target = null;
                try { target = ReadInternetShortcut(local.LocalPath); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                if (target == null) SetTabStatus(tab, "Web ショートカットの URL を読み込めませんでした。");
                else tab.View.CoreWebView2.Navigate(target);
                return;
            }
            if (IsPreviewFile(local))
            {
                ShowFilePreview(tab, local);
                return;
            }
            if ((IsLocalHtml(local) || IsLocalPdf(local) || IsLocalImage(local)) && File.Exists(local.LocalPath))
            {
                tab.RequestedLocalPage = local;
                tab.View.CoreWebView2.Navigate(local.AbsoluteUri);
            }
            else if (IsLocalImage(local))
                ReportImageError(tab, "画像ファイルを確認できませんでした。保存場所、共有先への接続、読み取り権限を確認してください。");
            else
                SetTabStatus(tab, "既存の HTML、PDF、画像、Markdown、またはテキストファイルを指定してください。");
            return;
        }
        if (input.TrimStart().StartsWith(@"\\", StringComparison.Ordinal))
        {
            SetTabStatus(tab, "HTML、Markdown、テキスト、PDF、画像、または Web ショートカットの共有パスを指定してください。");
            return;
        }
        bool isSearch;
        string destination = Destination(input, out isSearch);
        if (destination == null)
        {
            SetTabStatus(tab, "有効な HTTP または HTTPS の URL を入力してください。");
            return;
        }
        if (recordSearch && isSearch) RememberSearch(input.Trim());
        tab.View.CoreWebView2.Navigate(destination);
    }

    [DataContract]
    sealed class TabHistory
    {
        [DataMember(Name = "currentIndex")] public int Index { get; set; }
        [DataMember(Name = "entries")] public Entry[] Entries { get; set; }
        [DataContract]
        public sealed class Entry
        {
            [DataMember(Name = "url")] public string Url { get; set; }
        }
    }

    static string PreviousPageUrl(string json)
    {
        using (var input = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json)))
        {
            var history = (TabHistory)new DataContractJsonSerializer(typeof(TabHistory)).ReadObject(input);
            if (history == null || history.Entries == null || history.Index <= 0 ||
                history.Index >= history.Entries.Length) return null;
            var entry = history.Entries[history.Index - 1];
            if (entry == null || !IsPageUrl(entry.Url)) return null;
            var file = DocumentUri(entry.Url);
            return IsWebAddress(entry.Url) || IsLocalHtml(file) || IsLocalPdf(file) || IsLocalImage(file) ||
                IsPreviewFile(file) ? entry.Url : null;
        }
    }

    async void OpenPreviousPage(bool activate = true)
    {
        if (!ready || !view.CanGoBack) return;
        var tab = activeTab;
        string url = null;
        try
        {
            string json = await tab.View.CoreWebView2.CallDevToolsProtocolMethodAsync("Page.getNavigationHistory", "{}");
            url = PreviousPageUrl(json);
        }
        catch (COMException) { }
        catch (InvalidOperationException) { }
        catch (SerializationException) { }
        if (IsDisposed || tab.View.IsDisposed || activeTab != tab) return;
        if (url == null) SetTabStatus(tab, "前のページを新しいタブで開けません。");
        else AddTab(url, null, activate);
    }

    void FocusPageSearch(BrowserTab tab)
    {
        tab.FindRequested = !tab.Ready;
        if (!tab.Ready) return;
        tab.View.Focus();
        BeginInvoke((Action)delegate {
            if (!IsDisposed && activeTab == tab && !tab.View.IsDisposed &&
                tab.View.ContainsFocus && GetForegroundWindow() == Handle)
                SendKeys.Send("^f");
        });
    }

    protected override bool ProcessCmdKey(ref Message message, Keys keyData)
    {
        if (activeTab != null && activeTab.Editor != null && keyData == (Keys.Control | Keys.F))
            return base.ProcessCmdKey(ref message,keyData);
        if (keyData == (Keys.Control | Keys.F) && activeTab != null &&
            (!ready || (!view.ContainsFocus && (address.Focused || tabList.Focused || newTabButton.Focused))))
        {
            FocusPageSearch(activeTab);
            return true;
        }
        if (keyData == (Keys.Control | Keys.Shift | Keys.T))
        {
            ReopenTab();
            return true;
        }
        if (keyData == (Keys.Control | Keys.T))
        {
            AddTab("");
            return true;
        }
        if (keyData == (Keys.Control | Keys.W))
        {
            CloseActiveTab();
            return true;
        }
        if (ready && keyData == (Keys.Control | Keys.L))
        {
            address.Focus();
            address.SelectAll();
            return true;
        }
        if (ready && reload.Enabled && (keyData == Keys.F5 || keyData == (Keys.Control | Keys.R)))
        {
            ReloadCurrentPage();
            return true;
        }
        return base.ProcessCmdKey(ref message, keyData);
    }
}
