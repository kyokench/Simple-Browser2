using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;

sealed partial class Browser
{
    readonly ToolStripMenuItem zoomMenuButton = new ToolStripMenuItem();

    void UpdateZoomDisplay()
    {
        if (zoomMenuButton == null || zoomMenuButton.IsDisposed) return;
        string percent = ready ? Math.Round(view.ZoomFactor * 100) + "%" : "—";
        bool locked = ready && activeTab.FixedZoom > 0;
        zoomMenuButton.Text = percent + (locked ? "　倍率の固定を解除" : "　このサイトの倍率を固定");
        zoomMenuButton.Enabled = ready && activeTab.ZoomOrigin != null;
    }
    static void ApplyFixedZoom(BrowserTab tab)
    {
        if (tab.FixedZoom > 0 && Math.Abs(tab.View.ZoomFactor - tab.FixedZoom) > 0.0001)
            tab.View.ZoomFactor = tab.FixedZoom;
    }

    static string FindSiteFolder(string folder)
    {
        for (var dir = new DirectoryInfo(folder); dir != null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "index.html")) ||
                File.Exists(Path.Combine(dir.FullName, "index.htm")))
                return dir.FullName.TrimEnd('\\') + "\\";
        }
        return folder;
    }

    static string FolderKey(string folder, BrowserData data)
    {
        string best = null;
        foreach (var entry in data.SiteZooms)
        {
            string key = entry.Origin;
            if (!string.IsNullOrEmpty(key) && key.EndsWith("\\", StringComparison.Ordinal) &&
                folder.StartsWith(key, StringComparison.OrdinalIgnoreCase) &&
                (best == null || key.Length > best.Length)) best = key;
        }
        return best ?? folder;
    }

    void RestoreSiteZoom(BrowserTab tab)
    {
        string source = tab.View.CoreWebView2.Source;
        string origin = null;
        BrowserData data = null;
        if (IsWebAddress(source)) origin = new Uri(source).GetLeftPart(UriPartial.Authority);
        else
        {
            Uri file = DocumentUri(source);
            if (IsLocalHtml(file))
            {
                string folder = Path.GetDirectoryName(file.LocalPath).TrimEnd('\\') + "\\";
                data = ReadBrowserData();
                origin = FolderKey(folder, data);
            }
        }
        if (origin != tab.ZoomOrigin)
        {
            bool wasFixed = tab.FixedZoom > 0;
            tab.ZoomOrigin = origin;
            var entry = origin == null ? null : (data ?? ReadBrowserData()).SiteZooms.Find(x => x.Origin == origin);
            tab.FixedZoom = entry != null && entry.Factor >= 0.25 && entry.Factor <= 5 ? entry.Factor : 0;
            if (wasFixed && tab.FixedZoom == 0) tab.View.ZoomFactor = 1;
        }
        ApplyFixedZoom(tab);
        if (tab == activeTab) UpdateZoomDisplay();
    }

    async void ToggleZoomLock()
    {
        if (!ready || activeTab.ZoomOrigin == null) return;
        var tab = activeTab;
        string key = tab.ZoomOrigin;
        double factor = tab.FixedZoom > 0 ? 0 : view.ZoomFactor;
        if (factor > 0 && key.EndsWith("\\", StringComparison.Ordinal))
        {
            string folder = await Task.Run(() => FindSiteFolder(key));
            if (IsDisposed || activeTab != tab || tab.ZoomOrigin != key || tab.FixedZoom > 0) return;
            key = folder;
        }
        SaveSiteZoom(key, factor);
    }

    void RememberChangedZoom(BrowserTab tab)
    {
        if (tab.FixedZoom <= 0 || tab.ZoomOrigin == null) return;
        double factor = tab.View.ZoomFactor;
        if (factor >= 0.25 && factor <= 5 && Math.Abs(factor - tab.FixedZoom) > 0.0001)
            SaveSiteZoom(tab.ZoomOrigin, factor);
    }

    void SaveSiteZoom(string origin, double factor)
    {
        BrowserData updated = null;
        string error = SaveBrowserData(data => {
            updated = data;
            data.SiteZooms.RemoveAll(x => string.Equals(x.Origin, origin, StringComparison.OrdinalIgnoreCase));
            if (factor > 0) data.SiteZooms.Add(new BrowserSiteZoom { Origin = origin, Factor = factor });
        }, factor > 0 ? "このサイトの倍率を固定しました。" : "倍率の固定を解除しました。");
        if (error != null)
        {
            MessageBox.Show(this, error, AppName);
            return;
        }
        foreach (var tab in openTabs)
        {
            if (tab.ZoomOrigin == null) continue;
            if (origin.EndsWith("\\", StringComparison.Ordinal))
            {
                if (!tab.ZoomOrigin.StartsWith(origin, StringComparison.OrdinalIgnoreCase)) continue;
                Uri file = DocumentUri(tab.View.CoreWebView2.Source);
                if (!IsLocalHtml(file)) continue;
                string folder = Path.GetDirectoryName(file.LocalPath).TrimEnd('\\') + "\\";
                tab.ZoomOrigin = FolderKey(folder, updated);
                var entry = updated.SiteZooms.Find(x => x.Origin == tab.ZoomOrigin);
                tab.FixedZoom = entry == null ? 0 : entry.Factor;
            }
            else if (tab.ZoomOrigin == origin) tab.FixedZoom = factor;
            else continue;
            ApplyFixedZoom(tab);
        }
        UpdateZoomDisplay();
    }
}

