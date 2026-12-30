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
using Microsoft.VisualBasic.FileIO;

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
        ShowFolderEditor(folder);
    }

    void ShowFolderEditor(string folder, bool embed = false)
    {
        if (!Directory.Exists(folder))
        {
            MessageBox.Show(this, folder, "フォルダを開けません");
            return;
        }
        var window = new FolderEditor(folder);
        window.TabHost = this;
        window.Icon = Icon;
        window.FileSaved += RefreshEditedPage;
        if (embed) ShowEditorTab(window);
        else window.Show();
    }

    void ShowEditorTab(Form editor)
    {
        editor.TopLevel = false;
        editor.FormBorderStyle = FormBorderStyle.None;
        editor.MinimumSize = Size.Empty;
        editor.WindowState = FormWindowState.Normal;
        editor.Dock = DockStyle.Fill;
        var tab = CreateTab("",null,false);
        tab.Editor = editor;
        pageHost.Controls.Add(editor);
        editor.TextChanged += delegate { if (openTabs.Contains(tab)) UpdateTabTitle(tab); };
        editor.FormClosed += delegate {
            if (!Disposing && !IsDisposed && openTabs.Contains(tab)) RemoveTab(tab,true);
        };
        tabList.SelectedItem = tab;
        if (activeTab != tab) ActivateTab(tab);
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        foreach (var tab in openTabs.Where(t => t.Editor != null).ToArray())
        {
            tabList.SelectedItem = tab;
            var folder = tab.Editor as FolderEditor;
            if (folder != null) folder.ResumeClose = () => {
                if (!IsDisposed && !Disposing) BeginInvoke((Action)Close);
            };
            tab.Editor.Close();
            if (openTabs.Contains(tab)) { e.Cancel = true; return; }
        }
        base.OnFormClosing(e);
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
        internal Browser TabHost;
        internal Action ResumeClose;
        const string EditorUrl = "https://folder-editor.invalid/";
        const int Limit = 8 * 1024 * 1024;
        string root, pickedFolder;
        string printImageUrl;
        CoreWebView2WebResourceResponse printImageResponse;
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
                        if (url == printImageUrl && e.ResourceContext == CoreWebView2WebResourceContext.Image)
                        {
                            e.Response = printImageResponse;
                            return;
                        }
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
                .Select(f => new { id = ItemId(f.FullName), name = f.Name, folder = f is DirectoryInfo,
                    image = f is FileInfo && ImageTypes.Contains(f.Extension.ToLowerInvariant()) }).ToArray();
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

        string CheckedItem(int id, bool folder)
        {
            string path = items[id];
            string prefix = root.TrimEnd('\\') + "\\";
            if (id == 0 || !path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
                Directory.Exists(path) != folder) throw new IOException("対象を確認して一覧を更新してください。");
            for (string p = path; p != null && p.Length >= prefix.Length; p = Path.GetDirectoryName(p))
                if ((File.GetAttributes(p) & (FileAttributes.ReparsePoint | FileAttributes.System)) != 0)
                    throw new IOException("リンクやシステム項目は操作できません。");
            return path;
        }

        void CreateFolder(int parent, string name)
        {
            string path = ChildPath(parent == 0 ? root : CheckedItem(parent,true), name);
            if (Directory.Exists(path) || File.Exists(path)) throw new IOException("同じ名前が既にあります。");
            Directory.CreateDirectory(path);
            Send(new { action = "created", parent });
        }

        const string DropEffect = "Preferred DropEffect";
        [DllImport("user32.dll")]
        static extern uint GetClipboardSequenceNumber();

        void CutFile(int id)
        {
            var data = new DataObject();
            data.SetFileDropList(new System.Collections.Specialized.StringCollection { CheckedItem(id,false) });
            data.SetData(DropEffect,new MemoryStream(BitConverter.GetBytes((int)DragDropEffects.Move)));
            Clipboard.SetDataObject(data,true);
            Send(new { action="cut" });
        }

        bool TransferFile(string file,string destination,bool move)
        {
            string name = Path.GetFileName(file);
            string path = ChildPath(destination,name);
            if (move && path.Equals(file,StringComparison.OrdinalIgnoreCase)) return false;
            for (int n = 1; File.Exists(path) || Directory.Exists(path); n++)
                path = ChildPath(destination,Path.GetFileNameWithoutExtension(name) +
                    (move ? " (" + n + ")" : n == 1 ? " - コピー" : " - コピー (" + n + ")") + Path.GetExtension(name));
            if (!move) { File.Copy(file,path,false); return true; }
            if (documents.Values.Any(d=>String.Equals(d.Path,path,StringComparison.OrdinalIgnoreCase)))
                throw new IOException("移動先のファイルがエディターで開かれています。");
            File.Move(file,path);
            int stale;
            if (ids.TryGetValue(path,out stale)) { items.Remove(stale); ids.Remove(path); }
            Send(new { action="moved", changes=TrackMove(file,path,false) });
            return true;
        }

        void PasteFiles(int parent)
        {
            string destination = parent == 0 ? root : CheckedItem(parent,true);
            uint sequence = GetClipboardSequenceNumber();
            var data = Clipboard.GetDataObject();
            var files = data == null ? null : data.GetData(DataFormats.FileDrop) as string[];
            if (files == null || files.Length == 0 || files.Any(f => !File.Exists(f)))
                throw new IOException("ファイルをコピーまたは切り取りしてから貼り付けてください。フォルダは貼り付けできません。");
            var effect = data.GetData(DropEffect) as MemoryStream;
            bool move = effect != null && effect.Length >= 4 &&
                BitConverter.ToInt32(effect.ToArray(),0) == (int)DragDropEffects.Move;
            int count = 0;
            try
            {
                foreach (string file in files)
                    if (TransferFile(file,destination,move)) count++;
            }
            finally { if (count > 0) ListFolder(move ? 0 : parent); }
            if (move && count > 0 && sequence != 0 && sequence == GetClipboardSequenceNumber())
                try { Clipboard.Clear(); } catch (ExternalException) { }
            Send(new { action = "pasted", count, move });
        }

        void OpenBrowserFile(int id)
        {
            var file = new Uri(CheckedItem(id,false));
            if (!IsLocalPdf(file) && !IsLocalImage(file)) throw new IOException("PDFまたは画像ファイルを選択してください。");
            if (TabHost == null || TabHost.IsDisposed)
                TabHost = Application.OpenForms.OfType<Browser>().FirstOrDefault(b => !b.IsDisposed);
            if (TabHost != null)
            {
                if (TabHost.WindowState == FormWindowState.Minimized) TabHost.WindowState = FormWindowState.Normal;
                TabHost.AddTab(file.AbsoluteUri);
                TabHost.Activate();
            }
            else if (!ForwardDocumentToOpenBrowser(file))
            {
                TabHost = new Browser(file.AbsoluteUri);
                TabHost.Show();
            }
            Send(new { action="launched" });
        }

        void EmbedWorkbook(int id)
        {
            string path = CheckedItem(id,false);
            if (!String.Equals(Path.GetExtension(path),".xlsx",StringComparison.OrdinalIgnoreCase))
                throw new IOException("対応形式は .xlsx です。");
            string exe = Path.Combine(Application.StartupPath,"ExcelEditor","ExcelEditor.exe");
            var type = System.Reflection.Assembly.LoadFrom(exe).GetType("ExcelEditor",true);
            var editor = (Form)Activator.CreateInstance(type, System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.NonPublic,null,new object[] { path },null);
            if (TabHost == null || TabHost.IsDisposed)
                TabHost = Application.OpenForms.OfType<Browser>().FirstOrDefault(b => !b.IsDisposed);
            if (TabHost == null) { TabHost = new Browser("",true); TabHost.Show(); }
            TabHost.ShowEditorTab(editor);
            Send(new { action = "launched" });
        }

        void OpenOfficeFile(int id, bool builtin, bool word = false)
        {
            string path = CheckedItem(id,false);
            if (OfficePdf.IsWord(path) != word || (builtin && !path.EndsWith(".xlsx",StringComparison.OrdinalIgnoreCase)))
                throw new IOException("対応していないファイル形式です。");
            string exe = builtin ? Path.Combine(Application.StartupPath,"ExcelEditor","ExcelEditor.exe") :
                (string)Microsoft.Win32.Registry.GetValue(
                    @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" +
                    (word ? "WINWORD.EXE" : "EXCEL.EXE"),"",null);
            if (String.IsNullOrEmpty(exe) || !File.Exists(exe.Trim('"')))
                throw new IOException(builtin ? "Excelエディターが見つかりません。" :
                    (word ? "Microsoft Word" : "Microsoft Excel") + " が見つかりません。");
            using (System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo {
                FileName = exe.Trim('"'), UseShellExecute = false,
                Arguments = (builtin ? "--file " : "") + "\"" + path + "\""
            })) { }
            Send(new { action = "launched" });
        }

        async System.Threading.Tasks.Task<bool> PrepareImage(string source)
        {
            var core = web.CoreWebView2;
            string format = Path.GetExtension(source).Substring(1).ToLowerInvariant();
            if (format=="jpg" || format=="jfif") format="jpeg";
            if (format=="ico") format="x-icon";
            byte[] bytes = await System.Threading.Tasks.Task.Run(()=>File.ReadAllBytes(source));
            printImageUrl = EditorUrl + Guid.NewGuid().ToString("N");
            printImageResponse = core.Environment.CreateWebResourceResponse(new MemoryStream(bytes,false),
                200,"OK","Content-Type: image/"+format+"\r\nCache-Control: no-store");
            try
            {
                await core.ExecuteScriptAsync("(()=>{const img=new Image();img.src=" + json.Serialize(printImageUrl) +
                    ";document.getElementById('printText').replaceChildren(img);})()");
                for (int n=0;n<200;n++)
                {
                    string state = await core.ExecuteScriptAsync(
                        "(()=>{const i=document.querySelector('#printText img');return !i||!i.complete?0:!i.naturalWidth?-1:i.naturalWidth>i.naturalHeight?2:1;})()");
                    if (state=="1" || state=="2") return state=="2";
                    if (state!="0") break;
                    await System.Threading.Tasks.Task.Delay(50);
                }
                throw new IOException("画像を読み込めませんでした。画像ファイルを確認してください。");
            }
            finally { printImageUrl=null; printImageResponse=null; }
        }

        async System.Threading.Tasks.Task PrintFilePdf(string source,string path,bool image)
        {
            var core = web.CoreWebView2;
            string temp = Path.Combine(Path.GetDirectoryName(path),Guid.NewGuid().ToString("N")+".pdf");
            bool replace = File.Exists(path);
            try
            {
                var settings = core.Environment.CreatePrintSettings();
                if (image)
                {
                    if (await PrepareImage(source)) settings.Orientation = CoreWebView2PrintOrientation.Landscape;
                }
                else
                {
                    if (new FileInfo(source).Length > Limit) throw new IOException("8 MB を超えるファイルは変換できません。");
                    Encoding encoding;
                    string text = DecodeSource(File.ReadAllBytes(source),out encoding);
                    string script = "document.getElementById('printText').textContent=" + json.Serialize(text) + ";true";
                    if (await core.ExecuteScriptAsync(script)!="true") throw new IOException("本文を読み込めませんでした。");
                }
                settings.PageWidth = 210 / 25.4;
                settings.PageHeight = 297 / 25.4;
                settings.MarginTop = settings.MarginBottom = settings.MarginLeft = settings.MarginRight = 16 / 25.4;
                if (!await core.PrintToPdfAsync(temp,settings))
                    throw new IOException("PDFを作成できませんでした。");
                if (replace) File.Replace(temp,path,null);
                else File.Move(temp,path);
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
        }

        async void ExportFilePdf(int id)
        {
            try
            {
                string source = CheckedItem(id,false);
                bool text = String.Equals(Path.GetExtension(source),".txt",StringComparison.OrdinalIgnoreCase);
                bool image = IsLocalImage(new Uri(source));
                bool word = !text && !image && OfficePdf.IsWord(source);
                using (var dialog = new SaveFileDialog {
                    Title = image ? "画像をPDFに保存" : text ? "保存済みのテキストをPDFに保存" : word ? "Word文書全体をPDFに保存" : "保存時のアクティブシートをPDFに保存",
                    InitialDirectory = Path.GetDirectoryName(source), Filter = "PDF (*.pdf)|*.pdf",
                    FileName = Path.GetFileNameWithoutExtension(source)+".pdf", DefaultExt="pdf",
                    OverwritePrompt=true, RestoreDirectory=true })
                {
                    if (dialog.ShowDialog(this)!=DialogResult.OK) { Send(new { action="cancel" }); return; }
                    string path = dialog.FileName;
                    if (!String.Equals(Path.GetExtension(path),".pdf",StringComparison.OrdinalIgnoreCase))
                        throw new IOException("拡張子は .pdf を指定してください。");
                    Send(new { action="exporting" });
                    if (text || image) await PrintFilePdf(source,path,image);
                    else await OfficePdf.Export(source,path);
                    if (!IsDisposed) Send(new { action="exported", path });
                }
            }
            catch (Exception error)
            {
                if (IsDisposed) return;
                MessageBox.Show(this,error.GetBaseException().Message,"PDFに変換できませんでした",MessageBoxButtons.OK,MessageBoxIcon.Warning);
                Send(new { action="cancel" });
            }
        }

        void DeleteItem(int id, bool folder, int[] dirty)
        {
            string path = CheckedItem(id,folder);
            string prefix = path + "\\";
            Func<string,bool> affected = p => p != null && (p.Equals(path,StringComparison.OrdinalIgnoreCase) ||
                (folder && p.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)));
            var opened = documents.Where(p => affected(p.Value.Path)).Select(p => p.Key).ToArray();
            string kind = folder ? "フォルダ" : "ファイル";
            string warning = opened.Any(dirty.Contains) ? "\n未保存の変更も失われます。" : "";
            if (MessageBox.Show(this, (folder ? "このフォルダと中のファイル・サブフォルダをすべて削除しますか？" :
                "このファイルを削除しますか？") + "\n\n" + path + "\n" + warning +
                "\n共有フォルダなど、ごみ箱を使えない場所では完全に削除されます。",
                kind + "の削除", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            {
                Send(new { action = "cancel" });
                return;
            }
            CheckedItem(id,folder);
            if (folder) FileSystem.DeleteDirectory(path, UIOption.OnlyErrorDialogs,
                RecycleOption.SendToRecycleBin, UICancelOption.ThrowException);
            else FileSystem.DeleteFile(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin,
                UICancelOption.ThrowException);
            foreach (var item in items.Where(p => affected(p.Value)).ToArray())
            {
                items.Remove(item.Key);
                ids.Remove(item.Value);
            }
            foreach (int document in opened) documents.Remove(document);
            Send(new { action = "deleted", opened });
        }

        void RenameItem(int id, string name)
        {
            if (id == 0) throw new IOException("作業フォルダの名前は変更できません。");
            string old = items[id], path = ChildPath(Path.GetDirectoryName(old), name);
            bool folder = Directory.Exists(old);
            if (folder) Directory.Move(old, path);
            else File.Move(old, path);
            Send(new { action = "renamed", changes = TrackMove(old,path,folder) });
        }

        Dictionary<string,string> TrackMove(string old, string path, bool folder)
        {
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
            return changes;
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
                    case "delete": DeleteItem(id,(bool)msg["folder"],json.ConvertToType<int[]>(msg["dirty"])); break;
                    case "mkdir": CreateFolder(id,(string)msg["name"]); break;
                    case "paste": PasteFiles(id); break;
                    case "moveFile":
                        int parent = (int)msg["parent"];
                        bool moved = TransferFile(CheckedItem(id,false),parent==0 ? root : CheckedItem(parent,true),true);
                        Send(new { action="moveDone", moved });
                        break;
                    case "cut": CutFile(id); break;
                    case "embedWorkbook": EmbedWorkbook(id); break;
                    case "copy":
                        Clipboard.SetFileDropList(new System.Collections.Specialized.StringCollection { CheckedItem(id,false) });
                        Send(new { action = "copied" });
                        break;
                    case "duplicate":
                        string source = CheckedItem(id,false);
                        File.Copy(source,ChildPath(Path.GetDirectoryName(source),(string)msg["name"]),false);
                        Send(new { action = "created" });
                        break;
                    case "workbook": OpenOfficeFile(id,(bool)msg["builtin"]); break;
                    case "word": OpenOfficeFile(id,false,true); break;
                    case "officePdf": ExportFilePdf(id); break;
                    case "openBrowserFile": OpenBrowserFile(id); break;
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
                    case "cancelExit": ResumeClose = null; break;
                    case "exit": allowClose = true; Close(); if (ResumeClose != null) ResumeClose(); break;
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(this,ex.GetBaseException().Message,"フォルダ編集",MessageBoxButtons.OK,MessageBoxIcon.Warning);
                Send(new { action = "cancel" });
            }
        }
    }
}

