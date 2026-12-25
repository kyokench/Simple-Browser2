using System;
using System.Drawing;
using System.Drawing.Printing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

sealed partial class Browser
{
    readonly Button screenshotButton = MakeButton("", "スクリーンショットの貼り付け・保存・印刷");

    void DrawCamera(object sender, PaintEventArgs e)
    {
        var g = e.Graphics;
        var state = g.Save();
        g.TranslateTransform(screenshotButton.Width / 2f, screenshotButton.Height / 2f);
        const float cameraScale = 0.8f;
        g.ScaleTransform(cameraScale * g.DpiX / 96f, cameraScale * g.DpiY / 96f);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using (var pen = new Pen(Color.FromArgb(14, 103, 113), 1.6f))
        {
            pen.LineJoin = System.Drawing.Drawing2D.LineJoin.Round;
            g.DrawPolygon(pen, new[] { new Point(-10,-5), new Point(-5,-5), new Point(-3,-8),
                new Point(3,-8), new Point(5,-5), new Point(10,-5), new Point(10,7), new Point(-10,7) });
            g.DrawEllipse(pen, -4,-3,8,8);
            g.FillEllipse(pen.Brush, 6,-3,2,2);
        }
        g.Restore(state);
    }

    void ShowScreenshots()
    {
        var window = Application.OpenForms.OfType<ScreenshotWindow>().FirstOrDefault();
        if (window == null)
        {
            window = new ScreenshotWindow { Icon = Icon };
            window.Show();
        }
        if (window.WindowState == FormWindowState.Minimized) window.WindowState = FormWindowState.Normal;
        window.Activate();
    }

    sealed class ScreenshotWindow : Form
    {
        internal sealed class Shot
        {
            public string FilePath;
            public string Name;
            public bool Saved;
            public override string ToString() { return (Saved ? "✓  " : "") + Name; }
            public Bitmap Load()
            {
                using (var image = Image.FromFile(FilePath)) return new Bitmap(image);
            }
            public void Store(Bitmap image)
            {
                string temp = FilePath + ".tmp-" + Guid.NewGuid().ToString("N");
                try
                {
                    image.Save(temp, System.Drawing.Imaging.ImageFormat.Png);
                    if (File.Exists(FilePath)) File.Replace(temp, FilePath, null);
                    else File.Move(temp, FilePath);
                    Saved = false;
                }
                finally { if (File.Exists(temp)) File.Delete(temp); }
            }
        }

        readonly string folder = Path.Combine(Environment.GetEnvironmentVariable("LOCALAPPDATA") ??
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"SimpleBrowser","Screenshots");

        void RestoreShots()
        {
            try
            {
                Directory.CreateDirectory(folder);
                foreach (var path in Directory.GetFiles(folder,"*.png").OrderBy(p=>p))
                {
                    string file = Path.GetFileName(path);
                    Guid id;
                    if (file.Length <= 53 || file[19]!='_' || file[52]!='_' ||
                        !Guid.TryParseExact(file.Substring(20,32),"N",out id)) continue;
                    list.Items.Add(new Shot { FilePath = path, Name = file.Substring(53) });
                }
                number = list.Items.Count;
                if (number > 0) list.SelectedIndex = number-1;
            }
            catch (Exception ex) { info.Text = "  画像一覧を読み込めませんでした。 " + ex.Message; }
        }

        enum Tool { View, Crop, Gray, Frame }
        Tool tool;
        Button[] tools;
        Button undo;
        Shot current;
        Point start, end;
        bool dragging;
        sealed class Change { public Shot Item; public Bitmap Previous; }
        readonly System.Collections.Generic.List<Change> history = new System.Collections.Generic.List<Change>();

        void SetTool(Tool value)
        {
            CancelDrag();
            tool = value;
            for (int i=0; i<tools.Length; i++)
            {
                var button = tools[i];
                button.BackColor = (int)value == i ? Color.FromArgb(208,230,249) : SystemColors.Control;
                button.FlatStyle = FlatStyle.Flat;
                button.FlatAppearance.BorderColor = (int)value == i ? Color.SteelBlue : SystemColors.Control;
            }
            preview.Cursor = tool == Tool.View ? Cursors.Default : Cursors.Cross;
            if (tool != Tool.View) info.Text = "  画像上でドラッグして範囲を指定してください。Esc で終了、Ctrl＋Z で元に戻せます。";
        }

        void CancelDrag()
        {
            dragging = false;
            preview.Capture = false;
            preview.Invalidate();
        }

