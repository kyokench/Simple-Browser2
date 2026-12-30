using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

sealed partial class Browser
{
    void LaunchSpreadsheet(bool open)
    {
        string exe = Path.Combine(Application.StartupPath, "ExcelEditor", "ExcelEditor.exe");
        try
        {
            using (System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo {
                FileName = exe, Arguments = open ? "--open" : "", UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(exe)
            })) { }
        }
        catch (System.ComponentModel.Win32Exception error)
        {
            MessageBox.Show(this, error.Message, "Excelエディターを起動できません");
        }
    }

    string EditableFile()
    {
        if (!ready) return null;
        Uri file = DocumentUri(TabAddress(activeTab));
        return IsLocalHtml(file) || IsPreviewFile(file) || IsLocalPdf(file) ? file.LocalPath : null;
    }

    void OpenFileForEditing()
    {
        string path;
        using (var dialog = new OpenFileDialog {
            Title = "ファイルを開いて編集",
            CheckFileExists = true, RestoreDirectory = true,
            Filter = "すべてのファイル (*.*)|*.*|" +
                "テキスト・文書|*.txt;*.md;*.markdown;*.log;*.csv;*.tsv|" +
                "Web ファイル|*.html;*.htm;*.css;*.js;*.mjs;*.ts;*.jsx;*.tsx;*.svg|" +
                "データ・設定ファイル|*.json;*.xml;*.yaml;*.yml;*.toml;*.ini;*.config;*.env|" +
                "ソースコード・スクリプト|*.cs;*.py;*.java;*.c;*.cpp;*.h;*.php;*.rb;*.ps1;*.bat;*.cmd;*.sh;*.sql"
        })
        {
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            path = dialog.FileName;
        }
        ShowFileEditor(path);
    }

    static string DecodeSource(byte[] bytes, out Encoding encoding)
    {
        foreach (Encoding candidate in new Encoding[] {
            new UTF32Encoding(false, true, true), new UTF32Encoding(true, true, true),
            new UnicodeEncoding(false, true, true), new UnicodeEncoding(true, true, true),
            new UTF8Encoding(true, true), new UTF8Encoding(false, true),
            Encoding.GetEncoding(932, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)
        })
        {
            byte[] bom = candidate.GetPreamble();
            if (!bytes.Take(bom.Length).SequenceEqual(bom)) continue;
            try
            {
                string text = candidate.GetString(bytes, bom.Length, bytes.Length - bom.Length);
                if (text.StartsWith("%PDF-", StringComparison.Ordinal) ||
                    text.Any(c => c < ' ' && "\r\n\t\f".IndexOf(c) < 0))
                    throw new IOException("このファイルはテキストとして編集できません。");
                if (candidate.GetBytes(text).SequenceEqual(bytes.Skip(bom.Length)))
                {
                    encoding = candidate;
                    return text;
                }
            }
            catch (DecoderFallbackException) { }
            if (bom.Length > 0) break;
        }
        throw new IOException("文字コードを判別できないため、編集できません。");
    }

    static void SaveSource(string path, byte[] original, byte[] updated)
    {
        string temp = Path.Combine(Path.GetDirectoryName(path), Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.WriteAllBytes(temp, updated);
            if (original == null)
            {
                File.Move(temp, path);
                return;
            }
            if (!File.ReadAllBytes(path).SequenceEqual(original))
                throw new IOException("編集中に元のファイルが変更されました。編集内容をコピーしてから開き直してください。");
            File.Replace(temp, path, null);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    void EditCurrentFile()
    {
        string path = EditableFile();
        if (path != null && path.EndsWith(".pdf",StringComparison.OrdinalIgnoreCase))
        {
            ShowEditorTab(new PdfMarker(path,delegate {
                foreach (var tab in openTabs)
                {
                    var file = tab.Ready ? DocumentUri(TabAddress(tab)) : null;
                    if (file != null && String.Equals(file.LocalPath,path,StringComparison.OrdinalIgnoreCase)) tab.View.Reload();
                }
            }));
            return;
        }
        if (path != null) ShowFileEditor(path);
    }

    static void AddEditorSearch(Form window, TextBox editor, FlowLayoutPanel bar)
    {
        var toggle = new Button { Text = "検索 (Ctrl+F)", AutoSize = true };
        bar.Controls.Add(toggle);
        var panel = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Visible = false,
            Padding = new Padding(0, 0, 0, 5) };
        var query = new TextBox { Width = 230, AccessibleName = "検索する文字列" };
        var previous = new Button { Text = "前へ", AutoSize = true };
        var next = new Button { Text = "次へ", AutoSize = true };
        var close = new Button { Text = "×", AccessibleName = "検索を閉じる", Width = 34, Height = next.PreferredSize.Height };
        var result = new Label { AutoSize = true, Margin = new Padding(6, 8, 6, 0) };
        panel.Controls.AddRange(new Control[] { query, previous, next, close, result });
        window.Controls.Add(panel);

        Action show = delegate {
            editor.HideSelection = false;
            panel.Visible = true;
            string selection = editor.SelectedText;
            if (selection.Length > 0 && !selection.Contains("\n")) query.Text = selection;
            query.Focus();
            query.SelectAll();
        };
        Action hide = delegate {
            panel.Visible = false;
            editor.Focus();
            editor.HideSelection = true;
        };
        Action<bool> find = backwards => {
            if (!panel.Visible || query.TextLength == 0) { show(); return; }
            string text = editor.Text, term = query.Text;
            int start = editor.SelectionStart;
            const StringComparison comparison = StringComparison.OrdinalIgnoreCase;
            int match = backwards
                ? (start == 0 ? -1 : text.LastIndexOf(term, start - 1, comparison))
                : text.IndexOf(term, start + editor.SelectionLength, comparison);
            bool wrapped = match < 0;
            if (wrapped) match = backwards ? text.LastIndexOf(term, comparison) : text.IndexOf(term, comparison);
            if (match < 0) { result.Text = "見つかりません"; return; }
            editor.Select(match, term.Length);
            editor.ScrollToCaret();
            result.Text = wrapped ? (backwards ? "末尾から検索しました" : "先頭から検索しました") : "";
        };
        toggle.Click += delegate { show(); };
        close.Click += delegate { hide(); };
        previous.Click += delegate { find(true); };
        next.Click += delegate { find(false); };
        query.TextChanged += delegate { result.Text = ""; };
        editor.TextChanged += delegate { result.Text = ""; };
        window.KeyDown += (sender, e) => {
            if (e.KeyData == (Keys.Control | Keys.F)) show();
            else if (panel.Visible && e.KeyData == Keys.Escape) hide();
            else if (e.KeyData == Keys.F3 || e.KeyData == (Keys.Shift | Keys.F3) ||
                (query.Focused && e.KeyCode == Keys.Enter)) find(e.Shift);
            else return;
            e.SuppressKeyPress = true;
        };
    }

    sealed class TextEditorWindow : Form { }

    void RefreshEditedPage(string path)
    {
        if (!IsDisposed && !Disposing && path != null &&
            string.Equals(EditableFile(), path, StringComparison.OrdinalIgnoreCase)) ReloadCurrentPage();
    }

    void ShowFileEditor(string path) { RunTextEditor(this, path); }

    static void RunTextEditor(Browser owner, string path)
    {
        byte[] original = null;
        Encoding encoding = new UTF8Encoding(false, true);
        string source = "";
        try
        {
            if (path != null)
            {
                original = File.ReadAllBytes(path);
                source = DecodeSource(original, out encoding);
            }
        }
        catch (Exception error)
        {
            if (!IsStorageError(error) && !(error is ArgumentException)) throw;
            MessageBox.Show(owner, error.Message, "ファイルを開けません");
            return;
        }
        string newline = path == null || source.Contains("\r\n") ? "\r\n" : source.Contains("\r") ? "\r" : "\n";
        var standaloneFont = new Font("Meiryo UI", 10.5f);
        var window = new TextEditorWindow {
            Text = "ファイルの編集 — " + (path ?? "無題"), Font = standaloneFont,
            StartPosition = FormStartPosition.CenterScreen,
            ClientSize = new Size(1200, 820), MinimumSize = new Size(480, 300), KeyPreview = true,
            Padding = new Padding(8), ShowInTaskbar = true
        };
        window.Disposed += delegate { standaloneFont.Dispose(); };
        {
            var area = (owner == null ? Screen.FromPoint(Cursor.Position) : Screen.FromControl(owner)).WorkingArea;
            window.Size = new Size(Math.Min(window.Width, area.Width - 32),
                                   Math.Min(window.Height, area.Height - 32));
            var editor = new TextBox {
                Dock = DockStyle.Fill, Multiline = true, AcceptsTab = true, AcceptsReturn = true,
                WordWrap = true, ScrollBars = ScrollBars.Both, MaxLength = 0,
                Font = new Font("Consolas", 11), AccessibleName = "ソースコード",
                Text = source.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", "\r\n")
            };
            var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true,
                FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 6, 0, 0) };
            var save = new Button { Text = path == null ? "名前を付けて保存… (Ctrl+S)" : "上書き保存 (Ctrl+S)",
                AutoSize = true, Enabled = path == null };
            var wrap = new CheckBox { Text = "文字を折り返す", Checked = true, AutoSize = true,
                Margin = new Padding(6, 8, 12, 0) };
            wrap.CheckedChanged += delegate {
                int start = editor.SelectionStart, length = editor.SelectionLength;
                editor.WordWrap = wrap.Checked;
                editor.Focus();
                editor.Select(start, length);
                editor.ScrollToCaret();
            };
            var close = new Button { Text = "閉じる", AutoSize = true };
            var saveAs = new Button { Text = "名前を付けて保存… (Ctrl+Shift+S)", AutoSize = true, Visible = path != null };
            bar.Controls.AddRange(new Control[] { close, save, saveAs, wrap, new Label {
                Text = encoding.WebName, AutoSize = true, Margin = new Padding(6, 9, 12, 0)
            } });
            window.Controls.AddRange(new Control[] { editor, bar });
            AddEditorSearch(window, editor, bar);
            bool dirty = false;
            editor.TextChanged += delegate { dirty = true; save.Enabled = true; };
            Action<bool> writeFile = chooseName => {
                try
                {
                    string text = editor.Text.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", newline);
                    byte[] bytes = encoding.GetPreamble().Concat(encoding.GetBytes(text)).ToArray();
                    string destination = path;
                    byte[] previous = original;
                    if (chooseName || destination == null)
                    {
                        using (var dialog = new SaveFileDialog {
                            Title = "名前を付けて保存", AddExtension = true, OverwritePrompt = true,
                            Filter = "HTML (*.html;*.htm)|*.html;*.htm|Markdown (*.md;*.markdown)|*.md;*.markdown|テキスト (*.txt)|*.txt|すべてのファイル (*.*)|*.*"
                        })
                        {
                            if (path != null)
                            {
                                dialog.InitialDirectory = Path.GetDirectoryName(path);
                                dialog.FileName = Path.GetFileName(path);
                                string extension = Path.GetExtension(path).ToLowerInvariant();
                                dialog.FilterIndex = extension == ".md" || extension == ".markdown" ? 2 :
                                    extension == ".txt" ? 3 : extension == ".html" || extension == ".htm" ? 1 : 4;
                            }
                            if (dialog.ShowDialog(window) != DialogResult.OK) return;
                            destination = dialog.FileName;
                            if (!string.Equals(destination, path, StringComparison.OrdinalIgnoreCase))
                                previous = File.Exists(destination) ? File.ReadAllBytes(destination) : null;
                        }
                    }
                    if (IsLocalMarkdown(new Uri(destination)) && bytes.Length > 512 * 1024)
                        throw new IOException("Markdown の表示上限（512 KB）を超えています。");
                    SaveSource(destination, previous, bytes);
                    path = destination;
                    window.Text = "ファイルの編集 — " + path;
                    save.Text = "上書き保存 (Ctrl+S)";
                    original = bytes;
                    saveAs.Visible = true;
                    dirty = false;
                    save.Enabled = false;
                    if (owner != null) owner.RefreshEditedPage(path);
                }
                catch (Exception error)
                {
                    if (!IsStorageError(error) && !(error is ArgumentException)) throw;
                    MessageBox.Show(window, error.Message, "保存できません");
                }
            };
            save.Click += delegate { writeFile(false); };
            saveAs.Click += delegate { writeFile(true); };
            window.KeyDown += (sender, e) => {
                if (e.KeyData == (Keys.Control | Keys.Shift | Keys.S))
                {
                    e.SuppressKeyPress = true;
                    writeFile(true);
                    return;
                }
                if (e.KeyData != (Keys.Control | Keys.S)) return;
                e.SuppressKeyPress = true;
                save.PerformClick();
            };
            close.Click += delegate { window.Close(); };
            window.FormClosing += (sender, e) => {
                if (!dirty) return;
                var answer = MessageBox.Show(window, "変更を保存しますか？", Path.GetFileName(path) ?? "無題",
                    MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                if (answer == DialogResult.Yes) save.PerformClick();
                e.Cancel = answer != DialogResult.No && dirty;
            };
            window.Shown += delegate { editor.Focus(); editor.Select(0, 0); };
            if (owner == null) Application.Run(window);
            else window.Show();
        }
    }
}
