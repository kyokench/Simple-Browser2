using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

sealed partial class Browser
{
    sealed class BrowserTab
    {
        public Browser Owner;
        public Form Editor;
        public Control Surface { get { return (Control)Editor ?? View; } }
        public readonly WebView2 View = new WebView2 { Dock = DockStyle.Fill, Visible = false };
        public Uri RequestedLocalPage;
        public Uri PreviewFile;
        public bool PreviewNavigationPending;
        public string DesktopAgent;
        public string ZoomOrigin;
        public double FixedZoom;
        public bool Ready;
        public bool FindRequested;
        public int CredentialVersion;
        public string CredentialToken;
        public Image Favicon;
        public DocumentKind Kind;
        public string IconSource;
        public int FaviconVersion;
        public bool FaviconReset;
        public BrowserTabGroup Group;
        public string GroupPage;
        public string Title = "新しいタブ";
        public string Status = "起動中…";

        public override string ToString() { return Title; }
    }

    sealed class TabListBox : ListBox
    {
        public Func<Point, bool> HandleLeftPress;

        public TabListBox()
        {
            // The close button and title clipping both depend on the full row width.
            SetStyle(ControlStyles.ResizeRedraw, true);
        }

        protected override void WndProc(ref Message message)
        {
            const int LeftButtonDown = 0x0201;
            if ((message.Msg == LeftButtonDown || message.Msg == 0x0203) && HandleLeftPress != null)
            {
                long position = message.LParam.ToInt64();
                var point = new Point(unchecked((short)position), unchecked((short)(position >> 16)));
                if (HandleLeftPress(point)) return;
            }
            base.WndProc(ref message);
        }
    }

    static readonly Color TabBackground = Color.FromArgb(239, 242, 246);
    static readonly Color TabInk = Color.FromArgb(39, 54, 73);
    static readonly Color[] TabGroupColors = { Color.SteelBlue, Color.MediumSeaGreen, Color.MediumPurple, Color.Peru };
    readonly List<BrowserTab> openTabs = new List<BrowserTab>();
    readonly Panel pageHost = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
    const int CompactTabWidth = 48;
    const int ExpandedTabMinimum = 125;
    const int DefaultTabWidth = 210;
    const int DefaultTabRowHeight = 36;
    readonly Font tabTitleFont = new Font("Meiryo UI", 10.00f);
    float tabScale = 1f;
    int expandedTabWidth = DefaultTabWidth;
    bool compactTabSidebar;
    bool hideSingleTab;
    readonly ColumnStyle compactColumn = new ColumnStyle(SizeType.Absolute, 0);
    readonly ColumnStyle compactHeaderColumn = new ColumnStyle(SizeType.Absolute, CompactTabWidth);
    readonly Panel compactHost = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
    TableLayoutPanel tabSidebar;
    readonly Button sidebarButton = MakeButton("‹", "タブバーの表示切り替え");
    readonly Label tabHeading = new Label {
        Text = "タブ", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
        Padding = new Padding(9, 0, 0, 0), ForeColor = TabInk
    };
    readonly Button newTabButton = MakeButton("＋  新しいタブ", "新しいタブを開く");
    readonly SplitContainer tabLayout = new SplitContainer {
        Size = new Size(1100, 640), Dock = DockStyle.Fill, FixedPanel = FixedPanel.Panel1,
        SplitterWidth = 6, Panel1MinSize = ExpandedTabMinimum, Panel2MinSize = 260, SplitterDistance = DefaultTabWidth,
        BackColor = TabBackground
    };
    readonly TabListBox tabList = new TabListBox {
        AccessibleName = "タブ一覧", Dock = DockStyle.Fill, BorderStyle = BorderStyle.None,
        DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = DefaultTabRowHeight, IntegralHeight = false,
        Margin = new Padding(7, 0, 7, 0), BackColor = TabBackground
    };
    BrowserTab activeTab;
    BrowserTab draggedTab;
    Point tabPress;
    int tabDropSlot = -1;
    BrowserTabGroup tabDropGroup;
    bool movingTabs;
    BrowserTab rangeAnchor;
    readonly HashSet<BrowserTab> selectedTabRange = new HashSet<BrowserTab>();
    ContextMenuStrip tabGroupMenu;

    void ApplyTabDpi()
    {
        tabScale = CurrentAutoScaleDimensions.Width / 96f;
        tabList.ItemHeight = TabPixel(DefaultTabRowHeight);
        int available = tabLayout.ClientSize.Width - tabLayout.Panel2MinSize - tabLayout.SplitterWidth;
        expandedTabWidth = Math.Max(tabLayout.Panel1MinSize, Math.Min(TabPixel(DefaultTabWidth), available));
        tabLayout.SplitterDistance = expandedTabWidth;
    }

