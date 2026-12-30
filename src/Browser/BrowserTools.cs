using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

sealed partial class Browser
{
    const string DefaultHomePage = "https://www.google.com/";
    readonly Button home = MakeButton("⌂", "ホーム");
    readonly Button homeOptions = MakeButton("⋯", "メニュー");
    readonly Button favorites = MakeButton("★", "お気に入り");
    readonly Button notes = MakeButton("▤", "メモ");
    readonly Button googleSearch = MakeButton("🔍", "Google 検索");
    readonly Button pdfButton = MakeButton("", "現在のページを PDF で保存");
    readonly Button editButton = MakeButton("", "現在のファイルを編集");
    readonly ContextMenuStrip toolbarMenu = new ContextMenuStrip();
    bool savingPdf;
    readonly Dictionary<string, string> memoDrafts = new Dictionary<string, string>();
    string temporaryMemoDraft;
    Form activePopup;
    Form sidebarContents;
    Action refreshFavoritePage;
    readonly Panel toolSidebar = new Panel { Dock = DockStyle.Right, Visible = false, BackColor = Color.FromArgb(246, 248, 251) };
    readonly Panel toolSidebarDivider = new Panel {
        Dock = DockStyle.Right, Width = 6, Visible = false, Cursor = Cursors.VSplit,
        BackColor = Color.FromArgb(229, 232, 236), AccessibleName = "サイドバーの幅を調整"
    };
    readonly Panel toolSidebarBody = new Panel { Dock = DockStyle.Fill };
    readonly Label toolSidebarTitle = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(12, 0, 0, 0) };
    int toolSidebarWidth;
    int sidebarWidthAtDragStart;
    bool resizingToolSidebar;

    Control CreateBrowserContent()
    {
        var close = MakeButton("×", "サイドバーを閉じる");
        close.Dock = DockStyle.Right;
        close.Width = 38;
        close.Click += delegate { CloseToolSidebar(); };
        var header = new Panel { Dock = DockStyle.Top, Height = 40 };
        header.Controls.Add(toolSidebarTitle);
        header.Controls.Add(close);
        toolSidebar.Controls.Add(toolSidebarBody);
        toolSidebar.Controls.Add(header);

        var content = new Panel { Dock = DockStyle.Fill };
        content.Controls.Add(CreateTabLayout());
        content.Controls.Add(toolSidebarDivider);
        content.Controls.Add(toolSidebar);
        content.SizeChanged += delegate { FitToolSidebar(); };
        toolSidebarDivider.MouseDown += (sender, args) => {
            if (args.Button != MouseButtons.Left || sidebarContents == null) return;
            sidebarWidthAtDragStart = toolSidebar.Width;
            resizingToolSidebar = true;
            toolSidebarDivider.Capture = true;
        };
        toolSidebarDivider.MouseMove += delegate {
            if (!resizingToolSidebar) return;
            int right = content.PointToScreen(new Point(content.ClientSize.Width, 0)).X;
            int width = right - Cursor.Position.X - toolSidebarDivider.Width / 2;
            toolSidebar.Width = BoundToolSidebarWidth(width);
        };
        toolSidebarDivider.MouseUp += (sender, args) => {
            if (args.Button == MouseButtons.Left) toolSidebarDivider.Capture = false;
        };
        toolSidebarDivider.MouseCaptureChanged += delegate {
            if (!resizingToolSidebar || toolSidebarDivider.Capture) return;
            resizingToolSidebar = false;
            if (sidebarContents == null || sidebarWidthAtDragStart == toolSidebar.Width) return;
            bool isMemo = sidebarContents.Text == "メモ";
            toolSidebarWidth = (int)Math.Round(toolSidebar.Width / SidebarDpiScale);
            SaveBrowserData(data => {
                if (isMemo) data.MemoSidebarWidth = toolSidebarWidth;
                else data.FavoritesSidebarWidth = toolSidebarWidth;
            }, status.Text);
        };
        FormClosing += delegate { CloseToolSidebar(); };
        return content;
    }

    static bool IsPageUrl(string url)
    {
        Uri uri;
        return Uri.TryCreate(url, UriKind.Absolute, out uri) && uri.UserInfo.Length == 0 &&
            (uri.Scheme == "http" || uri.Scheme == "https" || uri.IsFile);
    }

    void RecordVisit(BrowserTab tab)
    {
        string url = TabAddress(tab);
        if (!IsPageUrl(url)) return;
        var visit = new BrowserVisit { Url = url, Title = tab.Title, Time = DateTime.UtcNow };
        SaveBrowserData(data => {
            var visits = data.Visits;
            if (visits.Count > 0 && visits[0].Url == url) visits.RemoveAt(0);
            visits.Insert(0, visit);
            if (visits.Count > 500) visits.RemoveRange(500, visits.Count - 500);
        }, status.Text);
    }

    void ShowHistory()
    {
        using (var dialog = new Form {
            Text = "閲覧履歴", Font = Font, StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(800, 470), MinimumSize = new Size(540, 300),
            ShowInTaskbar = false, Padding = new Padding(12)
        })
        {
            var filter = new TextBox { Dock = DockStyle.Fill, AccessibleName = "履歴を検索" };
            var search = new Panel { Dock = DockStyle.Top, Height = filter.PreferredHeight + 10 };
            search.Controls.Add(filter);
            search.Controls.Add(new Label { Text = "履歴を検索", Dock = DockStyle.Left, Width = 100 });
            var list = new ListView {
                View = View.Details, Dock = DockStyle.Fill, FullRowSelect = true,
                MultiSelect = false, HideSelection = false, AccessibleName = "閲覧履歴"
            };
            list.Columns.Add("閲覧日時", 155);
            list.Columns.Add("ページ名", 280);
            list.Columns.Add("URL", 310);
            var actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 46,
                Padding = new Padding(0, 6, 0, 0) };
            var open = new Button { Text = "新しいタブで開く", AutoSize = true, Enabled = false };
            var clear = new Button { Text = "履歴をすべて削除", AutoSize = true };
            var count = new Label { AutoSize = true, Margin = new Padding(10, 9, 0, 0) };
            actions.Controls.AddRange(new Control[] { open, clear, count });
            dialog.Controls.AddRange(new Control[] { list, search, actions });
            var visits = ReadBrowserData().Visits;
            Action refresh = delegate {
                list.BeginUpdate();
                list.Items.Clear();
                foreach (var visit in visits)
                {
                    if (!IsPageUrl(visit.Url) || (visit.Title + " " + visit.Url)
                        .IndexOf(filter.Text.Trim(), StringComparison.OrdinalIgnoreCase) < 0) continue;
                    list.Items.Add(new ListViewItem(new[] {
                        visit.Time.ToLocalTime().ToString("yyyy/MM/dd HH:mm"), visit.Title, visit.Url
                    }) { Tag = visit.Url });
                }
                list.EndUpdate();
                clear.Enabled = visits.Count > 0;
                count.Text = visits.Count == 0 ? "閲覧履歴はありません" : list.Items.Count + " 件";
            };
            filter.TextChanged += delegate { refresh(); };
            list.SelectedIndexChanged += delegate { open.Enabled = list.SelectedItems.Count > 0; };
            list.ItemActivate += delegate { open.PerformClick(); };
            open.Click += delegate {
                if (list.SelectedItems.Count == 0) return;
                dialog.Tag = list.SelectedItems[0].Tag;
                dialog.DialogResult = DialogResult.OK;
            };
            clear.Click += delegate {
                if (MessageBox.Show(dialog, "検索条件に関係なく閲覧履歴をすべて削除しますか？",
                    dialog.Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                    MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
                string error = SaveBrowserData(data => data.Visits.Clear(), "閲覧履歴を削除しました。");
                if (error != null) { MessageBox.Show(dialog, error); return; }
                visits.Clear();
                refresh();
            };
            refresh();
            dialog.Shown += delegate { filter.Focus(); };
            if (dialog.ShowDialog(this) == DialogResult.OK) AddTab((string)dialog.Tag);
        }
    }

    Form CreateSidebarContents(string title, Size size)
    {
        return new Form {
            Text = title, Font = Font, ClientSize = size, FormBorderStyle = FormBorderStyle.None,
            TopLevel = false, AutoScroll = true, BackColor = toolSidebar.BackColor,
            ShowInTaskbar = false
        };
    }

    void FitToolSidebar()
    {
        if (toolSidebar.Parent == null || toolSidebarWidth == 0) return;
        int target = (int)Math.Round(toolSidebarWidth * SidebarDpiScale);
        toolSidebar.Width = BoundToolSidebarWidth(target);
    }

    float SidebarDpiScale { get { return CurrentAutoScaleDimensions.Width / 96f; } }
    int SidebarPixel(int logical) { return (int)Math.Round(logical * SidebarDpiScale); }

    int BoundToolSidebarWidth(int target)
    {
        int browserMinimum = tabLayout.Panel1MinSize + tabLayout.Panel2MinSize + tabLayout.SplitterWidth;
        int available = toolSidebar.Parent.ClientSize.Width - browserMinimum - toolSidebarDivider.Width;
        int maximum = Math.Max(220, available);
        int minimum = Math.Min(maximum, (int)Math.Round(335 * SidebarDpiScale));
        return Math.Max(minimum, Math.Min(target, maximum));
    }

    bool ToggleOpenSidebar(string title)
    {
        if (sidebarContents == null || sidebarContents.Text != title) return false;
        CloseToolSidebar();
        return true;
    }

    void ShowToolSidebar(Form content)
    {
        CloseToolbarPopup();
        CloseToolSidebar();
        sidebarContents = content;
        toolSidebarTitle.Text = content.Text;
        var data = ReadBrowserData();
        toolSidebarWidth = content.Text == "メモ" ? data.MemoSidebarWidth : data.FavoritesSidebarWidth;
        if (toolSidebarWidth <= 0) toolSidebarWidth = content.ClientSize.Width + 20;
        FitToolSidebar();
        content.AutoScrollMinSize = new Size(0, content.ClientSize.Height);
        content.AutoScaleDimensions = new SizeF(96, 96);
        content.AutoScaleMode = AutoScaleMode.Dpi;
        content.Dock = DockStyle.Fill;
        toolSidebarBody.Controls.Add(content);
        toolSidebarDivider.Show();
        toolSidebar.Show();
        content.Show();
    }

    void CloseToolSidebar()
    {
        if (sidebarContents == null) return;
        var content = sidebarContents;
        if (resizingToolSidebar) toolSidebarDivider.Capture = false;
        sidebarContents = null;
        refreshFavoritePage = null;
        content.Close();
        toolSidebarDivider.Hide();
        toolSidebar.Hide();
    }

    void AddBrowserTools(TableLayoutPanel bar)
    {
        bar.Controls.Add(home, 3, 0);
        bar.Controls.Add(notes, 5, 0);
        bar.Controls.Add(googleSearch, 6, 0);
        bar.Controls.Add(favorites, 7, 0);
        bar.Controls.Add(pdfButton, 8, 0);
        bar.Controls.Add(screenshotButton, 9, 0);
        screenshotButton.Paint += DrawCamera;
        screenshotButton.Click += delegate { ShowScreenshots(); };
        bar.Controls.Add(editButton, 10, 0);
        editButton.Paint += DrawEditIcon;
        bar.Controls.Add(homeOptions, 12, 0);
        editButton.Click += delegate { EditCurrentFile(); };
        homeOptions.FlatStyle = FlatStyle.Flat;
        homeOptions.FlatAppearance.BorderSize = 0;

        var tooltips = new ToolTip();
        foreach (Button button in new[] { sidebarButton, back, forward, reload, home, homeOptions, favorites, notes, googleSearch, pdfButton, screenshotButton, editButton })
            tooltips.SetToolTip(button, button.AccessibleName);
        Disposed += delegate { tooltips.Dispose(); };

        sidebarButton.Click += delegate { ToggleTabSidebar(); };
        home.Click += delegate {
            string page = HomePage();
            if ((ModifierKeys & Keys.Control) != 0) AddTab(page, null, false);
            else OpenSavedPage(page);
        };
        home.MouseUp += (sender, args) => {
            if (args.Button == MouseButtons.Middle && home.ClientRectangle.Contains(args.Location))
                AddTab(HomePage());
        };
        ((NeutralButton)homeOptions).KeepInputFocus();
        var menu = toolbarMenu;
        menu.Items.Add("新規ファイルを作成…", null, delegate { ShowFileEditor(null); });
        menu.Items.Add("ファイルを開いて編集…", null, delegate { OpenFileForEditing(); });
        menu.Items.Add("フォルダを開いて編集…", null, delegate { OpenFolderEditor(); });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("新規Excelファイルを作成…", null, delegate { LaunchSpreadsheet(false); });
        menu.Items.Add("Excelファイルを開いて編集…", null, delegate { LaunchSpreadsheet(true); });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("閲覧履歴…", null, delegate { ShowHistory(); });
        var reopen = new ToolStripMenuItem("閉じたタブを開く", null, delegate { ReopenTab(); });
        reopen.ShortcutKeyDisplayString = "Ctrl+Shift+T";
        menu.Items.Add(reopen);
        var resetIcons = new ToolStripMenuItem("ファビコンをリセット");
        var resetCurrent = resetIcons.DropDownItems.Add("現在のタブ", null, delegate { ResetFavicons(false); });
        var resetAll = resetIcons.DropDownItems.Add("このウィンドウの全タブ", null, delegate { ResetFavicons(true); });
        resetIcons.DropDownOpening += delegate {
            resetCurrent.Enabled = CanResetFavicon(activeTab);
            resetAll.Enabled = openTabs.Any(CanResetFavicon);
        };
        menu.Items.Add(resetIcons);
        menu.Opening += delegate { reopen.Enabled = closedTabs.Count > 0; };
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("半角／全角を切り替え", null, delegate { BeginInvoke((Action)ToggleInputMode); });
        var mobile = menu.Items.Add("スマホ表示に切り替え（再読み込み）", null, delegate { ToggleMobileView(); });
        menu.Opening += delegate {
            mobile.Enabled = ready && IsWebAddress(view.CoreWebView2.Source);
            mobile.Text = activeTab != null && activeTab.DesktopAgent != null
                ? "PC表示に戻す（再読み込み）" : "スマホ表示に切り替え（再読み込み）";
        };
        menu.Items.Add(zoomMenuButton);
        zoomMenuButton.Click += delegate { ToggleZoomLock(); };
        menu.Opening += delegate { UpdateZoomDisplay(); };
        menu.Items.Add("動画の再生速度", null, delegate { ShowVideoSpeed(); });
        menu.Items.Add("ダウンロード", null, delegate {
            if (!ready) return;
            view.Focus();
            view.CoreWebView2.OpenDefaultDownloadDialog();
        });
        var downloadFolder = menu.Items.Add("ダウンロード先を指定…", null, delegate { ChooseDownloadFolder(); });
        menu.Opening += delegate { downloadFolder.Enabled = ready; };
        menu.Items.Add("ID・パスワード", null, delegate { ShowCredentials(); });
        menu.Items.Add("ホームの設定", null, delegate { ShowHomeSettings(); });
        menu.Items.Add("画像の既定アプリを設定…", null, delegate { RegisterImageViewer(); });
        menu.Items.Add("Webリンク・ショートカットの既定アプリを設定…", null, delegate { ConfigureWebLinks(); });
        Action<string> registerDocument = kind => {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                    Path.Combine(Application.StartupPath, "SimpleBrowser" + kind + ".exe")) { UseShellExecute = false });
            }
            catch (System.ComponentModel.Win32Exception error) { MessageBox.Show(this, error.Message, "既定のアプリの設定"); }
        };
        menu.Items.Add("PDFの既定アプリとアイコンを設定…", null, delegate { registerDocument("PDF"); });
        menu.Items.Add("テキストの既定アプリとアイコンを設定…", null, delegate { registerDocument("Text"); });
        homeOptions.Click += delegate { menu.Show(homeOptions, 0, homeOptions.Height); };
        Disposed += delegate { menu.Dispose(); };
        favorites.Click += delegate { ShowFavorites(); };
        notes.Click += delegate { ShowNotes(); };
        googleSearch.Click += delegate { ShowGoogleSearch(); };
        pdfButton.Click += SaveCurrentPageAsPdf;
        pdfButton.Paint += DrawPdfIcon;
        EnableDocumentDrop(pdfButton);
    }

    void DrawEditIcon(object sender, PaintEventArgs args)
    {
        var g = args.Graphics;
        var state = g.Save();
        float scale = g.DpiX / 96f;
        g.TranslateTransform(editButton.Width / 2f, editButton.Height / 2f);
        g.ScaleTransform(scale, scale);
        g.RotateTransform(-45);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using (var pen = new Pen(editButton.Enabled ? Color.FromArgb(28, 72, 126) : SystemColors.GrayText, 1.6f))
        {
            pen.LineJoin = System.Drawing.Drawing2D.LineJoin.Round;
            g.DrawPolygon(pen, new[] { new Point(-11, 0), new Point(-3, -6), new Point(4, -4),
                new Point(4, 4), new Point(-3, 6) });
            g.DrawLine(pen, -11, 0, -3, 0);
            g.FillEllipse(pen.Brush, -4.5f, -1.5f, 3, 3);
            g.FillRectangle(pen.Brush, 6, -4, 4, 8);
        }
        g.Restore(state);
    }

    void DrawPdfIcon(object sender, PaintEventArgs args)
    {
        int size = SidebarPixel(17);
        var paper = new Rectangle((pdfButton.Width - size) / 2, (pdfButton.Height - size) / 2, size, size);
        int left = paper.Left + SidebarPixel(2), right = paper.Right - SidebarPixel(2);
        int top = paper.Top, bottom = paper.Bottom - 1, fold = SidebarPixel(4);
        Color ink = pdfButton.Enabled ? Color.FromArgb(174, 43, 47) : SystemColors.GrayText;
        args.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using (var pen = new Pen(ink, SidebarDpiScale))
        using (var font = new Font("Segoe UI", 5.2f, FontStyle.Bold))
        {
            args.Graphics.DrawPolygon(pen, new[] { new Point(left, top), new Point(right - fold, top),
                new Point(right, top + fold), new Point(right, bottom), new Point(left, bottom) });
            args.Graphics.DrawLines(pen, new[] { new Point(right - fold, top), new Point(right - fold, top + fold),
                new Point(right, top + fold) });
            var text = Rectangle.FromLTRB(left + 1, top + fold, right - 1, bottom);
            TextRenderer.DrawText(args.Graphics, "PDF", font, text, ink,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
    }

    void EnableDocumentDrop(Control control)
    {
        control.AllowDrop = true;
        DragEventHandler acceptDocument = (sender, args) => {
            var files = args.Data.GetData(DataFormats.FileDrop) as string[];
            if (files != null && files.Any(file => IsLaunchableDocument(DocumentUri(file))))
                args.Effect = DragDropEffects.Copy;
        };
        control.DragEnter += acceptDocument;
        control.DragOver += acceptDocument;
        control.DragDrop += (sender, args) => {
            var files = args.Data.GetData(DataFormats.FileDrop) as string[];
            if (files == null) return;
            foreach (string file in files)
            {
                Uri document = DocumentUri(file);
                if (IsLaunchableDocument(document) && File.Exists(document.LocalPath))
                    AddTab(document.AbsoluteUri);
            }
        };
    }

    bool OpenPdfFile(string path, bool activate = true)
    {
        Uri local = LocalUri(path);
        if (!IsLocalPdf(local) || !File.Exists(local.LocalPath)) return false;
        AddTab(local.AbsoluteUri, null, activate);
        return true;
    }

    async void SaveCurrentPageAsPdf(object sender, EventArgs args)
    {
        if (!ready || savingPdf || string.IsNullOrEmpty(CurrentPage())) return;
        var tab = activeTab;
        var core = tab.View.CoreWebView2;
        string title = string.Concat((core.DocumentTitle ?? "").Select(character =>
            Path.GetInvalidFileNameChars().Contains(character) ? '_' : character)).Trim().TrimEnd('.');
        if (title.Length > 95) title = title.Substring(0, 95).TrimEnd('.', ' ');
        string destination;
        using (var dialog = new SaveFileDialog {
            Title = "ページを PDF で保存", Filter = "PDF ファイル (*.pdf)|*.pdf",
            DefaultExt = "pdf", AddExtension = true, OverwritePrompt = true,
            FileName = (title.Length == 0 ? "ページ" : "ページ - " + title) + ".pdf"
        })
        {
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            destination = dialog.FileName;
        }

        savingPdf = true;
        UpdateButtons();
        string temporary = Path.Combine(Path.GetDirectoryName(destination), Guid.NewGuid().ToString("N") + ".pdf");
        try
        {
            SetTabStatus(tab, "PDF を保存しています…");
            if (!await core.PrintToPdfAsync(temporary))
            {
                SetTabStatus(tab, "PDF を作成できませんでした。");
                return;
            }
            if (File.Exists(destination)) File.Replace(temporary, destination, null);
            else File.Move(temporary, destination);
            SetTabStatus(tab, "PDF を保存しました。");
        }
        catch (Exception error)
        {
            if (!IsStorageError(error) && !(error is System.Runtime.InteropServices.COMException) &&
                !(error is ArgumentException)) throw;
            SetTabStatus(tab, "PDF を保存できませんでした。");
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            savingPdf = false;
            if (!IsDisposed) UpdateButtons();
        }
    }

    string HomePage()
    {
        string page = ReadBrowserData().HomePage;
        return string.IsNullOrEmpty(page) ? DefaultHomePage : page;
    }

    static string GoogleSearchUrl(string query)
    {
        return DefaultHomePage + "search?q=" + Uri.EscapeDataString(query);
    }

    void RememberSearch(string query)
    {
        SaveBrowserData(data => {
            data.SearchHistory.RemoveAll(term => string.Equals(term, query, StringComparison.OrdinalIgnoreCase));
            data.SearchHistory.Insert(0, query);
            const int HistoryLimit = 30;
            if (data.SearchHistory.Count > HistoryLimit)
                data.SearchHistory.RemoveRange(HistoryLimit, data.SearchHistory.Count - HistoryLimit);
        }, "検索しています…");
    }

    void ShowGoogleSearch()
    {
        var window = ToolWindow(googleSearch, "Google 検索", new Size(490, 288));
        var input = new TextBox { AccessibleName = "検索語", MaxLength = 8192 };
        input.SetBounds(14, 15, 371, 29);
        var submit = new NeutralButton { Text = "検索" };
        submit.SetBounds(396, 13, 80, 32);
        var label = new Label { Text = "検索履歴", Location = new Point(14, 61), AutoSize = true };
        var history = new ListBox { AccessibleName = "検索履歴", IntegralHeight = false, HorizontalScrollbar = true };
        history.SetBounds(14, 86, 462, 153);
        var remove = new NeutralButton { Text = "選択を削除", Enabled = false };
        var clear = new NeutralButton { Text = "すべて削除" };
        remove.SetBounds(224, 51, 120, 31);
        clear.SetBounds(350, 51, 126, 31);
        var feedback = new Label { Location = new Point(14, 249), Size = new Size(462, 25) };
        Action refresh = delegate {
            history.Items.Clear();
            foreach (string term in ReadBrowserData().SearchHistory) history.Items.Add(term);
            remove.Enabled = false;
            clear.Enabled = history.Items.Count > 0;
            feedback.Text = clear.Enabled ? "" : "検索履歴はまだありません。";
        };
        refresh();
        history.SelectedIndexChanged += delegate {
            remove.Enabled = history.SelectedItem != null;
            if (remove.Enabled) input.Text = (string)history.SelectedItem;
        };
        bool confirming = false;
        Action reset = delegate { confirming = false; clear.Text = "すべて削除"; };
        history.Click += delegate { reset(); };
        input.TextChanged += delegate { reset(); };
        Action<bool> erase = all => {
            string selected = history.SelectedItem as string;
            if (!all && selected == null) return;
            if (all && !confirming)
            {
                confirming = true;
                clear.Text = "削除を確定";
                feedback.Text = "すべての検索履歴を削除しますか？";
                return;
            }
            reset();
            string error = SaveBrowserData(data => {
                if (all) data.SearchHistory.Clear();
                else data.SearchHistory.RemoveAll(t => string.Equals(t,selected,StringComparison.OrdinalIgnoreCase));
            }, "検索履歴を削除しました。");
            if (error != null) { feedback.Text = error; return; }
            if (all || input.Text == selected) input.Clear();
            refresh();
        };
        remove.Click += delegate { erase(false); };
        clear.Click += delegate { erase(true); };
        history.KeyDown += (s,e) => {
            if (e.KeyData == Keys.Delete) { e.SuppressKeyPress = true; erase(false); }
        };
        history.DoubleClick += delegate { submit.PerformClick(); };
        submit.Click += delegate {
            string query = input.Text.Trim();
            if (query.Length == 0)
            {
                feedback.Text = "検索語を入力してください。";
                input.Focus();
                return;
            }

            RememberSearch(query);
            AddTab(GoogleSearchUrl(query));
            window.Close();
        };
        window.Controls.AddRange(new Control[] { input, submit, label, history, feedback, remove, clear });
        window.AcceptButton = submit;
        window.Shown += delegate { input.Focus(); };
        ShowPopup(window);
    }

    void OpenSavedPage(string page)
    {
        address.Text = page;
        Navigate();
    }

    string CurrentPage()
    {
        if (!ready) return null;
        var core = view.CoreWebView2;
        string page = core.Source;
        return IsWebAddress(page) || IsLocalHtml(LocalUri(page)) ? page : null;
    }

    void ShowHomeSettings()
    {
        string current = CurrentPage();
        ShowInput(homeOptions, "ホームの設定", "URL または HTML のパス（空欄で解除）",
            ReadBrowserData().HomePage, "保存", input => {
                if (input.Length == 0) return SaveHome("");
                if (IsWebAddress(input)) return SaveHome(input);

                Uri local = LocalUri(input);
                if (IsLocalHtml(local) && File.Exists(local.LocalPath)) return SaveHome(local.AbsoluteUri);
                return "http://・https:// で始まる URL、または既存の HTML ファイルを指定してください。";
            }, current);
    }

    string SaveHome(string page)
    {
        return SaveBrowserData(data => data.HomePage = page,
            string.IsNullOrEmpty(page) ? "ホーム設定を解除しました。" : "ホームを設定しました。");
    }

    static string FavoriteAddress(string input)
    {
        input = input.Trim();
        Uri local = LocalUri(input);
        if (IsLocalHtml(local) && File.Exists(local.LocalPath)) return local.AbsoluteUri;
        bool isSearch;
        string page = Destination(input, out isSearch);
        return isSearch ? null : page;
    }

    void ShowFavorites()
    {
        if (ToggleOpenSidebar("お気に入り")) return;
        var window = CreateSidebarContents("お気に入り", new Size(490, 370));
        var list = new ListBox {
            AccessibleName = "お気に入り一覧", DisplayMember = "DisplayTitle", IntegralHeight = false
        };
        list.SetBounds(14, 14, 462, 188);
        var details = new Label { Location = new Point(14, 208), Size = new Size(462, 24), AutoEllipsis = true };
        var edit = new NeutralButton { Text = "編集", AccessibleName = "選択したお気に入りを編集" };
        edit.SetBounds(394, 204, 82, 32);
        var add = new NeutralButton { Text = "現在のページを登録" };
        add.SetBounds(14, 238, 162, 32);
        var remove = new NeutralButton { Text = "登録解除" };
        remove.SetBounds(304, 238, 82, 32);
        var open = new NeutralButton { Text = "開く" };
        open.SetBounds(394, 238, 82, 32);
        var urlLabel = new Label { Text = "URL で新規登録", Location = new Point(14, 280), AutoSize = true };
        var url = new TextBox { AccessibleName = "登録する URL", MaxLength = 8192 };
        url.SetBounds(14, 309, 354, 29);
        var register = new NeutralButton { Text = "新規登録" };
        register.SetBounds(377, 307, 99, 32);
        var feedback = new Label { Location = new Point(14, 346), Size = new Size(462, 23) };
        Action fitFavorites = delegate {
            int right = window.ClientSize.Width - SidebarPixel(14);
            FitSidebarField(list, right);
            edit.Left = right - edit.Width;
            FitSidebarField(details, edit.Left - SidebarPixel(8));
            FitSidebarField(feedback, right);
            int gap = SidebarPixel(8);
            int actionSpace = Math.Max(3, right - add.Left - 2 * gap);
            add.Width = Math.Min(SidebarPixel(162), Math.Max(1, actionSpace - 2 * SidebarPixel(76)));
            open.Width = remove.Width = Math.Min(SidebarPixel(82), (actionSpace - add.Width) / 2);
            open.Left = right - open.Width;
            remove.Left = open.Left - gap - remove.Width;
            register.Left = right - register.Width;
            FitSidebarField(url, register.Left - SidebarPixel(9));
        };
        window.ClientSizeChanged += delegate { fitFavorites(); };
        window.Shown += delegate { fitFavorites(); };

        Action refreshSelection = delegate {
            var selected = list.SelectedItem as BrowserFavorite;
            edit.Enabled = open.Enabled = remove.Enabled = selected != null;
            details.Text = selected != null ? selected.Url : "お気に入りはまだありません。";
        };
        Action refreshRegistration = delegate {
            string page = CurrentPage();
            var items = list.DataSource as List<BrowserFavorite>;
            add.Enabled = page != null && (items == null || !items.Any(item => item.Url == page));
        };
        Action refreshItems = delegate {
            var items = ReadBrowserData().Favorites;
            list.DataSource = items;
            refreshRegistration();
            refreshSelection();
        };
        Action<string, string> saveFavorite = (page, pageTitle) => {
            bool added = false;
            string error = SaveBrowserData(saved => {
                if (saved.Favorites.Any(item => item.Url == page)) return;
                saved.Favorites.Add(new BrowserFavorite { Title = pageTitle, Url = page });
                added = true;
            }, "お気に入りを更新しました。");
            feedback.Text = error ?? (added ? "登録しました。" : "すでに登録されています。");
            refreshItems();
            if (error == null) url.Clear();
        };
        list.SelectedIndexChanged += delegate { refreshSelection(); };
        add.Click += delegate {
            string page = CurrentPage();
            if (page != null) saveFavorite(page, view.CoreWebView2.DocumentTitle);
        };
        register.Click += delegate {
            string page = FavoriteAddress(url.Text);
            if (page == null)
            {
                feedback.Text = "URL または既存の HTML ファイルを入力してください。";
                return;
            }
            saveFavorite(page, "");
        };
        edit.Click += delegate {
            var selected = list.SelectedItem as BrowserFavorite;
            if (selected == null) return;
            using (var dialog = ToolWindow(edit, "お気に入りを編集", new Size(420, 210)))
            {
                var titleLabel = new Label { Text = "表示名", AutoSize = true, Location = new Point(12, 10) };
                var title = new TextBox { Text = selected.Title, AccessibleName = "表示名" };
                title.SetBounds(12, 35, 396, 28);
                var addressLabel = new Label { Text = "URL", AutoSize = true, Location = new Point(12, 70) };
                var addressBox = new TextBox { Text = selected.Url, AccessibleName = "URL", MaxLength = 8192 };
                addressBox.SetBounds(12, 95, 396, 28);
                var message = new Label { Location = new Point(12, 131), Size = new Size(396, 32) };
                var cancel = new NeutralButton { Text = "キャンセル", DialogResult = DialogResult.Cancel };
                cancel.SetBounds(200, 167, 100, 32);
                var save = new NeutralButton { Text = "保存" };
                save.SetBounds(308, 167, 100, 32);
                save.Click += delegate {
                    string page = addressBox.Text.Trim() == selected.Url ? selected.Url : FavoriteAddress(addressBox.Text);
                    if (page == null)
                    {
                        message.Text = "URL または既存の HTML ファイルを入力してください。";
                        return;
                    }
                    string conflict = null;
                    string error = SaveBrowserData(saved => {
                        var item = saved.Favorites.Find(f => f.Url == selected.Url);
                        if (item == null || item.Title != selected.Title)
                            conflict = "登録内容が変わりました。お気に入りを開き直してください。";
                        else if (saved.Favorites.Any(f => f != item && f.Url == page))
                            conflict = "この URL はすでに登録されています。";
                        else
                        {
                            item.Url = page;
                            item.Title = title.Text.Trim();
                        }
                    }, "");
                    if (error != null || conflict != null) { message.Text = error ?? conflict; return; }
                    refreshItems();
                    list.SelectedItem = ((List<BrowserFavorite>)list.DataSource).Find(f => f.Url == page);
                    feedback.Text = "変更を保存しました。";
                    dialog.DialogResult = DialogResult.OK;
                };
                dialog.Controls.AddRange(new Control[] { titleLabel, title, addressLabel, addressBox, message, cancel, save });
                dialog.AcceptButton = save;
                dialog.CancelButton = cancel;
                dialog.ShowDialog(this);
            }
        };
        url.KeyDown += (sender, args) => {
            if (args.KeyCode != Keys.Enter) return;
            args.SuppressKeyPress = true;
            register.PerformClick();
        };
        remove.Click += delegate {
            var selected = list.SelectedItem as BrowserFavorite;
            if (selected == null) return;
            string error = SaveBrowserData(saved => saved.Favorites.RemoveAll(item => item.Url == selected.Url),
                "お気に入りの登録を解除しました。");
            feedback.Text = error ?? "登録を解除しました。";
            refreshItems();
        };
        open.Click += delegate {
            var selected = list.SelectedItem as BrowserFavorite;
            if (selected == null) return;
            OpenSavedPage(selected.Url);
        };
        list.DoubleClick += delegate { open.PerformClick(); };
        EnableFavoriteReordering(list, (favorite, slot) => {
            var items = (List<BrowserFavorite>)list.DataSource;
            int from = items.IndexOf(favorite);
            int target = slot > from ? slot - 1 : slot;
            if (from < 0 || target == from) return;
            string neighbor = items[target].Url;
            string error = SaveBrowserData(saved => {
                int position = saved.Favorites.FindIndex(item => item.Url == favorite.Url);
                int relative = saved.Favorites.FindIndex(item => item.Url == neighbor);
                if (position < 0 || relative < 0) return;
                var moving = saved.Favorites[position];
                saved.Favorites.RemoveAt(position);
                saved.Favorites.Insert(relative, moving);
            }, "お気に入りを並べ替えました。");
            feedback.Text = error ?? "並べ替えました。";
            refreshItems();
            var moved = ((List<BrowserFavorite>)list.DataSource).Find(item => item.Url == favorite.Url);
            if (moved != null) list.SelectedItem = moved;
        });
        window.Controls.AddRange(new Control[] { list, details, edit, add, remove, open, urlLabel, url, register, feedback });
        window.AcceptButton = open;
        refreshItems();
        ShowToolSidebar(window);
        refreshFavoritePage = refreshRegistration;
    }

    static void EnableFavoriteReordering(ListBox list, Action<BrowserFavorite, int> move)
    {
        BrowserFavorite dragged = null;
        Point start = Point.Empty;
        list.AllowDrop = true;
        list.MouseDown += (sender, args) => {
            int index = list.IndexFromPoint(args.Location);
            dragged = args.Button == MouseButtons.Left && index >= 0 && list.Items.Count > 1
                ? (BrowserFavorite)list.Items[index] : null;
            start = args.Location;
        };
        list.MouseUp += delegate { dragged = null; };
        list.MouseMove += (sender, args) => {
            if (dragged == null || args.Button != MouseButtons.Left) return;
            Size threshold = SystemInformation.DragSize;
            var origin = new Rectangle(start.X - threshold.Width / 2, start.Y - threshold.Height / 2,
                threshold.Width, threshold.Height);
            if (origin.Contains(args.Location)) return;
            try { list.DoDragDrop(dragged, DragDropEffects.Move); }
            finally { dragged = null; }
        };
        DragEventHandler update = (sender, args) => {
            if (dragged == null || !args.Data.GetDataPresent(typeof(BrowserFavorite))) return;
            args.Effect = DragDropEffects.Move;
            Point point = list.PointToClient(new Point(args.X, args.Y));
            if (point.Y < 8 && list.TopIndex > 0) list.TopIndex--;
            else if (point.Y >= list.ClientSize.Height - 8 &&
                list.GetItemRectangle(list.Items.Count - 1).Bottom > list.ClientSize.Height)
                list.TopIndex++;
            int index = list.IndexFromPoint(point);
            if (index >= 0) list.SelectedIndex = index;
        };
        list.DragEnter += update;
        list.DragOver += update;
        list.DragDrop += (sender, args) => {
            if (dragged == null || !args.Data.GetDataPresent(typeof(BrowserFavorite))) return;
            Point point = list.PointToClient(new Point(args.X, args.Y));
            int index = list.IndexFromPoint(point);
            if (index < 0) index = list.Items.Count;
            else
            {
                Rectangle row = list.GetItemRectangle(index);
                if (point.Y >= row.Top + row.Height / 2) index++;
            }
            move(dragged, index);
            args.Effect = DragDropEffects.Move;
        };
    }


    Form ToolWindow(Control anchor, string title, Size size)
    {
        var window = new Form {
            Text = title, Font = Font, ClientSize = size, FormBorderStyle = FormBorderStyle.FixedToolWindow,
            StartPosition = FormStartPosition.Manual, ShowInTaskbar = false, KeyPreview = true, ControlBox = false
        };
        window.Load += delegate {
            Point below = anchor.PointToScreen(new Point(anchor.Width, anchor.Height));
            Rectangle bounds = Screen.FromControl(anchor).WorkingArea;
            window.Location = new Point(
                Math.Max(bounds.Left, Math.Min(below.X - window.Width, bounds.Right - window.Width)),
                Math.Max(bounds.Top, Math.Min(below.Y, bounds.Bottom - window.Height)));
        };
        window.KeyDown += (sender, args) => {
            if (args.KeyCode == Keys.Escape)
            {
                args.SuppressKeyPress = true;
                window.Close();
            }
        };
        return window;
    }

    void ShowPopup(Form window)
    {
        CloseToolbarPopup();
        activePopup = window;
        window.Deactivate += delegate {
            if (window.IsDisposed || !window.IsHandleCreated) return;
            window.BeginInvoke((Action)delegate {
                if (!window.IsDisposed && window.Visible && Form.ActiveForm != window) window.Close();
            });
        };
        window.FormClosed += delegate {
            if (activePopup == window) activePopup = null;
        };
        window.AutoScaleDimensions = new SizeF(96, 96);
        window.AutoScaleMode = AutoScaleMode.Dpi;
        window.Show(this);
    }

    void CloseToolbarPopup()
    {
        CloseCredentialChoice();
        if (toolbarMenu.Visible) toolbarMenu.Close(ToolStripDropDownCloseReason.AppClicked);
        if (activePopup != null) activePopup.Close();
    }

    void ShowInput(Button button, string title, string fieldLabel, string initialValue, string action,
        Func<string, string> submit, string currentPage = null)
    {
        var window = ToolWindow(button, title, new Size(530, currentPage == null ? 120 : 164));
        var label = new Label { Text = fieldLabel, AutoSize = true, Location = new Point(14, 12) };
        var input = new TextBox { Text = initialValue, AccessibleName = fieldLabel, MaxLength = 8192 };
        input.SetBounds(14, 39, 413, 29);
        var commit = new NeutralButton { Text = action };
        commit.SetBounds(436, 37, 80, 32);
        var feedback = new Label { ForeColor = Color.Firebrick, Location = new Point(14, 77), Size = new Size(502, 43) };
        commit.Click += delegate {
            string error = submit(input.Text.Trim());
            if (error == null) window.Close();
            else feedback.Text = error;
        };
        window.Controls.AddRange(new Control[] { label, input, commit, feedback });
        if (currentPage != null)
        {
            var useCurrent = new NeutralButton { Text = "現在のページを使う" };
            useCurrent.SetBounds(14, 120, 174, 32);
            useCurrent.Click += delegate { input.Text = currentPage; input.Focus(); };
            window.Controls.Add(useCurrent);
        }
        window.AcceptButton = commit;
        window.Shown += delegate { input.Focus(); input.SelectAll(); };
        ShowPopup(window);
    }

    void ShowNotes()
    {
        if (ToggleOpenSidebar("メモ")) return;
        float dpiScale = CurrentAutoScaleDimensions.Height / 96f;
        int height = Math.Min(640, (int)(Screen.FromControl(notes).WorkingArea.Height / dpiScale) - 65);
        var window = CreateSidebarContents("メモ", new Size(570, Math.Max(410, height)));
        var tabs = new TabControl {
            Dock = DockStyle.Fill, DrawMode = TabDrawMode.OwnerDrawFixed,
            SizeMode = TabSizeMode.Fixed, ItemSize = new Size(133, 34), AccessibleName = "メモの種類"
        };
        var temporary = new TabPage("一時メモ");
        var regular = new TabPage("通常メモ");
        var snippets = new TabPage("定型コピー");
        tabs.TabPages.AddRange(new[] { temporary, regular, snippets });
        AddSnippetPage(snippets);
        tabs.DrawItem += (sender, args) => {
            bool selected = args.Index == tabs.SelectedIndex;
            using (var fill = new SolidBrush(selected ? Color.White : Color.FromArgb(231, 231, 231)))
                args.Graphics.FillRectangle(fill, args.Bounds);
            TextRenderer.DrawText(args.Graphics, tabs.TabPages[args.Index].Text, Font, args.Bounds, Color.FromArgb(44, 44, 44),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        };
        window.Controls.Add(tabs);
        height = window.ClientSize.Height - 46;
        var list = new ListView {
            View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false,
            AccessibleName = "保存したメモ"
        };
        list.SetBounds(14, 14, 542, 157);
        list.Columns.Add("メモ", 155);
        list.Columns.Add("抜粋", 357);
        var data = ReadBrowserData();
        foreach (var note in data.Notes) list.Items.Add(MemoListItem(note));
        Action updateCount = delegate { regular.Text = "通常メモ  " + list.Items.Count; };
        updateCount();

        var add = new NeutralButton { Text = "新規", AccessibleName = "新しいメモ" };
        add.SetBounds(476, 181, 80, 31);
        var heading = new Label { Text = "新しいメモ", Location = new Point(14, 187), AutoSize = true };
        var editor = new TextBox {
            Multiline = true, AcceptsReturn = true, ScrollBars = ScrollBars.Vertical,
            AccessibleName = "メモ本文", Font = memoFont
        };
        editor.SetBounds(14, 221, 542, height - 278);
        var remove = new NeutralButton { Text = "削除", AccessibleName = "選択したメモを削除", Enabled = false };
        remove.SetBounds(370, height - 42, 96, 32);
        var save = new NeutralButton { Text = "保存" };
        save.SetBounds(476, height - 42, 80, 32);
        var feedback = new Label { Location = new Point(14, height - 40), Size = new Size(350, 32) };
        Action fitRegular = delegate {
            int right = regular.ClientSize.Width - SidebarPixel(14);
            FitSidebarField(list, right);
            FitSidebarField(editor, right);
            add.Left = right - add.Width;
            save.Left = right - save.Width;
            remove.Left = save.Left - SidebarPixel(10) - remove.Width;
            FitSidebarField(feedback, remove.Left - SidebarPixel(8));
        };
        regular.ClientSizeChanged += delegate { fitRegular(); };
        window.Shown += delegate { fitRegular(); };
        if (list.Items.Count == 0) feedback.Text = "保存したメモはまだありません。";

        BrowserNote selectedNote = null;
        string pendingRemoval = null;
        Action resetRemoval = delegate {
            pendingRemoval = null;
            remove.Text = "削除";
            remove.Enabled = selectedNote != null;
        };
        string newDraft;
        if (memoDrafts.TryGetValue("", out newDraft)) editor.Text = newDraft;
        Action keepDraft = delegate {
            string key = selectedNote == null ? "" : selectedNote.Id;
            string original = selectedNote == null ? "" : selectedNote.Text;
            if (editor.Text == original) memoDrafts.Remove(key);
            else memoDrafts[key] = editor.Text;
        };
        Action<BrowserNote> selectNote = note => {
            keepDraft();
            selectedNote = note;
            string key = note == null ? "" : note.Id;
            string draft;
            editor.Text = memoDrafts.TryGetValue(key, out draft) ? draft : note == null ? "" : note.Text;
            heading.Text = note == null ? "新しいメモ" : "メモを編集";
            feedback.Text = "";
            resetRemoval();
        };

        list.SelectedIndexChanged += delegate {
            if (list.SelectedItems.Count > 0)
                selectNote((BrowserNote)list.SelectedItems[0].Tag);
        };
        add.Click += delegate {
            list.SelectedItems.Clear();
            selectNote(null);
            editor.Focus();
        };
        editor.TextChanged += delegate {
            if (pendingRemoval != null)
            {
                resetRemoval();
                feedback.Text = "";
            }
        };
        remove.Click += delegate {
            if (selectedNote == null) return;
            string id = selectedNote.Id;
            if (pendingRemoval != id)
            {
                pendingRemoval = id;
                remove.Text = "削除する";
                feedback.Text = "このメモを削除するには、もう一度押してください。";
                return;
            }
            string error = SaveBrowserData(saved => saved.Notes.RemoveAll(note => note.Id == id),
                "メモを削除しました。");
            if (error != null)
            {
                feedback.Text = error;
                resetRemoval();
                return;
            }

            if (list.SelectedItems.Count > 0) list.Items.Remove(list.SelectedItems[0]);
            updateCount();
            memoDrafts.Remove(id);
            selectedNote = null;
            string draft;
            editor.Text = memoDrafts.TryGetValue("", out draft) ? draft : "";
            heading.Text = "新しいメモ";
            resetRemoval();
            feedback.Text = "メモを削除しました。";
        };
        save.Click += delegate {
            string body = editor.Text;
            if (string.IsNullOrWhiteSpace(body))
            {
                feedback.Text = "メモを入力してください。";
                return;
            }

            bool isNew = selectedNote == null;
            string id = isNew ? Guid.NewGuid().ToString("N") : selectedNote.Id;
            var entry = new BrowserNote { Id = id, Text = body };
            string error = SaveBrowserData(saved => {
                int existing = saved.Notes.FindIndex(note => note.Id == id);
                if (existing < 0) saved.Notes.Add(entry);
                else saved.Notes[existing] = entry;
            }, "メモを保存しました。");
            if (error != null)
            {
                feedback.Text = error;
                return;
            }

            memoDrafts.Remove(isNew ? "" : id);
            selectedNote = entry;
            editor.Text = body;
            var updated = MemoListItem(entry);
            if (isNew)
            {
                list.Items.Add(updated);
                updateCount();
                updated.Selected = true;
                updated.EnsureVisible();
            }
            else if (list.SelectedItems.Count > 0)
            {
                var item = list.SelectedItems[0];
                item.Text = updated.Text;
                item.SubItems[1].Text = updated.SubItems[1].Text;
                item.Tag = entry;
            }
            heading.Text = "メモを編集";
            resetRemoval();
            feedback.Text = "保存しました。";
        };

        regular.Controls.AddRange(new Control[] { list, add, heading, editor, remove, save, feedback });
        window.FormClosing += delegate { keepDraft(); };
        AddTemporaryMemo(window, temporary, height, data.TemporaryNote, entry => {
            tabs.SelectedTab = regular;
            var item = MemoListItem(entry);
            list.Items.Add(item);
            updateCount();
            item.Selected = true;
            item.EnsureVisible();
            feedback.Text = "通常メモとして保存しました。";
        });
        ShowToolSidebar(window);
    }

    void AddTemporaryMemo(Form window, TabPage page, int height, string storedText, Action<BrowserNote> showSavedNote)
    {
        // WinForms multiline edit controls use CRLF, including for older notes loaded from XML.
        string lastSaved = (storedText ?? "").Replace("\r\n", "\n").Replace("\r", "\n")
            .Replace("\n", Environment.NewLine);
        var editor = new TextBox {
            Multiline = true, AcceptsReturn = true, ScrollBars = ScrollBars.Vertical,
            AccessibleName = "一時メモ本文", Font = memoFont, Text = temporaryMemoDraft ?? lastSaved
        };
        editor.SetBounds(14, 14, 542, height - 91);
        var count = new Label { Location = new Point(14, height - 66), Size = new Size(370, 25) };
        var clear = new NeutralButton { Text = "一時メモを消去" };
        clear.SetBounds(403, height - 69, 153, 29);
        var promote = new NeutralButton { Text = "通常メモとして保存" };
        promote.SetBounds(14, height - 34, 542, 32);
        Action fitTemporary = delegate {
            int right = page.ClientSize.Width - SidebarPixel(14);
            FitSidebarField(editor, right);
            FitSidebarField(promote, right);
            clear.Left = right - clear.Width;
            FitSidebarField(count, clear.Left - SidebarPixel(8));
        };
        page.ClientSizeChanged += delegate { fitTemporary(); };
        window.Shown += delegate { fitTemporary(); };
        var autosave = new Timer { Interval = 450 };

        Action updateControls = delegate {
            count.Text = editor.TextLength + "文字";
            clear.Enabled = editor.TextLength > 0;
            promote.Enabled = !string.IsNullOrWhiteSpace(editor.Text);
        };
        Action saveDraft = delegate {
            autosave.Stop();
            string body = editor.Text;
            if (lastSaved == body)
            {
                temporaryMemoDraft = null;
                return;
            }
            string error = SaveBrowserData(data => data.TemporaryNote = body, "一時メモを保存しました。");
            if (error != null) count.Text = error;
            else
            {
                lastSaved = body;
                temporaryMemoDraft = null;
            }
        };
        autosave.Tick += delegate { saveDraft(); };
        editor.TextChanged += delegate {
            temporaryMemoDraft = editor.Text;
            updateControls();
            autosave.Stop();
            autosave.Start();
        };
        clear.Click += delegate { editor.Clear(); saveDraft(); editor.Focus(); };
        promote.Click += delegate {
            string body = editor.Text;
            if (string.IsNullOrWhiteSpace(body)) return;
            var entry = new BrowserNote { Id = Guid.NewGuid().ToString("N"), Text = body };
            string error = SaveBrowserData(data => {
                data.TemporaryNote = body;
                data.Notes.Add(entry);
            }, "通常メモとして保存しました。");
            if (error != null)
            {
                count.Text = error;
                return;
            }
            autosave.Stop();
            lastSaved = body;
            temporaryMemoDraft = null;
            showSavedNote(entry);
        };
        page.Controls.AddRange(new Control[] { editor, count, clear, promote });
        updateControls();
        window.Shown += delegate { editor.Focus(); };
        window.FormClosing += delegate { saveDraft(); };
        window.Disposed += delegate { autosave.Dispose(); };
    }

    static void FitSidebarField(Control field, int right)
    {
        field.Width = Math.Max(1, right - field.Left);
    }

    static ListViewItem MemoListItem(BrowserNote note)
    {
        string[] lines = note.Text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        string title = lines.Length > 0 ? lines[0].Trim() : "";
        string excerpt = string.Join(" ", lines.Skip(lines.Length > 1 ? 1 : 0).Select(line => line.Trim()));
        var row = new ListViewItem(title.Length > 35 ? title.Substring(0, 34) + "…" : title) { Tag = note };
        row.SubItems.Add(excerpt.Length > 100 ? excerpt.Substring(0, 99) + "…" : excerpt);
        return row;
    }

    BrowserData ReadBrowserData()
    {
        try { return BrowserData.Load(); }
        catch (Exception error)
        {
            if (!IsStorageError(error)) throw;
            status.Text = "保存データを読み込めませんでした。";
            return new BrowserData();
        }
    }

    string SaveBrowserData(Action<BrowserData> edit, string message)
    {
        try { BrowserData.Update(edit); }
        catch (Exception error)
        {
            if (!IsStorageError(error)) throw;
            return status.Text = "保存できませんでした。もう一度お試しください。";
        }
        status.Text = message;
        return null;
    }

    static bool IsStorageError(Exception error)
    {
        return error is IOException || error is UnauthorizedAccessException || error is InvalidOperationException;
    }
}