        Rectangle DisplayBounds()
        {
            var image = preview.Image;
            float scale = Math.Min((float)preview.ClientSize.Width/image.Width,(float)preview.ClientSize.Height/image.Height);
            int width = Math.Max(1,(int)(image.Width*scale)), height = Math.Max(1,(int)(image.Height*scale));
            return new Rectangle((preview.ClientSize.Width-width)/2,(preview.ClientSize.Height-height)/2,width,height);
        }

        Rectangle DragBounds()
        {
            return Rectangle.Intersect(DisplayBounds(),Rectangle.FromLTRB(Math.Min(start.X,end.X),Math.Min(start.Y,end.Y),
                Math.Max(start.X,end.X),Math.Max(start.Y,end.Y)));
        }

        static Rectangle Pixels(Rectangle area, Rectangle display, Size image)
        {
            double sx = (double)image.Width/display.Width, sy = (double)image.Height/display.Height;
            return Rectangle.FromLTRB((int)Math.Floor((area.Left-display.Left)*sx),(int)Math.Floor((area.Top-display.Top)*sy),
                Math.Min(image.Width,(int)Math.Ceiling((area.Right-display.Left)*sx)),
                Math.Min(image.Height,(int)Math.Ceiling((area.Bottom-display.Top)*sy)));
        }

        static void DrawMark(Graphics g, Rectangle r, Tool mode, int width)
        {
            if (mode == Tool.Gray) g.FillRectangle(Brushes.Gray,r);
            else if (mode == Tool.Frame)
            {
                width = Math.Min(width,Math.Min(r.Width,r.Height));
                g.FillRectangle(Brushes.Red,r.Left,r.Top,r.Width,width);
                g.FillRectangle(Brushes.Red,r.Left,r.Bottom-width,r.Width,width);
                g.FillRectangle(Brushes.Red,r.Left,r.Top,width,r.Height);
                g.FillRectangle(Brushes.Red,r.Right-width,r.Top,width,r.Height);
            }
        }

        void EnableEditing()
        {
            preview.MouseDown += (s,e) => {
                if (tool == Tool.View || e.Button != MouseButtons.Left || preview.Image == null ||
                    list.SelectedItems.Count != 1 || !DisplayBounds().Contains(e.Location)) return;
                start = end = e.Location;
                dragging = true;
                preview.Capture = true;
            };
            preview.MouseMove += (s,e) => { if (dragging) { end = e.Location; preview.Invalidate(); } };
            preview.MouseCaptureChanged += delegate { if (dragging && !preview.Capture) CancelDrag(); };
            preview.Resize += delegate { if (dragging) CancelDrag(); };
            preview.Paint += (s,e) => {
                if (!dragging) return;
                var r = DragBounds();
                if (r.Width < 1 || r.Height < 1) return;
                if (tool == Tool.Crop)
                {
                    using (var shade = new SolidBrush(Color.FromArgb(110,Color.Black)))
                    using (var outside = new Region(DisplayBounds()))
                    {
                        outside.Exclude(r);
                        e.Graphics.FillRegion(shade,outside);
                    }
                    e.Graphics.DrawRectangle(Pens.White,r);
                }
                else DrawMark(e.Graphics,r,tool,Math.Max(1,(int)Math.Round(4.0*DisplayBounds().Width/preview.Image.Width)));
            };
            preview.MouseUp += (s,e) => {
                if (!dragging || e.Button != MouseButtons.Left) return;
                end = e.Location;
                var r = DragBounds();
                CancelDrag();
                if (r.Width < 2 || r.Height < 2) return;
                ApplyEdit(Pixels(r,DisplayBounds(),preview.Image.Size));
            };
        }

        void ApplyEdit(Rectangle r)
        {
            var original = (Bitmap)preview.Image;
            Bitmap next = null;
            try
            {
                next = tool == Tool.Crop ? original.Clone(r,System.Drawing.Imaging.PixelFormat.Format32bppArgb) : new Bitmap(original);
                if (tool != Tool.Crop)
                    using (var g = Graphics.FromImage(next)) DrawMark(g,r,tool,4);
                current.Store(next);
                history.Add(new Change { Item = current, Previous = original });
                preview.Image = next;
                next = null;
                while (history.Count > 1 && (history.Count > 15 ||
                    history.Sum(c=>(long)c.Previous.Width*c.Previous.Height*4) > 128L*1024*1024))
                {
                    history[0].Previous.Dispose();
                    history.RemoveAt(0);
                }
                if (tool == Tool.Crop) SetTool(Tool.View);
                RefreshPreview();
            }
            catch (Exception ex) { MessageBox.Show(this,ex.Message,"編集を保存できませんでした"); }
            finally { if (next != null) next.Dispose(); }
        }

