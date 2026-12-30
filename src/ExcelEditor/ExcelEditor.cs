using System;
using System.Drawing;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.IO;
using System.Linq;
using System.Globalization;
using System.Windows.Forms;
using ClosedXML.Excel;

sealed class ExcelEditor : Form
{
    const string Filter = "Excel ブック (*.xlsx)|*.xlsx";
    readonly XLWorkbook book;
    IXLWorksheet sheet;
    string path;
    byte[] original;
    bool dirty, switching, editing, fromDisk;
    readonly DataGridView grid = new DataGridView();
    readonly TabControl tabs = new TabControl();
    readonly TextBox formula = new TextBox();
    readonly Label address = new Label();
    readonly Label status = new Label();
    readonly ToolStrip tools = new ToolStrip();
    readonly Font bold;

    [STAThread]
    static void Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        try
        {
            string file = null;
            if (args.Length == 2 && args[0] == "--file")
            {
                file = Path.GetFullPath(args[1]);
                if (!String.Equals(Path.GetExtension(file), ".xlsx", StringComparison.OrdinalIgnoreCase))
                    throw new IOException("対応形式は .xlsx です。");
            }
            else if (args.Length > 0)
            {
                using (var dlg = new OpenFileDialog { Filter = Filter, Title = "Excelファイルを開いて編集" })
                {
                    if (dlg.ShowDialog() != DialogResult.OK) return;
                    file = dlg.FileName;
                }
            }
            using (var editor = new ExcelEditor(file)) Application.Run(editor);
        }
        catch (Exception ex) { MessageBox.Show(ex.GetBaseException().Message, "Excelエディター"); }
    }

    internal ExcelEditor(string file)
    {
        path = file;
        fromDisk = path != null;
        if (fromDisk)
        {
            original = File.ReadAllBytes(path);
            book = new XLWorkbook(new MemoryStream(original, false));
        }
        else
        {
            book = new XLWorkbook();
            book.AddWorksheet("Sheet1");
        }
        Font = new Font("Yu Gothic UI", 10);
        bold = new Font(Font, FontStyle.Bold);
        Disposed += delegate { foreach (var f in fonts.Values) f.Dispose(); bold.Dispose(); book.Dispose(); };
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        StartPosition = FormStartPosition.CenterScreen;
        var area = Screen.FromPoint(Cursor.Position).WorkingArea;
        ClientSize = new Size(Math.Min(1250, area.Width-40), Math.Min(830, area.Height-70));
        MinimumSize = new Size(700, 420);
        BackColor = Color.White;
        tools.GripStyle = ToolStripGripStyle.Hidden;
        tools.BackColor = Color.FromArgb(231,244,238);
        tools.Font = Font;
        tools.Padding = new Padding(8,6,8,6);
        ButtonFor("保存", delegate { SaveBook(false); });
        ButtonFor("名前を付けて保存", delegate { SaveBook(true); });
        ButtonFor("ヘッダー", EditHeader);
        tools.Items.Add(new ToolStripSeparator());
        ButtonFor("太字", delegate { bool b = !Current.Style.Font.Bold; FormatCells(s => s.Font.Bold = b); });
        ButtonFor("文字色", delegate { PickColor(false); });
        ButtonFor("背景色", delegate { PickColor(true); });
        ButtonFor("罫線", delegate { FormatCells(s => s.Border.OutsideBorder = XLBorderStyleValues.Thin); });
        ButtonFor("文字＋", delegate { ResizeText(1); });
        ButtonFor("文字－", delegate { ResizeText(-1); });
        tools.Items.Add(new ToolStripSeparator());
        ButtonFor("＋ シート", AddSheet);
        ButtonFor("シート削除", DeleteSheet);
        var fx = new Panel { Dock = DockStyle.Top, Height = 39, Padding = new Padding(6,5,8,4) };
        address.Dock = DockStyle.Left;
        address.Width = 105;
        address.ForeColor = Color.DarkGreen;
        address.Font = bold;
        address.TextAlign = ContentAlignment.MiddleCenter;
        formula.Dock = DockStyle.Fill;
        formula.AccessibleName = "値・数式";
        fx.Controls.Add(formula);
        fx.Controls.Add(address);
        formula.KeyDown += (o,e) => {
            if (e.KeyCode != Keys.Enter && e.KeyCode != Keys.Escape) return;
            e.SuppressKeyPress = true;
            if (e.KeyCode == Keys.Enter) CommitFormula();
            else ShowFormula();
            grid.Focus();
        };
        formula.Leave += delegate { if (!switching) CommitFormula(); };
        grid.Dock = DockStyle.Fill;
        grid.VirtualMode = true;
        grid.AllowUserToAddRows = grid.AllowUserToDeleteRows = false;
        grid.RowHeadersWidth = 68;
        grid.RowTemplate.Height = 26;
        grid.BackgroundColor = Color.White;
        grid.GridColor = Color.FromArgb(219,226,231);
        grid.BorderStyle = BorderStyle.None;
        grid.EnableHeadersVisualStyles = false;
        grid.ColumnHeadersDefaultCellStyle.BackColor = grid.RowHeadersDefaultCellStyle.BackColor = Color.FromArgb(239,244,247);
        grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(196,234,215);
        grid.DefaultCellStyle.SelectionForeColor = Color.Black;
        grid.ClipboardCopyMode = DataGridViewClipboardCopyMode.EnableWithoutHeaderText;
        grid.RowPostPaint += (o,e) => TextRenderer.DrawText(e.Graphics,(e.RowIndex+1).ToString(),Font,
            new Rectangle(e.RowBounds.Left,e.RowBounds.Top,grid.RowHeadersWidth-5,e.RowBounds.Height),
            Color.DimGray,TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
        grid.CellValueNeeded += Needed;
        grid.CellFormatting += FormatView;
        grid.CellPainting += (o,e) => {
            if (switching || e.RowIndex<0 || e.ColumnIndex<0) return;
            var b=sheet.Cell(e.RowIndex+1,e.ColumnIndex+1).Style.Border;
            if (b.LeftBorder==XLBorderStyleValues.None && b.TopBorder==XLBorderStyleValues.None &&
                b.RightBorder==XLBorderStyleValues.None && b.BottomBorder==XLBorderStyleValues.None) return;
            e.Paint(e.ClipBounds,DataGridViewPaintParts.All);
            var r=e.CellBounds;
            var p=Pens.DimGray;
            if(b.LeftBorder!=XLBorderStyleValues.None) e.Graphics.DrawLine(p,r.Left,r.Top,r.Left,r.Bottom-1);
            if(b.TopBorder!=XLBorderStyleValues.None) e.Graphics.DrawLine(p,r.Left,r.Top,r.Right-1,r.Top);
            if(b.RightBorder!=XLBorderStyleValues.None) e.Graphics.DrawLine(p,r.Right-1,r.Top,r.Right-1,r.Bottom-1);
            if(b.BottomBorder!=XLBorderStyleValues.None) e.Graphics.DrawLine(p,r.Left,r.Bottom-1,r.Right-1,r.Bottom-1);
            e.Handled=true;
        };
        grid.CellBeginEdit += delegate { editing = true; };
        grid.CellEndEdit += delegate { editing = false; RefreshCells(); };
        grid.CellValuePushed += (o,e) => Run(delegate { SetCell(sheet.Cell(e.RowIndex+1,e.ColumnIndex+1),Convert.ToString(e.Value)); });
        grid.CurrentCellChanged += delegate { if (!switching) ShowFormula(); };
        grid.KeyDown += GridKeys;
        tabs.Dock = DockStyle.Bottom;
        tabs.Height = 34;
        tabs.SelectedIndexChanged += delegate {
            if (!switching && tabs.SelectedTab != null) LoadSheet((IXLWorksheet)tabs.SelectedTab.Tag);
        };
        status.Dock = DockStyle.Bottom;
        status.Height = 30;
        status.BackColor = Color.FromArgb(23,100,76);
        status.ForeColor = Color.White;
        status.TextAlign = ContentAlignment.MiddleLeft;
        status.Padding = new Padding(10,0,0,0);
        Controls.AddRange(new Control[]{grid,fx,tools,tabs,status});
        BuildTabs(null);
        Title();
        FormClosing += (o,e) => {
            grid.EndEdit();
            if (formula.Focused) CommitFormula();
            if (!dirty) return;
            var result = MessageBox.Show(this,"変更を保存しますか？",Text,MessageBoxButtons.YesNoCancel);
            e.Cancel = result == DialogResult.Cancel || (result == DialogResult.Yes && !SaveBook(false));
        };
    }

    void Run(Action action)
    {
        try { action(); }
        catch (Exception ex) { MessageBox.Show(this,ex.GetBaseException().Message,"操作を完了できません"); }
    }
    void ButtonFor(string caption, Action action)
    {
        tools.Items.Add(caption,null,delegate { Run(delegate {
            grid.EndEdit();
            if (formula.Focused) CommitFormula();
            grid.Focus();
            action();
        }); });
    }
    static IXLHFItem[] HeaderParts(IXLWorksheet ws)
    {
        var h = ws.PageSetup.Header;
        return new[] { h.Left, h.Center, h.Right };
    }

    internal static string[] ReadHeader(IXLWorksheet ws, XLHFOccurrence page)
    {
        return HeaderParts(ws).Select(p => p.GetText(page) ?? "").ToArray();
    }

    internal static bool SetHeader(IXLWorksheet ws, XLHFOccurrence page, string[] values)
    {
        var parts = HeaderParts(ws);
        bool changed = false;
        for (int i=0; i<parts.Length; i++)
        {
            if ((parts[i].GetText(page) ?? "") == values[i]) continue;
            parts[i].Clear(page);
            if (values[i].Length > 0) parts[i].AddText(values[i],page);
            changed = true;
        }
        return changed;
    }

    // Ignore escaped ampersands and quoted font names when locating Excel size codes.
    static readonly Regex HeaderSizes = new Regex(@"&&|&""[^""]*""|&([0-9]{1,3})(?: (?=[0-9]))?");

    internal static string SizeHeader(string text,string size)
    {
        string plain = HeaderSizes.Replace(text,m=>m.Groups[1].Success ? "" : m.Value);
        if (plain.Length==0 || size=="標準") return plain;
        int points;
        if (!int.TryParse(size,out points) || points<1 || points>409)
            throw new ArgumentException("文字サイズは1～409の整数で指定してください。");
        return "&"+points+(plain[0]>='0' && plain[0]<='9' ? " " : "")+plain;
    }

    void EditHeader()
    {
        if (sheet.Protection.IsProtected) throw new IOException("保護シートのヘッダーは変更できません。");
        using (var dialog = new Form { Text="印刷ヘッダー  —  "+sheet.Name, Font=Font,
            StartPosition=FormStartPosition.CenterParent, ClientSize=new Size(740,335),
            FormBorderStyle=FormBorderStyle.FixedDialog, MaximizeBox=false, MinimizeBox=false })
        {
            var pages = new TabControl { Left=14, Top=12, Width=712, Height=162 };
            var fields = new Dictionary<XLHFOccurrence,Func<string>[]>();
            Dictionary<XLHFOccurrence,string[]> edits=null;
            var focused = new Dictionary<TabPage,TextBox>();
            Action<XLHFOccurrence,string> addPage = (kind,label) => {
                var page = new TabPage(label) { BackColor=Color.White };
                pages.TabPages.Add(page);
                var values = ReadHeader(sheet,kind);
                var boxes = new TextBox[3];
                var readers = new Func<string>[3];
                fields.Add(kind,readers);
                for (int i=0; i<3; i++)
                {
                    string original=values[i].Replace("\r\n","\n");
                    var sizes=HeaderSizes.Matches(original).Cast<Match>().Where(m=>m.Groups[1].Success).ToArray();
                    bool single=sizes.Length==1 && sizes[0].Index==0;
                    string initial=single ? sizes[0].Groups[1].Value : sizes.Length==0 ? "標準" : "既存";
                    string content=single ? original.Substring(sizes[0].Length) : original;
                    var box = new TextBox { Multiline=true, ScrollBars=ScrollBars.Vertical,
                        Left=10+i*230, Top=36, Width=222, Height=84, AcceptsReturn=true,
                        Text=content.Replace("\n","\r\n") };
                    var size=new ComboBox { Left=box.Left+110, Top=4, Width=82, MaxLength=3,
                        AccessibleName=new[]{"左","中央","右"}[i]+"の文字サイズ（pt）" };
                    size.Items.AddRange(new object[]{"標準","8","9","10","11","12","14","16","18","20","22","24","26","28","32","36","48","72"});
                    if (initial=="既存") size.Items.Insert(0,initial);
                    size.Text=initial;
                    readers[i]=delegate {
                        string text=box.Text.Replace("\r\n","\n");
                        if (size.Text==initial && text==content) return original;
                        if (size.Text==initial && !single) return text;
                        return SizeHeader(text,size.Text.Trim());
                    };
                    page.Controls.Add(size);
                    page.Controls.Add(new Label { Text="pt",AutoSize=true,Left=size.Right+3,Top=9 });
                    box.Enter += delegate { focused[page]=box; };
                    boxes[i]=box;
                    page.Controls.Add(new Label { Text=new[]{"左","中央","右"}[i],
                        AutoSize=true, Left=box.Left, Top=10 });
                    page.Controls.Add(box);
                }
                focused[page]=boxes[1];
            };
            bool split = sheet.PageSetup.DifferentOddEvenPagesOnHF;
            addPage(XLHFOccurrence.OddPages,split?"奇数ページ":"標準");
            if (split) addPage(XLHFOccurrence.EvenPages,"偶数ページ");
            if (sheet.PageSetup.DifferentFirstPageOnHF) addPage(XLHFOccurrence.FirstPage,"先頭ページ");
            dialog.Controls.Add(pages);
            string[] names={"ページ番号","総ページ数","日付","時刻","ファイル名","シート名"};
            for (int i=0; i<names.Length; i++)
            {
                string code="&"+"PNDTFA"[i];
                var button=new Button { Text=names[i], Left=14+i*119, Top=184, Width=114, Height=34 };
                button.Click += delegate {
                    var box=focused[pages.SelectedTab];
                    box.SelectedText=code;
                    box.Focus();
                };
                dialog.Controls.Add(button);
            }
            dialog.Controls.Add(new Label { Left=16, Top=230, Width=706, Height=46, UseMnemonic=false,
                Text="印刷時にページ上部に表示されます。&P はページ番号、&N は総ページ数です。\n「&」を文字として印刷するには「&&」と入力してください。" });
            var ok=new Button { Text="適用", Left=492, Top=282, Width=110, Height=36 };
            var cancel=new Button { Text="キャンセル", Left=612, Top=282, Width=110, Height=36,
                DialogResult=DialogResult.Cancel };
            dialog.CancelButton=cancel;
            dialog.Controls.AddRange(new Control[]{ok,cancel});
            ok.Click += delegate {
                try { edits=fields.ToDictionary(p=>p.Key,p=>p.Value.Select(read=>read()).ToArray()); }
                catch (ArgumentException ex) { MessageBox.Show(dialog,ex.Message); return; }
                foreach (var values in edits.Values)
                    if (values.Sum(v=>v.Length==0?0:v.Length+2)>255)
                    {
                        MessageBox.Show(dialog,"各ページのヘッダーは左・中央・右の指定コードを含めて255文字以内にしてください。");
                        return;
                    }
                dialog.DialogResult=DialogResult.OK;
            };
            if (dialog.ShowDialog(this)!=DialogResult.OK) return;
            foreach (var pair in edits)
                if (SetHeader(sheet,pair.Key,pair.Value)) Changed();
        }
    }

    void Title() { Text = (dirty ? "* " : "") + (path == null ? "新しいブック" : Path.GetFileName(path)) + "  —  Excelエディター"; }
    void Changed() { dirty = true; Title(); }
    IXLCell Current { get { return sheet.Cell(grid.CurrentCell.RowIndex+1,grid.CurrentCell.ColumnIndex+1); } }
    void BuildTabs(IXLWorksheet selected)
    {
        switching = true;
        tabs.TabPages.Clear();
        foreach (var ws in book.Worksheets.Where(w => w.Visibility == XLWorksheetVisibility.Visible))
        {
            var page = new TabPage(ws.Name) { Tag = ws };
            tabs.TabPages.Add(page);
            if (ws == selected) tabs.SelectedTab = page;
        }
        switching = false;
        if (tabs.TabCount == 0) throw new IOException("表示できるシートがありません。");
        LoadSheet((IXLWorksheet)tabs.SelectedTab.Tag);
    }
    void LoadSheet(IXLWorksheet ws)
    {
        switching = true;
        grid.SuspendLayout();
        grid.Columns.Clear();
        sheet = ws;
        int rows = ws.LastRowUsed() == null ? 0 : ws.LastRowUsed().RowNumber();
        int cols = ws.LastColumnUsed() == null ? 0 : ws.LastColumnUsed().ColumnNumber();
        int count = Math.Min(512,Math.Max(52,cols+5));
        for(int i=1;i<=count;i++)
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText=XLHelper.GetColumnLetterFromNumber(i),
                Width=Math.Max(60,Math.Min(420,(int)(ws.Column(i).Width*9+18))), SortMode=DataGridViewColumnSortMode.NotSortable });
        grid.RowCount = Math.Min(100000,Math.Max(2000,rows+100));
        grid.ReadOnly = ws.Protection.IsProtected;
        grid.CurrentCell = grid[0,0];
        grid.ResumeLayout();
        switching = false;
        formula.ReadOnly = grid.ReadOnly;
        status.Text = (grid.ReadOnly ? "保護シート（読み取り専用）  " : "") +
            (rows>100000 || cols>512 ? "表示範囲は先頭10万行・512列までです" : "セルをダブルクリックして編集   /   Ctrl+S 保存   /   Ctrl+Shift+S 別名保存");
        RefreshCells();
    }

    string Raw(IXLCell cell) { return cell.HasFormula ? "=" + cell.FormulaA1 : cell.Value.ToString(); }
    string shown = "";
    void ShowFormula()
    {
        if (grid.CurrentCell == null || switching) return;
        address.Text = Current.Address.ToString() + "    ƒx";
        try { shown = Raw(Current); }
        catch { shown = ""; }
        formula.Text = shown;
        shown = formula.Text;
    }
    void CommitFormula()
    {
        if (formula.ReadOnly || formula.Text == shown || grid.CurrentCell == null) return;
        Run(delegate { SetCell(Current,formula.Text); RefreshCells(); });
    }
    void RefreshCells() { grid.Invalidate(); ShowFormula(); }
    void Needed(object sender, DataGridViewCellValueEventArgs e)
    {
        if (switching || e.RowIndex < 0 || e.ColumnIndex < 0) return;
        var c = sheet.Cell(e.RowIndex+1,e.ColumnIndex+1);
        try
        {
            e.Value = editing && grid.CurrentCell != null && grid.CurrentCell.RowIndex == e.RowIndex &&
                grid.CurrentCell.ColumnIndex == e.ColumnIndex ? Raw(c) : c.GetFormattedString();
        }
        catch { e.Value = c.HasFormula ? "=" + c.FormulaA1 : "#ERROR"; }
    }
    readonly System.Collections.Generic.Dictionary<string,Font> fonts = new System.Collections.Generic.Dictionary<string,Font>();
    void FormatView(object sender,DataGridViewCellFormattingEventArgs e)
    {
        if (switching || e.RowIndex < 0 || e.ColumnIndex < 0) return;
        var s = sheet.Cell(e.RowIndex+1,e.ColumnIndex+1).Style;
        var f = s.Font;
        float size = (float)Math.Max(6,Math.Min(48,f.FontSize));
        string key = size.ToString() + "/" + f.Bold;
        Font font;
        if (!fonts.TryGetValue(key,out font))
            fonts[key] = font = new Font(Font.FontFamily,size,f.Bold ? FontStyle.Bold : FontStyle.Regular);
        e.CellStyle.Font = font;
        if (f.FontColor.ColorType == XLColorType.Color) e.CellStyle.ForeColor = f.FontColor.Color;
        if (s.Fill.PatternType == XLFillPatternValues.Solid && s.Fill.BackgroundColor.ColorType == XLColorType.Color)
            e.CellStyle.BackColor = s.Fill.BackgroundColor.Color;
    }
    internal static void SetValue(IXLCell c,string value)
    {
        double number;
        if (value.Length == 0) c.Clear(XLClearOptions.Contents);
        else if (value.StartsWith("=") && value.Length>1) c.FormulaA1 = value.Substring(1);
        else if (value.StartsWith("'")) c.Value = value.Substring(1);
        else if (c.Style.NumberFormat.Format != "@" && c.Style.NumberFormat.NumberFormatId != 49 &&
            !(value.Length>1 && value[0]=='0' && char.IsDigit(value[1])) && value.Count(char.IsDigit)<=15 &&
            double.TryParse(value,NumberStyles.Float,CultureInfo.CurrentCulture,out number) &&
            !double.IsInfinity(number) && !double.IsNaN(number)) c.Value = number;
        else c.Value = value;
    }
    void SetCell(IXLCell cell,string value)
    {
        if (grid.ReadOnly || Raw(cell)==value) return;
        SetValue(cell,value);
        Changed();
    }
    void FormatCells(Action<IXLStyle> change)
    {
        if (grid.ReadOnly) return;
        foreach (DataGridViewCell c in grid.SelectedCells)
        {
            change(sheet.Cell(c.RowIndex+1,c.ColumnIndex+1).Style);
            Changed();
        }
        RefreshCells();
    }
    void ResizeText(int delta)
    {
        FormatCells(s => s.Font.FontSize = Math.Min(48,Math.Max(6,s.Font.FontSize+delta)));
    }
    void PickColor(bool fill)
    {
        if (grid.ReadOnly) return;
        using (var dialog = new ColorDialog())
        {
            if (dialog.ShowDialog(this)!=DialogResult.OK) return;
            var color = XLColor.FromColor(dialog.Color);
            FormatCells(s => { if (fill) s.Fill.BackgroundColor = color; else s.Font.FontColor = color; });
        }
    }
    void GridKeys(object sender,KeyEventArgs e)
    {
        if (grid.ReadOnly || grid.IsCurrentCellInEditMode || grid.CurrentCell == null) return;
        if (e.KeyData == Keys.Delete)
        {
            e.SuppressKeyPress = true;
            Run(delegate {
                foreach (DataGridViewCell cell in grid.SelectedCells)
                    SetCell(sheet.Cell(cell.RowIndex+1,cell.ColumnIndex+1),"");
                RefreshCells();
            });
        }
        if (e.KeyData != (Keys.Control|Keys.V)) return;
        e.SuppressKeyPress = true;
        Run(delegate {
            if (!Clipboard.ContainsText()) return;
            var lines = Clipboard.GetText().Replace("\r\n","\n").TrimEnd('\n').Split('\n').Select(l=>l.Split('\t')).ToArray();
            int row = grid.CurrentCell.RowIndex, col = grid.CurrentCell.ColumnIndex;
            if (row+lines.Length>grid.RowCount || col+lines.Max(l=>l.Length)>grid.ColumnCount)
                throw new IOException("貼り付け範囲が表示範囲を超えています。");
            for(int r=0;r<lines.Length;r++)
                for(int c=0;c<lines[r].Length;c++) SetCell(sheet.Cell(row+r+1,col+c+1),lines[r][c]);
            RefreshCells();
        });
    }
    void AddSheet()
    {
        if (book.IsProtected) throw new IOException("ブックが保護されています。");
        int i=1;
        while(book.Worksheets.Any(ws=>string.Equals(ws.Name,"Sheet"+i,StringComparison.OrdinalIgnoreCase))) i++;
        var wsNew = book.AddWorksheet("Sheet"+i);
        Changed();
        BuildTabs(wsNew);
    }
    void DeleteSheet()
    {
        if (tabs.TabCount<=1 || book.IsProtected || grid.ReadOnly) return;
        if (MessageBox.Show(this,sheet.Name+" を削除しますか？ 元に戻せません。","シート削除",
            MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes) return;
        sheet.Delete();
        Changed();
        BuildTabs(null);
    }
    protected override bool ProcessCmdKey(ref Message msg,Keys key)
    {
        if (key==(Keys.Control|Keys.S) || key==(Keys.Control|Keys.Shift|Keys.S))
        {
            SaveBook((key & Keys.Shift)!=0);
            return true;
        }
        return base.ProcessCmdKey(ref msg,key);
    }
    internal static byte[] WriteBook(XLWorkbook wb,string target,byte[] previous)
    {
        var temp = Path.Combine(Path.GetDirectoryName(target),Guid.NewGuid().ToString("N")+".xlsx");
        try
        {
            // ClosedXML retains its last output as the source for subsequent saves.
            var buffer = new MemoryStream();
            wb.SaveAs(buffer);
            byte[] result = buffer.ToArray();
            File.WriteAllBytes(temp,result);
            using(var check = new XLWorkbook(new MemoryStream(result)))
                if(check.Worksheets.Count != wb.Worksheets.Count) throw new IOException("保存結果を確認できません。");
            if (previous == null) File.Move(temp,target);
            else
            {
                if (!File.ReadAllBytes(target).SequenceEqual(previous))
                    throw new IOException("元ファイルが変更されました。別の名前で保存してください。");
                File.Replace(temp,target,null);
            }
            return result;
        }
        finally { if(File.Exists(temp)) File.Delete(temp); }
    }
    bool SaveBook(bool choose)
    {
        if (!grid.EndEdit()) return false;
        if (formula.Focused) CommitFormula();
        string target = path;
        try
        {
            if (choose || path == null || fromDisk)
            {
                using (var dlg = new SaveFileDialog { Filter=Filter,DefaultExt="xlsx",OverwritePrompt=true,
                    Title="名前を付けて保存",FileName=path==null ? "新しいブック.xlsx" :
                    Path.GetFileNameWithoutExtension(path)+(fromDisk ? "_編集" : "")+".xlsx" })
                {
                    if(path!=null) dlg.InitialDirectory=Path.GetDirectoryName(path);
                    if(dlg.ShowDialog(this)!=DialogResult.OK) return false;
                    target=dlg.FileName;
                }
            }
            if (!string.Equals(Path.GetExtension(target),".xlsx",StringComparison.OrdinalIgnoreCase))
                throw new IOException("拡張子は .xlsx を指定してください。");
            bool same=string.Equals(target,path,StringComparison.OrdinalIgnoreCase);
            if (same && fromDisk && MessageBox.Show(this,"グラフや一部の書式が失われる可能性があります。元のブックを上書きしますか？",
                "上書きの確認",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes) return false;
            var previous=same ? original : File.Exists(target) ? File.ReadAllBytes(target) : null;
            UseWaitCursor=true;
            original=WriteBook(book,target,previous);
            path=target;
            fromDisk=dirty=false;
            Title();
            status.Text="保存しました   "+path;
            return true;
        }
        catch(Exception ex) { MessageBox.Show(this,ex.GetBaseException().Message,"保存できません"); return false; }
        finally { UseWaitCursor=false; }
    }
}