    int TabPixel(int logical) { return (int)Math.Round(logical * tabScale); }

    void ToggleTabSidebar()
    {
        compactTabSidebar = !compactTabSidebar;
        tabLayout.Panel1MinSize = compactTabSidebar ? 0 : ExpandedTabMinimum;
        if (compactTabSidebar)
        {
            expandedTabWidth = tabLayout.SplitterDistance;
            tabLayout.Panel1Collapsed = true;
            compactColumn.Width = compactHeaderColumn.Width;
            compactHost.Controls.Add(tabSidebar);
        }
        else
        {
            tabLayout.Panel1.Controls.Add(tabSidebar);
            compactColumn.Width = 0;
            tabLayout.Panel1Collapsed = false;
            int available = tabLayout.ClientSize.Width - tabLayout.Panel2MinSize - tabLayout.SplitterWidth;
            tabLayout.SplitterDistance = Math.Max(tabLayout.Panel1MinSize, Math.Min(expandedTabWidth, available));
        }
        tabHeading.Visible = !compactTabSidebar;
        sidebarButton.Text = compactTabSidebar ? "›" : "‹";
        newTabButton.Text = compactTabSidebar ? "＋" : "＋  新しいタブ";
        newTabButton.Padding = compactTabSidebar ? Padding.Empty : new Padding(7, 0, 0, 0);
        newTabButton.TextAlign = compactTabSidebar ? ContentAlignment.MiddleCenter : ContentAlignment.MiddleLeft;
        tabList.Invalidate();
    }

    Control CreateTabLayout()
    {
        Disposed += delegate { tabTitleFont.Dispose(); };
        var side = new TableLayoutPanel {
            Dock = DockStyle.Fill, Margin = Padding.Empty, BackColor = TabBackground,
            ColumnCount = 1, RowCount = 4
        };
        tabSidebar = side;
        side.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        const int headerHeight = 40;
        const int addHeight = 42;
        side.RowStyles.Add(new RowStyle(SizeType.Absolute, headerHeight));
        var tabRows = new RowStyle(SizeType.Absolute, 0);
        side.RowStyles.Add(tabRows);
        side.RowStyles.Add(new RowStyle(SizeType.Absolute, addHeight));
        side.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var header = new TableLayoutPanel {
            Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty
        };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(compactHeaderColumn);
        sidebarButton.FlatStyle = FlatStyle.Flat;
        sidebarButton.FlatAppearance.BorderSize = 0;
        sidebarButton.Margin = new Padding(7, 4, 7, 4);
        sidebarButton.ForeColor = TabInk;
        header.Controls.Add(tabHeading, 0, 0);
        header.Controls.Add(sidebarButton, 1, 0);
        var add = newTabButton;
        add.FlatStyle = FlatStyle.Flat;
        add.FlatAppearance.BorderSize = 0;
        add.TextAlign = ContentAlignment.MiddleLeft;
        add.Padding = new Padding(7, 0, 0, 0);
        add.Margin = new Padding(7, 4, 7, 4);
        add.ForeColor = TabInk;
        add.Click += delegate { AddTab("", appendAtEnd: true); };
        side.Controls.Add(header, 0, 0);
        side.Controls.Add(tabList, 0, 1);
        side.Controls.Add(add, 0, 2);
        Action resizeRows = delegate {
            int available = Math.Max(0, side.ClientSize.Height -
                (int)(side.RowStyles[0].Height + side.RowStyles[2].Height));
            int height = Math.Min(available, tabList.Items.Count * tabList.ItemHeight);
            if (height != tabRows.Height) tabRows.Height = height;
        };
        side.SizeChanged += delegate { resizeRows(); };
        tabListRowsChanged = resizeRows;

        tabList.SelectedIndexChanged += delegate {
            var tab = tabList.SelectedItem as BrowserTab;
            if (tab != null && !movingTabs) ActivateTab(tab);
        };
        tabList.DrawItem += DrawTab;
        tabList.HandleLeftPress = point => {
            int index = tabList.IndexFromPoint(point);
            if (index < 0) return false;
            var group = tabList.Items[index] as BrowserTabGroup;
            if (group != null)
            {
                ToggleTabGroup(group);
                return true;
            }
            if (!compactTabSidebar && TabCloseBounds(tabList.GetItemRectangle(index)).Contains(point))
            {
                CloseTab((BrowserTab)tabList.Items[index]);
                return true;
            }
            if ((ModifierKeys & Keys.Shift) != 0)
            {
                SelectTabRange(index);
                return true;
            }
            rangeAnchor = (BrowserTab)tabList.Items[index];
            selectedTabRange.Clear();
            // Select on press, before native list tracking can lose the mouse-up.
            if (tabList.SelectedIndex != index) tabList.SelectedIndex = index;
            else ActivateTab(rangeAnchor);
            tabList.Invalidate();
            return false;
        };
        tabList.MouseUp += (sender, args) => {
            if (args.Button == MouseButtons.Right) ShowTabGroupMenu(args.Location);
        };
        tabList.KeyDown += (sender, args) => {
            var group = tabList.SelectedItem as BrowserTabGroup;
            if (group == null || (args.KeyCode != Keys.Enter && args.KeyCode != Keys.Space)) return;
            args.SuppressKeyPress = true;
            ToggleTabGroup(group);
        };
        Disposed += delegate { if (tabGroupMenu != null) tabGroupMenu.Dispose(); };
        tabList.MouseMove += delegate(object sender, MouseEventArgs args) {
            int index = tabList.IndexFromPoint(args.Location);
            bool interactive = index >= 0 && (tabList.Items[index] is BrowserTabGroup ||
                (!compactTabSidebar && TabCloseBounds(tabList.GetItemRectangle(index)).Contains(args.Location)));
            tabList.Cursor = interactive ? Cursors.Hand : Cursors.Default;
        };
        EnableTabReordering();

        tabLayout.Panel1.Controls.Add(side);
        tabLayout.Panel2.Controls.Add(pageHost);
        tabLayout.Margin = Padding.Empty;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        if (popupWindow) layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(compactColumn);
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.Controls.Add(compactHost, 0, 0);
        layout.Controls.Add(tabLayout, 1, 0);
        return layout;
    }