        void UndoEdit()
        {
            if (!undo.Enabled) return;
            CancelDrag();
            var change = history.Last(c=>c.Item == current);
            try { current.Store(change.Previous); }
            catch (Exception ex) { MessageBox.Show(this,ex.Message,"元に戻せませんでした"); return; }
            var old = preview.Image;
            preview.Image = change.Previous;
            history.Remove(change);
            old.Dispose();
            RefreshPreview();
        }

        internal readonly ListBox list = new ListBox { Dock = DockStyle.Left, Width = 245,
            SelectionMode = SelectionMode.MultiExtended, IntegralHeight = false, BorderStyle = BorderStyle.None,
            HorizontalScrollbar = true, AccessibleName = "画像一覧" };
        readonly PictureBox preview = new PictureBox { Dock = DockStyle.Fill, BackColor = Color.FromArgb(231,236,242),
            SizeMode = PictureBoxSizeMode.Zoom, AccessibleName = "画像プレビュー" };
        readonly Label info = new Label { Dock = DockStyle.Bottom, Height = 36, TextAlign = ContentAlignment.MiddleLeft };
        readonly Button save, print, remove, copy;
        int number;

        public ScreenshotWindow()
        {
            Text = "スクリーンショット";
            var font = new Font("Meiryo UI", 10);
            Font = font;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(1060,700);
            MinimumSize = new Size(800,420);
            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(6) };
            Func<string,Action,Button> add = (caption, action) => {
                var button = new Button { Text = caption, AutoSize = true, Padding = new Padding(6,4,6,4) };
                button.Click += delegate { action(); };
                bar.Controls.Add(button);
                return button;
            };
            add("貼り付け  Ctrl+V", PasteImages);
            copy = add("コピー  Ctrl+C", CopyImage);
            copy.AccessibleName = "選択画像をクリップボードにコピー";
            add("すべて選択", SelectAllImages);
            save = add("保存  Ctrl+S", SaveImages);
            print = add("印刷プレビュー  Ctrl+P", PrintImages);
            remove = add("一覧から削除", RemoveImages);
            bar.SetFlowBreak(remove,true);
            tools = new[] { add("表示",()=>SetTool(Tool.View)), add("範囲切り取り",()=>SetTool(Tool.Crop)),
                add("■ グレー塗りつぶし",()=>SetTool(Tool.Gray)), add("□ 赤枠",()=>SetTool(Tool.Frame)) };
            tools[3].ForeColor = Color.Firebrick;
            undo = add("元に戻す  Ctrl+Z",UndoEdit);
            EnableEditing();
            Controls.Add(preview);
            Controls.Add(list);
            Controls.Add(info);
            Controls.Add(bar);
            list.SelectedIndexChanged += delegate { RefreshPreview(); };
            preview.DoubleClick += delegate {
                if (tool != Tool.View) return;
                WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
            };

            Disposed += delegate {
                if (preview.Image != null) preview.Image.Dispose();
                foreach (var change in history) change.Previous.Dispose();
                font.Dispose();
            };
            RefreshPreview();
            RestoreShots();
        }
        protected override bool ProcessCmdKey(ref Message msg, Keys keys)
        {
            switch (keys)
            {
                case Keys.Control | Keys.C: CopyImage(); return true;
                case Keys.Control | Keys.V: PasteImages(); return true;
                case Keys.Control | Keys.A: SelectAllImages(); return true;
                case Keys.Control | Keys.S: SaveImages(); return true;
                case Keys.Control | Keys.P: PrintImages(); return true;
                case Keys.Escape: SetTool(Tool.View); RefreshPreview(); return true;
                case Keys.Control | Keys.Z: UndoEdit(); return true;
                case Keys.Delete: RemoveImages(); return true;
            }
            return base.ProcessCmdKey(ref msg, keys);
        }

