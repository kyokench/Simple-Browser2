using System;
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

    void RestoreSiteZoom(BrowserTab tab)
    {
        Uri page;
        string source = tab.View.CoreWebView2.Source;
        string origin = IsWebAddress(source) && Uri.TryCreate(source, UriKind.Absolute, out page)
            ? page.GetLeftPart(UriPartial.Authority) : null;
        if (origin != tab.ZoomOrigin)
        {
            bool wasFixed = tab.FixedZoom > 0;
            tab.ZoomOrigin = origin;
            var entry = origin == null ? null : ReadBrowserData().SiteZooms.Find(x => x.Origin == origin);
            tab.FixedZoom = entry != null && entry.Factor >= 0.25 && entry.Factor <= 5 ? entry.Factor : 0;
            if (wasFixed && tab.FixedZoom == 0) tab.View.ZoomFactor = 1;
        }
        ApplyFixedZoom(tab);
        if (tab == activeTab) UpdateZoomDisplay();
    }

    void ToggleZoomLock()
    {
        if (!ready || activeTab.ZoomOrigin == null) return;
        SaveSiteZoom(activeTab.ZoomOrigin, activeTab.FixedZoom > 0 ? 0 : view.ZoomFactor);
    }

    void SaveSiteZoom(string origin, double factor)
    {
        string error = SaveBrowserData(data => {
            data.SiteZooms.RemoveAll(x => x.Origin == origin);
            if (factor > 0) data.SiteZooms.Add(new BrowserSiteZoom { Origin = origin, Factor = factor });
        }, factor > 0 ? "このサイトの倍率を固定しました。" : "倍率の固定を解除しました。");
        if (error != null)
        {
            MessageBox.Show(this, error, AppName);
            return;
        }
        foreach (var tab in openTabs)
        {
            if (tab.ZoomOrigin != origin) continue;
            tab.FixedZoom = factor;
            ApplyFixedZoom(tab);
        }
        UpdateZoomDisplay();
    }
}