    void EnableTabReordering()
    {
        var scroll = new Timer { Interval = 145 };
        Disposed += delegate { scroll.Dispose(); };
        tabList.AllowDrop = true;
        tabList.MouseDown += (sender, args) => {
            int index = tabList.IndexFromPoint(args.Location);
            draggedTab = args.Button == MouseButtons.Left && index >= 0 && tabList.Items.Count > 1
                ? tabList.Items[index] as BrowserTab : null;
            tabPress = args.Location;
        };
        tabList.MouseUp += delegate { draggedTab = null; };
        tabList.MouseMove += (sender, args) => {
            if (draggedTab == null || args.Button != MouseButtons.Left) return;
            Size threshold = SystemInformation.DragSize;
            var origin = new Rectangle(tabPress.X - threshold.Width / 2,
                tabPress.Y - threshold.Height / 2, threshold.Width, threshold.Height);
            if (origin.Contains(args.Location)) return;
            var moving = draggedTab;
            Point? release = null;
            QueryContinueDragEventHandler checkRelease = (source, drag) => {
                if (drag.EscapePressed || (drag.KeyState & 0x12) != 0)
                {
                    drag.Action = DragAction.Cancel;
                    return;
                }
                if ((drag.KeyState & 1) == 0 && !Bounds.Contains(Cursor.Position))
                {
                    release = Cursor.Position;
                    drag.Action = DragAction.Cancel;
                }
            };
            tabList.QueryContinueDrag += checkRelease;
            try { tabList.DoDragDrop(moving, DragDropEffects.Move); }
            finally
            {
                tabList.QueryContinueDrag -= checkRelease;
                draggedTab = null;
                scroll.Stop();
                ShowTabDropTarget(-1);
            }
            if (release.HasValue && !IsDisposed) DetachTab(moving, release.Value);
        };
        DragEventHandler updateDropTarget = (sender, args) => {
            if (draggedTab == null || !args.Data.GetDataPresent(typeof(BrowserTab))) return;
            args.Effect = DragDropEffects.Move;
            Point point = tabList.PointToClient(new Point(args.X, args.Y));
            UpdateTabDropTarget(point);
            scroll.Start();
        };
        tabList.DragEnter += updateDropTarget;
        tabList.DragOver += updateDropTarget;
        tabList.DragLeave += delegate {
            scroll.Stop();
            ShowTabDropTarget(-1);
        };
        tabList.DragDrop += (sender, args) => {
            if (draggedTab == null || !args.Data.GetDataPresent(typeof(BrowserTab))) return;
            Point point = tabList.PointToClient(new Point(args.X, args.Y));
            var group = TabGroupAt(point);
            if (group == null) MoveTab(draggedTab, TabInsertionSlot(point));
            else if (draggedTab.Group != group)
            {
                openTabs.Remove(draggedTab);
                int last = openTabs.FindLastIndex(tab => tab.Group == group);
                openTabs.Insert(last + 1, draggedTab);
                SetTabGroup(new[] { draggedTab }, group);
            }
            args.Effect = DragDropEffects.Move;
        };
        scroll.Tick += delegate {
            Point point = tabList.PointToClient(Cursor.Position);
            if (!tabList.ClientRectangle.Contains(point)) return;
            if (point.Y < 12 && tabList.TopIndex > 0) tabList.TopIndex--;
            else if (point.Y >= tabList.ClientSize.Height - 12 &&
                tabList.GetItemRectangle(tabList.Items.Count - 1).Bottom > tabList.ClientSize.Height)
                tabList.TopIndex++;
            UpdateTabDropTarget(point);
        };
    }