        void RefreshPreview()
        {
            var shot = list.SelectedItem as Shot;
            CancelDrag();
            if (shot != current)
            {
                var old = preview.Image;
                preview.Image = null;
                if (old != null) old.Dispose();
                current = shot;
                if (shot != null)
                {
                    try { preview.Image = shot.Load(); }
                    catch (Exception) { preview.Image = null; }
                }
            }
            bool single = preview.Image != null && list.SelectedItems.Count == 1;
            foreach (var button in tools) button.Enabled = single;
            copy.Enabled = single;
            undo.Enabled = single && history.Any(c=>c.Item == current);
            remove.Enabled = shot != null;
            save.Enabled = print.Enabled = preview.Image != null;
            SetTool(single ? tool : Tool.View);
            list.Invalidate();
            if (shot == null) info.Text = "  Ctrl+V で画像を追加します。画像はこのPCに自動保存されます。";
            else if (preview.Image == null) info.Text = "  画像を読み込めませんでした。一覧から削除できます。";
            else if (!single) info.Text = "  " + list.SelectedItems.Count + " 枚選択中  ｜  編集するには画像を1枚だけ選択してください。";
            else if (tool == Tool.View) info.Text = string.Format("  全 {0} 枚   ｜   {1} × {2} px   ｜   このPCに自動保存   ｜   画像をダブルクリックで最大化",
                list.Items.Count,preview.Image.Width,preview.Image.Height);
        }
        void SelectAllImages()
        {
            for (int i = 0; i < list.Items.Count; i++) list.SetSelected(i,true);
        }

