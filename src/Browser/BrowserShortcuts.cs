using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

sealed partial class Browser
{
    void ChooseDownloadFolder()
    {
        if (!ready) return;
        try
        {
            var profile = view.CoreWebView2.Profile;
            string folder = PickFolder(Handle, "ダウンロード先を指定", "ここに保存", profile.DefaultDownloadFolderPath);
            if (folder == null) return;
            if (!Directory.Exists(folder)) throw new IOException("保存先を確認してください。");
            profile.DefaultDownloadFolderPath = folder;
            status.Text = "ダウンロード先　" + profile.DefaultDownloadFolderPath;
            MessageBox.Show(this,profile.DefaultDownloadFolderPath,"ダウンロード先を設定しました");
        }
        catch (Exception ex) { MessageBox.Show(this,ex.Message,"ダウンロード先を設定できません"); }
    }

    void AddSnippetPage(TabPage page)
    {
        const string hint = "クリックでコピーできます。順番の変更は選択してから ↑ ↓ を押します。";
        var message = new Label { Dock = DockStyle.Bottom, Height = 42, Text = hint, AutoEllipsis = true };
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
        var list = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false, HorizontalScrollbar = true,
            AccessibleName = "定型コピー一覧", DisplayMember = "Preview" };
        page.Padding = new Padding(10);
        page.Controls.AddRange(new Control[] { list,bar,message });
        Action<string,Action> add = (label,action) => {
            var b = new Button { Text = label, AutoSize = true, MinimumSize = new Size(48,32) };
            b.Click += delegate { action(); };
            bar.Controls.Add(b);
        };
        Action<string> refresh = id => {
            list.Items.Clear();
            foreach (var item in ReadBrowserData().Snippets)
            {
                list.Items.Add(new SnippetRow { Note = item });
                if (item.Id == id) list.SelectedIndex = list.Items.Count-1;
            }
        };
        Func<BrowserNote> selected = () => list.SelectedItem == null ? null : ((SnippetRow)list.SelectedItem).Note;
        Action copy = delegate {
            var note = selected();
            if (note == null) return;
            try { Clipboard.SetText(note.Text); message.Text = "コピーしました。"; }
            catch (System.Runtime.InteropServices.ExternalException) { message.Text = "コピーできませんでした。もう一度お試しください。"; }
        };
        list.MouseClick += (s,e) => { if (e.Button == MouseButtons.Left && list.IndexFromPoint(e.Location)>=0) copy(); };
        list.KeyDown += (s,e) => { if (e.KeyCode==Keys.Enter) { copy(); e.SuppressKeyPress=true; } };
        Action<BrowserNote> edit = note => {
            using (var dialog = new Form { Text = note == null ? "定型文を追加" : "定型文を編集",
                Font = Font, StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(510,290), MinimumSize = new Size(350,200) })
            {
                var body = new TextBox { Dock = DockStyle.Fill, Multiline = true, AcceptsReturn = true,
                    Text = note == null ? "" : note.Text, ScrollBars = ScrollBars.Vertical, MaxLength = 200000 };
                var actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft };
                var ok = new Button { Text = "保存", AutoSize = true, DialogResult = DialogResult.OK };
                var cancel = new Button { Text = "キャンセル", AutoSize = true, DialogResult = DialogResult.Cancel };
                dialog.CancelButton = cancel;
                actions.Controls.AddRange(new Control[]{ok,cancel});
                dialog.Controls.AddRange(new Control[]{body,actions});
                body.TextChanged += delegate { ok.Enabled = body.TextLength > 0; };
                ok.Enabled = body.TextLength > 0;
                if (dialog.ShowDialog(this)!=DialogResult.OK) return;
                string id = note == null ? Guid.NewGuid().ToString("N") : note.Id;
                message.Text = SaveBrowserData(data => {
                    if (note == null) data.Snippets.Add(new BrowserNote { Id = id, Text = body.Text });
                    else data.Snippets.First(n=>n.Id == id).Text = body.Text;
                },"定型文を保存しました。") ?? hint;
                refresh(id);
            }
        };
        Action<int> move = delta => {
            var note = selected();
            if (note == null) return;
            message.Text = SaveBrowserData(data => {
                int i = data.Snippets.FindIndex(n=>n.Id == note.Id);
                if (i<0 || i+delta<0 || i+delta>=data.Snippets.Count) return;
                var item = data.Snippets[i];
                data.Snippets.RemoveAt(i);
                data.Snippets.Insert(i+delta,item);
            },"定型文の順番を保存しました。") ?? hint;
            refresh(note.Id);
        };
        add("追加",()=>edit(null));
        add("編集",delegate { if (selected()!=null) edit(selected()); });
        add("↑",()=>move(-1));
        add("↓",()=>move(1));
        add("削除",delegate {
            var note = selected();
            if (note == null || MessageBox.Show(this,"選択した定型文を削除しますか？","定型コピー",
                MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes) return;
            message.Text = SaveBrowserData(data=>data.Snippets.RemoveAll(n=>n.Id==note.Id),"定型文を削除しました。") ?? hint;
            refresh(null);
        });
        page.Enter += delegate { refresh(selected()==null ? null : selected().Id); };
        refresh(null);
    }

    sealed class SnippetRow
    {
        public BrowserNote Note;
        public string Preview { get { return Note.Text.Replace("\r\n","  ↵  "); } }
    }
}