    int TabInsertionSlot(Point point)
    {
        int index = tabList.IndexFromPoint(point);
        if (index < 0) return point.Y <= 0 ? tabList.TopIndex : tabList.Items.Count;
        Rectangle row = tabList.GetItemRectangle(index);
        return point.Y < row.Top + row.Height / 2 ? index : index + 1;
    }

    BrowserTabGroup TabGroupAt(Point point)
    {
        int index = tabList.IndexFromPoint(point);
        return index < 0 ? null : tabList.Items[index] as BrowserTabGroup;
    }

    void UpdateTabDropTarget(Point point)
    {
        var group = TabGroupAt(point);
        ShowTabDropTarget(group == null ? TabInsertionSlot(point) : -1,
            group == draggedTab.Group ? null : group);
    }

    void ShowTabDropTarget(int slot, BrowserTabGroup group = null)
    {
        if (tabDropSlot == slot && tabDropGroup == group) return;
        tabDropSlot = slot;
        tabDropGroup = group;
        tabList.Invalidate();
    }

    void MoveTab(BrowserTab tab, int slot)
    {
        int from = openTabs.IndexOf(tab);
        if (from < 0) return;
        BrowserTab before = null;
        if (slot < tabList.Items.Count)
        {
            object row = tabList.Items[slot];
            before = row as BrowserTab ?? openTabs.FirstOrDefault(item => item.Group == row);
        }
        if (tab == before) return;
        int to = before == null ? openTabs.Count : openTabs.IndexOf(before);
        if (to > from) to--;
        if (to == from) return;
        openTabs.RemoveAt(from);
        openTabs.Insert(to, tab);
        RebuildTabList();
        if (tab.Group != null) SaveTabGroups(new[] { tab.Group });
    }

    void RebuildTabList()
    {
        if (hideSingleTab && !compactTabSidebar) tabLayout.Panel1Collapsed = openTabs.Count <= 1;
        int top = tabList.TopIndex;
        var renderedGroups = new HashSet<BrowserTabGroup>();
        movingTabs = true;
        tabList.BeginUpdate();
        try
        {
            tabList.Items.Clear();
            foreach (var tab in openTabs)
            {
                var group = tab.Group;
                if (group == null) tabList.Items.Add(tab);
                else if (renderedGroups.Add(group))
                {
                    tabList.Items.Add(group);
                    if (!group.IsCollapsed)
                        tabList.Items.AddRange(openTabs.Where(item => item.Group == group).ToArray());
                }
            }
            if (activeTab != null)
                tabList.SelectedItem = activeTab.Group != null && activeTab.Group.IsCollapsed
                    ? (object)activeTab.Group : activeTab;
            if (tabList.Items.Count > 0) tabList.TopIndex = Math.Max(0, Math.Min(top, tabList.Items.Count - 1));
        }
        finally
        {
            movingTabs = false;
            tabList.EndUpdate();
        }
        tabListRowsChanged();
    }

    void ToggleTabGroup(BrowserTabGroup group)
    {
        group.IsCollapsed = !group.IsCollapsed;
        selectedTabRange.Clear();
        RebuildTabList();
        SaveTabGroups(new[] { group });
    }

