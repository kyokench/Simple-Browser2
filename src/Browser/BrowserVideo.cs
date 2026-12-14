using System;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

sealed partial class Browser
{

    void ShowVideoSpeed()
    {
        if (!ready) return;
        var tab = activeTab;
        var panel = ToolWindow(homeOptions, "動画の再生速度", new Size(400, 136));
        var feedback = new Label { Location = new Point(14, 88), Size = new Size(372, 37) };
        panel.Controls.Add(feedback);

        double[] speeds = { 0.5, 0.75, 1, 1.25, 1.5, 1.75, 2, 2.5 };
        for (int i = 0; i < speeds.Length; i++)
        {
            string rate = speeds[i].ToString(CultureInfo.InvariantCulture);
            var button = new NeutralButton { Text = rate + "×" };
            button.SetBounds(14 + i % 4 * 94, 12 + i / 4 * 36, 86, 32);
            button.Click += async delegate {
                if (!ready || activeTab != tab) return;
                try
                {
                    string result = await view.CoreWebView2.ExecuteScriptAsync(VideoSpeedScript + "(" + rate + ")");
                    if (!panel.IsDisposed)
                        feedback.Text = result == "0" || result == "null"
                            ? "速度を変更できる動画が見つかりませんでした。"
                            : "再生速度を " + rate + " 倍に変更しました。";
                }
                catch (InvalidOperationException)
                {
                    if (!panel.IsDisposed) feedback.Text = "動画の速度を変更できませんでした。";
                }
                catch (System.Runtime.InteropServices.COMException)
                {
                    if (!panel.IsDisposed) feedback.Text = "動画の速度を変更できませんでした。";
                }
            };
            panel.Controls.Add(button);
        }
        ShowPopup(panel);
    }

    const string VideoSpeedScript = @"
        ((rate) => {
            let changed = 0;
            function apply(frame) {
                let doc;
                try { doc = frame.document; } catch (_) { return; }
                for (const video of doc.querySelectorAll('video')) {
                    if (!video.currentSrc && !video.srcObject) continue;
                    try {
                        video.playbackRate = rate;
                        if (video.playbackRate === rate) changed++;
                    } catch (_) {}
                }
                for (let i = 0; i < frame.frames.length; i++) apply(frame.frames[i]);
            }
            apply(window);
            return changed;
        })";
}