        void CopyImage()
        {
            if (!copy.Enabled || preview.Image == null) return;
            try
            {
                Clipboard.SetImage(preview.Image);
                info.Text = "  表示中の画像をクリップボードにコピーしました。";
            }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                info.Text = "  コピーできませんでした。もう一度お試しください。";
            }
        }

        void PasteImages()
        {
            try { Import(Clipboard.GetDataObject()); }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "貼り付けできませんでした"); }
        }

        internal void Import(IDataObject data)
        {
            int start = list.Items.Count, failed = 0;
            if (data != null && data.GetDataPresent(DataFormats.FileDrop))
            {
                foreach (string path in (string[])data.GetData(DataFormats.FileDrop))
                {
                    try
                    {
                        using (var image = Image.FromFile(path))
                            AddImage(image, Path.GetFileNameWithoutExtension(path));
                    }
                    catch (Exception) { failed++; }
                }
            }
            else if (data != null && data.GetDataPresent(DataFormats.Bitmap))
            {
                using (var image = data.GetData(DataFormats.Bitmap) as Image)
                    if (image != null) AddImage(image, "スクリーンショット_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));
            }
            if (list.Items.Count > start)
            {
                list.ClearSelected();
                for (int i = start; i < list.Items.Count; i++) list.SetSelected(i,true);
                list.TopIndex = start;
            }
            if (failed > 0) info.Text = "  読み込めなかったファイルが " + failed + " 件あります。PNG、JPEG、BMP などをお試しください。";
            else if (list.Items.Count == start) info.Text = "  クリップボードに画像がありません。画像をコピーしてから貼り付けてください。";
        }

        void AddImage(Image image, string name)
        {
            Directory.CreateDirectory(folder);
            string label = name.Substring(0,Math.Min(64,name.Length)) + "_" + (++number).ToString("D2") + ".png";
            var shot = new Shot { Name = label, FilePath = Path.Combine(folder,
                DateTime.UtcNow.Ticks.ToString("D19") + "_" + Guid.NewGuid().ToString("N") + "_" + label) };
            using (var copy = new Bitmap(image)) shot.Store(copy);
            list.Items.Add(shot);
        }

        void RemoveImages()
        {
            var items = list.SelectedItems.Cast<Shot>().ToArray();
            if (items.Length == 0) return;
            if (MessageBox.Show(this,items.Length + " 枚を一覧と自動保存先から削除しますか？\n元ファイルと書き出した画像は残ります。",
                Text,MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            int index = list.SelectedIndex;
            list.ClearSelected();
            foreach (var item in items)
            {
                try { File.Delete(item.FilePath); }
                catch (Exception ex) { MessageBox.Show(this,ex.Message,"削除できませんでした"); continue; }
                foreach (var edit in history.Where(c=>c.Item == item).ToArray())
                {
                    history.Remove(edit);
                    edit.Previous.Dispose();
                }
                list.Items.Remove(item);
            }
            if (list.Items.Count > 0) list.SelectedIndex = Math.Min(index,list.Items.Count-1);
            RefreshPreview();
        }
        internal static void WritePng(Shot item, string path, bool overwrite)
        {
            string folder = Path.GetDirectoryName(path);
            string temp = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.Copy(item.FilePath,temp);
                if (overwrite && File.Exists(path)) File.Replace(temp,path,null);
                else
                {
                    var target = path;
                    int n = 1;
                    while (File.Exists(target))
                        target = Path.Combine(folder,Path.GetFileNameWithoutExtension(path) + " (" + n++ + ").png");
                    File.Move(temp,target);
                }
                item.Saved = true;
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        void SaveImages()
        {
            var items = list.SelectedItems.Cast<Shot>().ToArray();
            if (items.Length == 0) return;
            int count = 0;
            try
            {
                if (items.Length == 1)
                {
                    using (var dialog = new SaveFileDialog { FileName = items[0].Name, Filter = "PNG 画像|*.png", DefaultExt = "png" })
                    {
                        if (dialog.ShowDialog(this) != DialogResult.OK) return;
                        WritePng(items[0], dialog.FileName, true);
                        count++;
                    }
                }
                else
                {
                    string folder = PickFolder(Handle, "画像の保存先", "ここに保存");
                    if (folder == null) return;
                    foreach (var item in items) { WritePng(item,Path.Combine(folder,item.Name),false); count++; }
                }
                info.Text = "  " + count + " 枚を PNG 形式で保存しました。";
            }
            catch (Exception ex) { MessageBox.Show(this,ex.Message,count + " 枚保存後にエラーが発生しました"); }
            finally { list.Invalidate(); }
        }

        internal static PrintDocument CreatePrintJob(Shot[] items)
        {
            var job = new PrintDocument { DocumentName = "スクリーンショット" };
            job.DefaultPageSettings.Margins = new Margins(50,50,50,50);
            int page = 0;
            job.BeginPrint += delegate { page = 0; };
            job.PrintPage += (s,e) => {
                using (var image = items[page++].Load())
                {
                var r = e.MarginBounds;
                float scale = Math.Min((float)r.Width/image.Width, (float)r.Height/image.Height);
                float w = image.Width*scale, h = image.Height*scale;
                e.Graphics.DrawImage(image,r.X+(r.Width-w)/2,r.Y+(r.Height-h)/2,w,h);
                }
                e.HasMorePages = page < items.Length;
            };
            return job;
        }

        void PrintImages()
        {
            var items = list.SelectedItems.Cast<Shot>().ToArray();
            if (items.Length == 0) return;
            try
            {
                using (var job = CreatePrintJob(items))
                using (var window = new Form { Text = "印刷プレビュー", Width = 920, Height = 760, StartPosition = FormStartPosition.CenterParent, Font = Font })
                using (var dialog = new PrintDialog { Document = job, UseEXDialog = true })
                {
                    if (!job.PrinterSettings.IsValid) throw new InvalidOperationException("使用可能なプリンターがありません。");
                    var view = new PrintPreviewControl { Dock = DockStyle.Fill, Document = job, UseAntiAlias = true };
                    var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(6) };
                    var prev = new Button { Text = "前へ", AutoSize = true };
                    var next = new Button { Text = "次へ", AutoSize = true };
                    var label = new Label { AutoSize = true, Padding = new Padding(6) };
                    var landscape = new CheckBox { Text = "横向き", AutoSize = true, Checked = job.DefaultPageSettings.Landscape };
                    var run = new Button { Text = "印刷…", AutoSize = true };
                    Action update = delegate {
                        prev.Enabled = view.StartPage > 0;
                        next.Enabled = view.StartPage < items.Length-1;
                        label.Text = (view.StartPage+1) + " / " + items.Length;
                    };
                    prev.Click += delegate { if (view.StartPage > 0) view.StartPage--; };
                    next.Click += delegate { if (view.StartPage < items.Length-1) view.StartPage++; };
                    view.StartPageChanged += delegate { update(); };
                    landscape.CheckedChanged += delegate { job.DefaultPageSettings.Landscape = landscape.Checked; view.InvalidatePreview(); };
                    run.Click += delegate {
                        try
                        {
                            if (dialog.ShowDialog(window) != DialogResult.OK) return;
                            job.Print();
                            window.Close();
                        }
                        catch (Exception ex) { MessageBox.Show(window,ex.Message,"印刷できませんでした"); }
                    };
                    update();
                    bar.Controls.AddRange(new Control[] {prev,label,next,landscape,run});
                    window.Controls.Add(view);
                    window.Controls.Add(bar);
                    window.ShowDialog(this);
                }
            }
            catch (Exception ex) { MessageBox.Show(this,ex.Message,"プレビューを表示できませんでした"); }
        }
    }
}