    void DrawTab(object sender, DrawItemEventArgs args)
    {
        if (args.Index < 0) return;
        bool selected = (args.State & DrawItemState.Selected) != 0;
        var bounds = args.Bounds;
        bounds.Height -= TabPixel(3);
        using (var background = new SolidBrush(TabBackground)) args.Graphics.FillRectangle(background, args.Bounds);
        var groupHeader = tabList.Items[args.Index] as BrowserTabGroup;
        if (groupHeader != null)
        {
            DrawGroupHeader(args, groupHeader, bounds);
            DrawTabDropMarker(args);
            return;
        }
        var tab = (BrowserTab)tabList.Items[args.Index];
        if (selectedTabRange.Contains(tab))
            using (var range = new SolidBrush(Color.FromArgb(208, 225, 244)))
                args.Graphics.FillRectangle(range, args.Bounds);
        args.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        if (selected)
        {
            using (var path = new GraphicsPath())
            using (var outline = new Pen(Color.FromArgb(190, 208, 228)))
            {
                int radius = TabPixel(12);
                path.AddArc(bounds.Left + 1, bounds.Top + 1, radius, radius, 180, 90);
                path.AddArc(bounds.Right - radius - 1, bounds.Top + 1, radius, radius, 270, 90);
                path.AddArc(bounds.Right - radius - 1, bounds.Bottom - radius - 1, radius, radius, 0, 90);
                path.AddArc(bounds.Left + 1, bounds.Bottom - radius - 1, radius, radius, 90, 90);
                path.CloseFigure();
                args.Graphics.FillPath(Brushes.White, path);
                args.Graphics.DrawPath(outline, path);
            }
        }
        int iconSize = TabPixel(16);
        int iconX = compactTabSidebar ? bounds.Left + (bounds.Width - iconSize) / 2 : bounds.Left + TabPixel(9);
        int iconY = bounds.Top + (bounds.Height - iconSize) / 2;
        Image icon = tab.Kind == DocumentKind.Page ? tab.Favicon : DocumentIcon(tab.Kind);
        if (icon != null)
            args.Graphics.DrawImage(icon, new Rectangle(iconX, iconY, iconSize, iconSize));
        using (var pen = new Pen(selected ? Color.FromArgb(38, 100, 176) : TabInk, 1.3f * tabScale))
        {
            if (icon == null)
            {
                using (var globe = new Pen(TabInk, Math.Max(1f, tabScale)))
                {
                    float radius = iconSize * .43f, cx = iconX + iconSize / 2f, cy = iconY + iconSize / 2f;
                    args.Graphics.DrawEllipse(globe, cx-radius, cy-radius, radius*2, radius*2);
                    args.Graphics.DrawEllipse(globe, cx-radius*.43f, cy-radius, radius*.86f, radius*2);
                    foreach (int direction in new[] { -1, 1 })
                    {
                        float y = cy + direction * radius * .33f;
                        args.Graphics.DrawLine(globe, cx-radius*.94f, y, cx+radius*.94f, y);
                    }
                }
            }
            if (!compactTabSidebar)
            {
                var close = TabCloseBounds(args.Bounds);
                int x = close.Left + close.Width / 2;
                int y = close.Top + close.Height / 2;
                int arm = TabPixel(4);
                args.Graphics.DrawLine(pen, x - arm, y - arm, x + arm, y + arm);
                args.Graphics.DrawLine(pen, x + arm, y - arm, x - arm, y + arm);
            }
        }
        if (!compactTabSidebar)
        {
            bounds.X += TabPixel(32);
            bounds.Width -= TabPixel(60);
            TextRenderer.DrawText(args.Graphics, tab.Title, tabTitleFont, bounds, TabInk,
                TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        }
        if (tab.Group != null)
        {
            using (var marker = new SolidBrush(TabGroupColor(tab.Group)))
                args.Graphics.FillRectangle(marker, args.Bounds.Left + 2, args.Bounds.Top + 5, TabPixel(3), args.Bounds.Height - 12);
        }
        args.DrawFocusRectangle();
        DrawTabDropMarker(args);
    }

    static Color TabGroupColor(BrowserTabGroup group)
    {
        return TabGroupColors[group.Id[0] % TabGroupColors.Length];
    }

    void DrawGroupHeader(DrawItemEventArgs args, BrowserTabGroup group, Rectangle row)
    {
        Color color = TabGroupColor(group);
        var badge = Rectangle.Inflate(row, -TabPixel(3), -1);
        using (var fill = new SolidBrush(Color.FromArgb(tabDropGroup == group ? 115 : 42, color)))
            args.Graphics.FillRectangle(fill, badge);
        string arrow = group.IsCollapsed ? "▸" : "▾";
        if (compactTabSidebar)
        {
            TextRenderer.DrawText(args.Graphics, arrow, tabTitleFont, row, TabInk,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
        else
        {
            row.X += TabPixel(9);
            row.Width -= TabPixel(16);
            string label = arrow + "  " + group.Name + "  (" + openTabs.Count(tab => tab.Group == group) + ")";
            TextRenderer.DrawText(args.Graphics, label, tabTitleFont, row, TabInk,
                TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
        }
        args.DrawFocusRectangle();
    }

    void DrawTabDropMarker(DrawItemEventArgs args)
    {
        if (tabDropSlot == args.Index || (tabDropSlot == tabList.Items.Count && args.Index == tabDropSlot - 1))
        {
            int y = tabDropSlot == args.Index ? args.Bounds.Top + 1 : args.Bounds.Bottom - 2;
            using (var marker = new Pen(Color.FromArgb(38, 100, 176), 2))
                args.Graphics.DrawLine(marker, args.Bounds.Left + 3, y, args.Bounds.Right - 4, y);
        }
    }

    async void AddTab(string initialPage, BrowserTabGroup group = null, bool activate = true, bool appendAtEnd = false)
    {
        await InitializeTab(CreateTab(initialPage, group, activate, appendAtEnd), initialPage);
    }

    BrowserTab CreateTab(string initialPage, BrowserTabGroup group, bool activate, bool appendAtEnd = false)
    {
        var anchor = appendAtEnd ? null : activeTab;
        if (anchor != null && group == null && anchor.Group != null && !anchor.Group.IsCollapsed)
            group = anchor.Group;
        var tab = new BrowserTab { Owner = this, Group = group, GroupPage = initialPage ?? "" };
        tab.View.Disposed += delegate { if (tab.Favicon != null) tab.Favicon.Dispose(); };
        pageHost.Controls.Add(tab.View);
        int index = anchor == null ? -1 : openTabs.IndexOf(anchor);
        if (index < 0) openTabs.Add(tab);
        else openTabs.Insert(index + 1, tab);
        RebuildTabList();
        if (activate)
        {
            tabList.SelectedItem = tab;
        }
        if (!appendAtEnd && tab.Group != null && tab.GroupPage.Length > 0) SaveTabGroups(new[] { tab.Group });
        return tab;
    }

    void ActivateTab(BrowserTab tab)
    {
        if (tab.View.IsDisposed || !openTabs.Contains(tab)) return;
        CloseCredentialChoice();
        if (activeTab != null && activeTab != tab) activeTab.Surface.Hide();
        activeTab = tab;
        tab.Surface.BringToFront();
        tab.Surface.Show();
        if (tab.Editor != null) tab.Editor.Focus();
        if (tab.Ready && IsHandleCreated) BeginInvoke((Action)delegate {
            if (activeTab != tab || tab.View.IsDisposed || IsDisposed) return;
            tab.View.BringToFront();
            tab.View.Invalidate();
            if (tabList.ContainsFocus || pageHost.ContainsFocus || ActiveControl == null) tab.View.Focus();
        });
        address.Text = TabAddress(tab);
        status.Text = tab.Status;
        UpdateTabTitle(tab);
        UpdateButtons();
        if (refreshFavoritePage != null) refreshFavoritePage();
    }

    void CloseActiveTab()
    {
        if (activeTab != null) CloseTab(activeTab);
    }

    readonly List<string> closedTabs = new List<string>();

    void ReopenTab()
    {
        if (closedTabs.Count == 0) return;
        string url = closedTabs[0];
        closedTabs.RemoveAt(0);
        AddTab(url);
    }

    void CloseTab(BrowserTab closing)
    {
        if (closing.Editor != null) { closing.Editor.Close(); return; }
        if (popupWindow && openTabs.Count == 1) { Close(); return; }
        string url = closing.Ready ? TabAddress(closing) : closing.GroupPage;
        if (IsPageUrl(url))
        {
            closedTabs.Insert(0, url);
            if (closedTabs.Count > 30) closedTabs.RemoveAt(30);
        }
        RemoveTab(closing, true);
    }

    void DetachTab(BrowserTab tab, Point drop)
    {
        if (IsDisposed || openTabs.Count < 2 || !openTabs.Contains(tab) || tab.View.IsDisposed) return;
        if (!tab.Ready)
        {
            SetTabStatus(tab, "タブの起動が完了してから、もう一度ドラッグしてください。");
            return;
        }
        var area = Screen.FromPoint(drop).WorkingArea;
        var host = new Browser("", true) { StartPosition = FormStartPosition.Manual };
        host.environmentTask = environmentTask;
        host.Size = new Size(Math.Min(Width, area.Width * 4 / 5), Math.Min(Height, area.Height * 4 / 5));
        host.Location = new Point(Math.Max(area.Left, Math.Min(drop.X - host.Width / 3, area.Right - host.Width)),
            Math.Max(area.Top, Math.Min(drop.Y - 20, area.Bottom - host.Height)));
        CloseCredentialChoice();
        host.Show();
        tab.View.Hide();
        tab.Owner = host;
        try { host.pageHost.Controls.Add(tab.View); }
        catch (Exception error)
        {
            tab.Owner = this;
            pageHost.Controls.Add(tab.View);
            if (tab == activeTab) ActivateTab(tab);
            host.Close();
            MessageBox.Show(this, error.Message, "タブを移動できませんでした");
            return;
        }
        RemoveTab(tab, false);
        tab.Group = null;
        host.openTabs.Add(tab);
        host.RebuildTabList();
        host.tabList.SelectedItem = tab;
        host.Activate();
        tab.View.Focus();
    }

    void RemoveTab(BrowserTab closing, bool disposeView)
    {
        int index = tabList.Items.IndexOf(closing);
        bool wasActive = activeTab == closing;
        if (wasActive) activeTab = null;
        openTabs.Remove(closing);
        selectedTabRange.Remove(closing);
        if (rangeAnchor == closing) rangeAnchor = null;
        if (disposeView) closing.View.Dispose();
        RebuildTabList();
        if (wasActive)
        {
            var visible = tabList.Items.Cast<object>().ToArray();
            int start = Math.Max(0, Math.Min(index, visible.Length));
            var next = visible.Skip(start).OfType<BrowserTab>().FirstOrDefault() ??
                visible.Take(start).OfType<BrowserTab>().LastOrDefault();
            if (next == null) AddTab("");
            else tabList.SelectedItem = next;
        }
        if (closing.Group != null) SaveTabGroups(new[] { closing.Group });
    }

    void SelectTabRange(int endpoint)
    {
        int start = tabList.Items.IndexOf(rangeAnchor ?? activeTab ?? (BrowserTab)tabList.Items[endpoint]);
        if (start < 0) start = endpoint;
        rangeAnchor = (BrowserTab)tabList.Items[start];
        selectedTabRange.Clear();
        for (int i = Math.Min(start, endpoint); i <= Math.Max(start, endpoint); i++)
        {
            var tab = tabList.Items[i] as BrowserTab;
            if (tab != null) selectedTabRange.Add(tab);
        }
        tabList.Invalidate();
    }

    void ShowTabGroupMenu(Point point)
    {
        int index = tabList.IndexFromPoint(point);
        if (index < 0) return;
        if (tabGroupMenu != null) tabGroupMenu.Dispose();
        tabGroupMenu = new ContextMenuStrip { Font = Font, ShowImageMargin = false };
        var header = tabList.Items[index] as BrowserTabGroup;
        if (header != null)
        {
            tabGroupMenu.Items.Add("グループ名を変更…", null, delegate { ShowRenameTabGroup(header); });
            tabGroupMenu.Show(tabList, point);
            return;
        }
        var tab = (BrowserTab)tabList.Items[index];
        if (compactTabSidebar)
        {
            tabGroupMenu.Items.Add("タブを閉じる", null, delegate { CloseTab(tab); });
            tabGroupMenu.Items.Add(new ToolStripSeparator());
        }
        var detach = tabGroupMenu.Items.Add("別のウィンドウに移動", null, delegate {
            DetachTab(tab, tabList.PointToScreen(point));
        });
        detach.Enabled = tab.Ready && openTabs.Count > 1;
        tabGroupMenu.Items.Add(new ToolStripSeparator());
        var targets = selectedTabRange.Contains(tab) ? selectedTabRange.ToArray() : new[] { tab };
        tabGroupMenu.Items.Add("新しいグループに追加", null, delegate {
            var known = ReadBrowserData().TabGroups;
            int number = 1;
            while (known.Any(group => group.Name == "グループ " + number)) number++;
            SetTabGroup(targets, new BrowserTabGroup { Id = Guid.NewGuid().ToString("N"), Name = "グループ " + number });
        });
        if (targets.Any(item => item.Group != null))
            tabGroupMenu.Items.Add("グループから外す", null, delegate { SetTabGroup(targets, null); });
        tabGroupMenu.Show(tabList, point);
    }

    void ShowRenameTabGroup(BrowserTabGroup group)
    {
        var window = ToolWindow(tabList, "グループ名を変更", new Size(365, 110));
        var input = new TextBox { Text = group.Name, AccessibleName = "グループ名", MaxLength = 120 };
        input.SetBounds(12, 15, 247, 28);
        var save = new NeutralButton { Text = "保存" };
        save.SetBounds(269, 12, 84, 36);
        var feedback = new Label { Location = new Point(12, 56), Size = new Size(341, 44) };
        save.Click += delegate {
            string name = input.Text.Trim();
            if (name.Length == 0)
            {
                feedback.Text = "グループ名を入力してください。";
                return;
            }
            string previous = group.Name;
            group.Name = name;
            string error = SaveTabGroups(new[] { group });
            if (error != null)
            {
                group.Name = previous;
                feedback.Text = error;
                return;
            }
            RebuildTabList();
            window.Close();
        };
        window.Controls.AddRange(new Control[] { input, save, feedback });
        window.AcceptButton = save;
        window.Shown += delegate { input.Focus(); input.SelectAll(); };
        ShowPopup(window);
    }

    void SetTabGroup(BrowserTab[] targets, BrowserTabGroup group)
    {
        var changed = targets.Select(tab => tab.Group).Concat(new[] { group }).Where(item => item != null).Distinct().ToArray();
        foreach (var tab in targets) tab.Group = group;
        selectedTabRange.Clear();
        RebuildTabList();
        SaveTabGroups(changed);
    }

    string SaveTabGroups(IEnumerable<BrowserTabGroup> groups)
    {
        var snapshots = groups.Select(group => new BrowserTabGroup {
            Id = group.Id, Name = group.Name, IsCollapsed = group.IsCollapsed,
            Pages = openTabs.Where(tab => tab.Group == group && tab.Editor == null).Select(tab => tab.GroupPage).ToList()
        }).ToArray();
        return SaveBrowserData(data => {
            foreach (var snapshot in snapshots)
            {
                int index = data.TabGroups.FindIndex(group => group.Id == snapshot.Id);
                if (snapshot.Pages.Count == 0)
                {
                    if (index >= 0) data.TabGroups.RemoveAt(index);
                }
                else if (index >= 0) data.TabGroups[index] = snapshot;
                else data.TabGroups.Add(snapshot);
            }
        }, status.Text);
    }

    void RestoreTabGroups(string initialAddress)
    {
        var data = ReadBrowserData();
        string homeAddress = string.IsNullOrWhiteSpace(initialAddress) ? data.HomePage : initialAddress;
        var groups = data.TabGroups.Where(group => !string.IsNullOrEmpty(group.Id) && group.Pages != null).ToArray();
        foreach (var group in groups)
            foreach (string page in group.Pages)
                AddTab(page, group, false, true);
        var first = tabList.Items.OfType<BrowserTab>().FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(homeAddress) || first == null) AddTab(homeAddress);
        else tabList.SelectedItem = first;
    }

    Action tabListRowsChanged;

    Rectangle TabCloseBounds(Rectangle row)
    {
        return new Rectangle(row.Right - TabPixel(27), row.Top + TabPixel(3), TabPixel(25), row.Height - TabPixel(8));
    }

    static string TabAddress(BrowserTab tab)
    {
        if (tab.PreviewFile != null) return tab.PreviewFile.AbsoluteUri;
        string source = tab.View.CoreWebView2 == null ? null : tab.View.CoreWebView2.Source;
        return source == null || source == "about:blank" ? "" : source;
    }

    void UpdateTabTitle(BrowserTab tab)
    {
        string source = TabAddress(tab);
        if (source != tab.IconSource)
        {
            tab.IconSource = source;
            tab.Kind = FileKind(source);
        }
        string title = tab.View.CoreWebView2 == null ? null : tab.View.CoreWebView2.DocumentTitle;
        tab.Title = tab.Editor != null ? tab.Editor.Text :
            tab.PreviewFile != null ? Path.GetFileName(tab.PreviewFile.LocalPath) :
            source.Length == 0 ? "新しいタブ" : string.IsNullOrWhiteSpace(title) ? source : title;
        tabList.Invalidate();
        if (activeTab == tab) Text = source.Length == 0 && tab.Editor == null ? AppName : tab.Title + " · " + AppName;
    }

    static bool CanResetFavicon(BrowserTab tab)
    {
        return tab != null && tab.Kind == DocumentKind.Page && tab.Favicon != null;
    }

    void ResetFavicons(bool all)
    {
        foreach (var tab in openTabs)
        {
            if ((!all && tab != activeTab) || tab.Kind != DocumentKind.Page) continue;
            tab.FaviconReset = true;
            ClearTabFavicon(tab);
        }
        tabList.Invalidate();
    }

    static void ClearTabFavicon(BrowserTab tab)
    {
        // Discard pending icon requests too, so a late response cannot undo a reset.
        tab.FaviconVersion++;
        if (tab.Favicon != null) tab.Favicon.Dispose();
        tab.Favicon = null;
    }

    async void UpdateTabFavicon(BrowserTab tab)
    {
        if (tab.FaviconReset || tab.View.IsDisposed) return;
        ClearTabFavicon(tab);
        int version = tab.FaviconVersion;
        tabList.Invalidate();
        try
        {
            var core = tab.View.CoreWebView2;
            if (core == null || string.IsNullOrEmpty(core.FaviconUri)) return;
            // WebView2 can retain an old icon after a local page removes its link.
            Uri page;
            if (Uri.TryCreate(core.Source, UriKind.Absolute, out page) && page.IsFile)
            {
                string declared;
                try
                {
                    declared = await core.ExecuteScriptAsync(
                        "!!document.querySelector('link[rel~=\"icon\" i][href]')");
                }
                catch (InvalidOperationException) { return; }
                if (declared != "true" || tab.View.IsDisposed || version != tab.FaviconVersion) return;
            }
            using (var stream = await core.GetFaviconAsync(CoreWebView2FaviconImageFormat.Png))
            using (var imageBytes = new MemoryStream())
            {
                if (tab.View.IsDisposed || version != tab.FaviconVersion || stream == null) return;
                stream.CopyTo(imageBytes);
                if (imageBytes.Length == 0) return;
                imageBytes.Position = 0;
                using (var image = Image.FromStream(imageBytes))
                    tab.Favicon = new Bitmap(image, TabPixel(16), TabPixel(16));
                tabList.Invalidate();
            }
        }
        catch (COMException) { }
        catch (ArgumentException) { }
        catch (NotImplementedException) { }
        catch (NotSupportedException) { }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
    }

    void SetTabStatus(BrowserTab tab, string message)
    {
        tab.Status = message;
        if (activeTab == tab) status.Text = message;
    }
}
