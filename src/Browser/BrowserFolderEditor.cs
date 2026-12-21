using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

sealed partial class Browser
{
    void OpenFolderEditor()
    {
        string folder;
        try { folder = PickFolder(Handle, "フォルダを開いて編集", "フォルダを開く"); }
        catch (COMException error)
        {
            MessageBox.Show(this,error.Message,"フォルダを選択できません");
            return;
        }
        if (folder == null) return;
        var window = new FolderEditor(folder);
        window.Icon = Icon;
        window.FileSaved += RefreshEditedPage;
        window.Show();
    }

    // IFileDialog and IShellItem methods must follow the native vtable order.
    [ComImport, Guid("42F85136-DB7E-439C-85F1-E4075D135FC8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IFolderDialog
    {
        [PreserveSig] int Show(IntPtr owner);
        void SetFileTypes();
        void SetFileTypeIndex();
        void GetFileTypeIndex();
        void Advise();
        void Unadvise();
        void SetOptions(uint options);
        void GetOptions(out uint options);
        void SetDefaultFolder();
        void SetFolder(IFolderItem folder);
        void GetFolder();
        void GetCurrentSelection();
        void SetFileName();
        void GetFileName();
        void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
        void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string label);
        void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string label);
        void GetResult(out IFolderItem item);
    }

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IFolderItem
    {
        void BindToHandler();
        void GetParent();
        void GetDisplayName(uint kind, [MarshalAs(UnmanagedType.LPWStr)] out string path);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int SHCreateItemFromParsingName(string path, IntPtr context, ref Guid iid, out IFolderItem item);

    static string PickFolder(IntPtr owner, string title, string ok, string initial = null)
    {
        const uint PickFolders = 0x20, ForceFileSystem = 0x40, PathMustExist = 0x800, FileSystemPath = 0x80058000;
        var clsid = new Guid("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7");
        var dialog = (IFolderDialog)Activator.CreateInstance(Type.GetTypeFromCLSID(clsid));
        IFolderItem item = null;
        try
        {
            uint flags;
            dialog.GetOptions(out flags);
            dialog.SetOptions(flags | PickFolders | ForceFileSystem | PathMustExist);
            if (initial != null && Directory.Exists(initial))
            {
                Guid iid = typeof(IFolderItem).GUID;
                IFolderItem start;
                if (SHCreateItemFromParsingName(initial, IntPtr.Zero, ref iid, out start) == 0)
                {
                    try { dialog.SetFolder(start); }
                    finally { Marshal.ReleaseComObject(start); }
                }
            }
            dialog.SetTitle(title);
            dialog.SetFileNameLabel("フォルダのパス");
            dialog.SetOkButtonLabel(ok);
            int result = dialog.Show(owner);
            if (result == unchecked((int)0x800704C7)) return null;
            Marshal.ThrowExceptionForHR(result);
            dialog.GetResult(out item);
            string path;
            item.GetDisplayName(FileSystemPath, out path);
            return path;
        }
        finally
        {
            if (item != null) Marshal.ReleaseComObject(item);
            Marshal.ReleaseComObject(dialog);
        }
    }

    sealed class FolderEditor : Form
    {
        const string EditorUrl = "https://folder-editor.invalid/";
        const int Limit = 8 * 1024 * 1024;
        string root, pickedFolder;
        readonly WebView2 web = new WebView2 { Dock = DockStyle.Fill };
        readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = 100000000 };
        readonly Dictionary<int, string> items = new Dictionary<int, string>();
        readonly Dictionary<string, int> ids = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<int, Document> documents = new Dictionary<int, Document>();
        internal event Action<string> FileSaved;
        int nextId;
        bool ready, allowClose;

        sealed class Document
        {
            internal string Path;
            internal byte[] Bytes;
            internal Encoding Encoding = new UTF8Encoding(false, true);
            internal string Eol = "\r\n";
        }

        readonly string initialFile;

        internal FolderEditor(string directory) : this(directory, null) { }

        internal FolderEditor(string directory, string file)
        {
            initialFile = file;
            root = Path.GetFullPath(directory);
            Text = new DirectoryInfo(root).Name + "  —  フォルダ編集";
            StartPosition = FormStartPosition.CenterParent;
            MinimumSize = new Size(760, 500);
            var area = Screen.FromPoint(Cursor.Position).WorkingArea;
            Size = new Size(Math.Min(area.Width-36,1440), Math.Min(area.Height-36,940));
            BackColor = Color.FromArgb(23,28,39);
            web.DefaultBackgroundColor = BackColor;
            Controls.Add(web);
            items[0] = root;
            Shown += async delegate {
                try
                {
                    string profile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "SimpleBrowser", "FolderEditor");
                    var env = await CoreWebView2Environment.CreateAsync(null, profile);
                    if (IsDisposed) return;
                    await web.EnsureCoreWebView2Async(env);
                    if (IsDisposed) return;
                    var core = web.CoreWebView2;
                    web.AllowExternalDrop = false;
                    core.Settings.AreBrowserAcceleratorKeysEnabled = false;
                    core.Settings.AreDevToolsEnabled = false;
                    core.Settings.IsStatusBarEnabled = false;
                    core.Settings.AreDefaultContextMenusEnabled = false;
                    core.NewWindowRequested += (s,e) => e.Handled = true;
                    core.NavigationStarting += (s,e) => e.Cancel = ready || e.Uri != EditorUrl;
                    core.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.All);
                    core.WebResourceRequested += (s,e) => {
                        string url = e.Request.Uri;
                        string resource = url == EditorUrl ? "folder.html" : url == EditorUrl+"ace.js" ? "ace.js" :
                            url == EditorUrl+"editor.js" ? "editor.js" : null;
                        if (resource == null)
                        {
                            e.Response = env.CreateWebResourceResponse(null,404,"Not Found","");
                            return;
                        }
                        var stream = typeof(Browser).Assembly.GetManifestResourceStream(resource);
                        e.Response = env.CreateWebResourceResponse(stream,200,"OK","Content-Type: " +
                            (url == EditorUrl ? "text/html" : "application/javascript") + "; charset=utf-8\r\nCache-Control: no-store");
                    };
                    core.WebMessageReceived += (s,e) => {
                        if (e.Source != EditorUrl || IsDisposed) return;
                        string request = e.WebMessageAsJson;
                        BeginInvoke((Action)delegate { if (!IsDisposed) Dispatch(request); });
                    };
                    core.Navigate(EditorUrl);
                }
                catch (Exception ex)
                {
                    if (IsDisposed) return;
                    MessageBox.Show(this, ex.Message, "編集画面を起動できません");
                    allowClose = true;
                    Close();
                }
            };
            FormClosing += (s,e) => {
                if (allowClose || !ready) return;
                e.Cancel = true;
                Send(new { action = "exit" });
            };
        }

        void Send(object data) { web.CoreWebView2.PostWebMessageAsJson(json.Serialize(data)); }

        int ItemId(string path)
        {
            int id;
            if (!ids.TryGetValue(path,out id))
            {
                id = ++nextId;
                ids.Add(path,id);
                items[id] = path;
            }
            return id;
        }

        void ListFolder(int id)
        {
            SendTree(id, new DirectoryInfo(items[id]).GetFileSystemInfos());
        }

        void SendTree(int id, FileSystemInfo[] files)
        {
            var entries = files
                .Where(f => (f.Attributes & (FileAttributes.ReparsePoint | FileAttributes.System)) == 0)
                .OrderByDescending(f => f is DirectoryInfo).ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(f => new { id = ItemId(f.FullName), name = f.Name, folder = f is DirectoryInfo }).ToArray();
            Send(new { action = "tree", id, entries });
        }

        void SwitchFolder()
        {
            if (pickedFolder == null) throw new IOException("フォルダを選択してください。");
            var directory = new DirectoryInfo(pickedFolder);
            var files = directory.GetFileSystemInfos();
            root = directory.FullName;
            pickedFolder = null;
            items.Clear();
            ids.Clear();
            documents.Clear();
            items[0] = root;
            Text = directory.Name + "  —  フォルダ編集";
            Send(new { action = "init", root, name = directory.Name });
            SendTree(0, files);
        }

        static string ChildPath(string directory, string name)
        {
            if (String.IsNullOrWhiteSpace(name) || name != name.Trim() || name.EndsWith(".") ||
                name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                System.Text.RegularExpressions.Regex.IsMatch(name.Split('.')[0].TrimEnd(),
                    @"^(CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³])$", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                throw new IOException("使用できない名前です。パスではなく名前だけを入力してください。");
            return Path.Combine(directory, name);
        }

        void CreateFile(int parent, string name)
        {
            string path = ChildPath(items[parent], name);
            using (File.Open(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
            Send(new { action = "created", parent });
            OpenDocument(path);
        }

        void RenameItem(int id, string name)
        {
            if (id == 0) throw new IOException("作業フォルダの名前は変更できません。");
            string old = items[id], path = ChildPath(Path.GetDirectoryName(old), name);
            bool folder = Directory.Exists(old);
            if (folder) Directory.Move(old, path);
            else File.Move(old, path);
            // Keep open sessions (including unsaved edits) attached to the moved files.
            string prefix = old + Path.DirectorySeparatorChar;
            Func<string,string> moved = p => p != null && (p.Equals(old,StringComparison.OrdinalIgnoreCase) ||
                (folder && p.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))) ? path + p.Substring(old.Length) : null;
            foreach (var pair in items.ToArray())
            {
                string updated = moved(pair.Value);
                if (updated == null) continue;
                ids.Remove(pair.Value);
                items[pair.Key] = updated;
                ids[updated] = pair.Key;
            }
            var changes = new Dictionary<string,string>();
            foreach (var pair in documents)
            {
                string updated = moved(pair.Value.Path);
                if (updated == null) continue;
                pair.Value.Path = updated;
                changes.Add(pair.Key.ToString(),updated);
            }
            Send(new { action = "renamed", changes });
        }

        void OpenDocument(string path)
        {
            if (path != null)
            {
                foreach (var pair in documents)
                    if (String.Equals(path, pair.Value.Path, StringComparison.OrdinalIgnoreCase))
                    {
                        Send(new { action = "select", id = pair.Key });
                        return;
                    }
            }
            var doc = new Document { Path = path };
            string text = "";
            if (path != null)
            {
                if (new FileInfo(path).Length > Limit) throw new IOException("8 MB を超えるファイルは開けません。");
                doc.Bytes = File.ReadAllBytes(path);
                text = DecodeSource(doc.Bytes, out doc.Encoding);
                if (!text.Contains("\r\n")) doc.Eol = text.Contains("\r") ? "\r" : text.Contains("\n") ? "\n" : "\r\n";
            }
            int id = ++nextId;
            documents.Add(id,doc);
            Send(new { action = "open", id, path, text, encoding = doc.Encoding.WebName,
                eol = doc.Eol == "\r\n" ? "CRLF" : doc.Eol == "\r" ? "CR" : "LF" });
        }

        void SaveDocument(int id, string text, bool saveAs)
        {
            Document doc = documents[id];
            string path = doc.Path;
            byte[] original = doc.Bytes;
            if (saveAs || path == null)
            {
                using (var dialog = new SaveFileDialog {
                    Title = "名前を付けて保存", InitialDirectory = path == null ? root : Path.GetDirectoryName(path),
                    FileName = path == null ? "" : Path.GetFileName(path),
                    Filter = "すべてのファイル (*.*)|*.*|テキスト (*.txt)|*.txt|HTML (*.html)|*.html|Markdown (*.md)|*.md",
                    RestoreDirectory = true, OverwritePrompt = true
                })
                {
                    if (dialog.ShowDialog(this) != DialogResult.OK) { Send(new { action = "cancel" }); return; }
                    path = dialog.FileName;
                }
                if (!String.Equals(doc.Path,path,StringComparison.OrdinalIgnoreCase))
                {
                    if (documents.Values.Any(d => String.Equals(path,d.Path,StringComparison.OrdinalIgnoreCase)))
                        throw new IOException("そのファイルは別のタブで開いています。");
                    if (File.Exists(path) && new FileInfo(path).Length > Limit) throw new IOException("8 MB を超えるファイルは上書きできません。");
                    original = File.Exists(path) ? File.ReadAllBytes(path) : null;
                }
            }
            string normalized = text.Replace("\r\n","\n").Replace('\r','\n').Replace("\n",doc.Eol);
            byte[] bytes = doc.Encoding.GetPreamble().Concat(doc.Encoding.GetBytes(normalized)).ToArray();
            if (bytes.Length > Limit) throw new IOException("保存できるファイルの上限は 8 MB です。");
            SaveSource(path,original,bytes);
            doc.Path = path;
            doc.Bytes = bytes;
            Send(new { action = "saved", id, path });
            if (FileSaved != null) FileSaved(path);
        }

        static System.Diagnostics.ProcessStartInfo RunCommand(string path)
        {
            string ext = Path.GetExtension(path).ToLowerInvariant();
            var start = new System.Diagnostics.ProcessStartInfo {
                WorkingDirectory = Path.GetDirectoryName(path), UseShellExecute = false
            };
            if (ext == ".htm" || ext == ".html")
            {
                start.FileName = Application.ExecutablePath;
                start.Arguments = "\"" + path + "\"";
                return start;
            }
            start.FileName = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
            start.Arguments = "-NoProfile -NoExit -File \"" + path + "\"";
            if (ext == ".ps1") return start;
            if (ext == ".bat" || ext == ".cmd")
            {
                start.FileName = Path.Combine(Environment.SystemDirectory,"cmd.exe");
                start.Arguments = "/d /v:off /k \"\"%SB_RUN_FILE%\"\"";
                start.EnvironmentVariables["SB_RUN_FILE"] = path;
                return start;
            }
            string[] engines = ext == ".py" ? new[] {"py.exe","python.exe"} :
                ext == ".js" || ext == ".mjs" || ext == ".cjs" ? new[] {"node.exe"} : null;
            if (engines == null) throw new IOException("実行できるのは PowerShell、Python、JavaScript（Node.js）、バッチ、HTML です。");
            foreach (string engine in engines)
            foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
            {
                string folder = dir.Trim().Trim('"');
                if (!Path.IsPathRooted(folder)) continue;
                string exe = Path.Combine(folder,engine);
                if (!File.Exists(exe)) continue;
                start.EnvironmentVariables["SB_ENGINE"] = exe;
                start.EnvironmentVariables["SB_RUN_FILE"] = path;
                start.Arguments = "-NoProfile -NoExit -Command \"& $env:SB_ENGINE $env:SB_RUN_FILE\"";
                return start;
            }
            throw new IOException((ext == ".py" ? "Python" : "Node.js") + " が見つかりません。インストールと PATH を確認してください。");
        }

        void RunDocument(int id)
        {
            var doc = documents[id];
            if (doc.Path == null) throw new IOException("先に保存してください。");
            var start = RunCommand(doc.Path);
            if (MessageBox.Show(this, "次のファイルを実行しますか？\n\n" + doc.Path +
                "\n\n信頼できる内容の場合のみ実行してください。", "実行の確認",
                MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            { Send(new { action = "cancel" }); return; }
            if (new FileInfo(doc.Path).Length > Limit || !File.ReadAllBytes(doc.Path).SequenceEqual(doc.Bytes))
                throw new IOException("開いた後にファイルが変更されました。開き直してから実行してください。");
            using (System.Diagnostics.Process.Start(start)) { }
            Send(new { action = "launched" });
        }

        void Dispatch(string request)
        {
            try
            {
                var msg = json.Deserialize<Dictionary<string,object>>(request);
                int id = msg.ContainsKey("id") ? (int)msg["id"] : 0;
                switch ((string)msg["action"])
                {
                    case "ready":
                        if (ready) break;
                        ready = true;
                        Send(new { action = "init", root, name = new DirectoryInfo(root).Name });
                        try { if (initialFile != null) OpenDocument(initialFile); }
                        finally { ListFolder(0); }
                        break;
                    case "tree": ListFolder(id); break;
                    case "create": CreateFile(id,(string)msg["name"]); break;
                    case "rename": RenameItem(id,(string)msg["name"]); break;
                    case "pickFolder":
                        pickedFolder = PickFolder(Handle, "別のフォルダを開く", "フォルダを開く");
                        if (String.Equals(root,pickedFolder,StringComparison.OrdinalIgnoreCase)) pickedFolder = null;
                        Send(new { action = pickedFolder == null ? "cancel" : "picked" });
                        break;
                    case "switchFolder": SwitchFolder(); break;
                    case "open": OpenDocument(items[id]); break;
                    case "new": OpenDocument(null); break;
                    case "run": RunDocument(id); break;
                    case "save": SaveDocument(id,(string)msg["text"],(bool)msg["saveAs"]); break;
                    case "confirm":
                        var answer = MessageBox.Show(this, (string)msg["name"] + " の変更を保存しますか？",
                            "未保存の変更",MessageBoxButtons.YesNoCancel,MessageBoxIcon.Question);
                        Send(new { action = "answer", id, result = answer.ToString() });
                        break;
                    case "closed": documents.Remove(id); break;
                    case "exit": allowClose = true; Close(); break;
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(this,ex.Message,"フォルダ編集",MessageBoxButtons.OK,MessageBoxIcon.Warning);
                Send(new { action = "cancel" });
            }
        }
    }
}

