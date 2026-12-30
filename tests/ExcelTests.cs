using System;
using System.IO;
using ClosedXML.Excel;
class ExcelTests
{
    [STAThread]
    static int Main()
    {
        string path = Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".xlsx");
        try
        {
            using (var editor = new ExcelEditor(null)) { }
            using (var wb = new XLWorkbook())
            {
                var s = wb.AddWorksheet("売上");
                wb.AddWorksheet("一覧");
                s.PageSetup.DifferentFirstPageOnHF=true;
                s.PageSetup.DifferentOddEvenPagesOnHF=true;
                s.PageSetup.Footer.Center.AddText("社内用",XLHFOccurrence.OddPages);
                ExcelEditor.SetHeader(s,XLHFOccurrence.OddPages,new[]{"売上","&A","&P / &N"});
                ExcelEditor.SetHeader(s,XLHFOccurrence.FirstPage,new[]{"","表紙",""});
                ExcelEditor.SetHeader(s,XLHFOccurrence.EvenPages,new[]{"&D","",""});
                ExcelEditor.SetValue(s.Cell("A1"),"0012");
                ExcelEditor.SetValue(s.Cell("A2"),"100");
                ExcelEditor.SetValue(s.Cell("A3"),"200");
                ExcelEditor.SetValue(s.Cell("A4"),"=SUM(A2:A3)");
                s.Cell("A4").Style.Font.Bold=true;
                if(s.Cell("A4").GetDouble()!=300) throw new Exception("formula");
                byte[] first = ExcelEditor.WriteBook(wb,path,null);
                ExcelEditor.SetValue(s.Cell("A2"),"150");
                ExcelEditor.WriteBook(wb,path,first);
                try { ExcelEditor.WriteBook(wb,path,first); throw new Exception("conflict"); }
                catch(IOException) { }
            }
            using(var editor = new ExcelEditor(path))
            {
                var flags=System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
                var type=typeof(ExcelEditor);
                var grid=(System.Windows.Forms.DataGridView)type.GetField("grid",flags).GetValue(editor);
                var live=(XLWorkbook)type.GetField("book",flags).GetValue(editor);
                var original=ExcelEditor.ReadHeader(live.Worksheet(1),XLHFOccurrence.OddPages);
                if(original[0]!="売上"||original[1]!="&A"||original[2]!="&P / &N") throw new Exception("header read");
                if(ExcelEditor.SizeHeader("&12&\"Arial,Regular\"&&15","18")!="&18&\"Arial,Regular\"&&15" ||
                    ExcelEditor.SizeHeader("2026年度","14")!="&14 2026年度" ||
                    ExcelEditor.SizeHeader("&16月報","標準")!="月報") throw new Exception("size code");
                ExcelEditor.SetHeader(live.Worksheet(1),XLHFOccurrence.OddPages,new[]{"",ExcelEditor.SizeHeader("月報","18"),ExcelEditor.SizeHeader("&P / &N","10")});
                grid[0,1].Value="300";
                if(live.Worksheet(1).Cell("A4").GetDouble()!=500) throw new Exception("grid edit");
                type.GetMethod("AddSheet",flags).Invoke(editor,null);
                grid[1,1].Value="日本語";
                if(live.Worksheet(3).Cell("B2").GetString()!="日本語") throw new Exception("sheet");
                string copy=Path.ChangeExtension(path,"copy.xlsx");
                try
                {
                    ExcelEditor.WriteBook(live,copy,null);
                    using(var check=new XLWorkbook(copy))
                    {
                        var ws=check.Worksheet(1);
                        var h=ExcelEditor.ReadHeader(ws,XLHFOccurrence.OddPages);
                        if(h[0]!=""||h[1]!="&18月報"||h[2]!="&10&P / &N"||
                            ExcelEditor.ReadHeader(ws,XLHFOccurrence.FirstPage)[1]!="表紙"||
                            ExcelEditor.ReadHeader(ws,XLHFOccurrence.EvenPages)[0]!="&D"||
                            ws.PageSetup.Footer.Center.GetText(XLHFOccurrence.OddPages)!="社内用")
                            throw new Exception("header update");
                        if(check.Worksheet(1).Cell("A4").GetDouble()!=500 || check.Worksheets.Count!=3)
                            throw new Exception("save as");
                    }
                }
                finally { if(File.Exists(copy)) File.Delete(copy); }
            }
            using(var wb = new XLWorkbook(path))
            {
                var s = wb.Worksheet("売上");
                if(wb.Worksheets.Count!=2 || s.Cell("A1").GetString()!="0012" ||
                    s.Cell("A4").GetDouble()!=350 || !s.Cell("A4").Style.Font.Bold) throw new Exception("roundtrip");
            }
            Console.WriteLine("OK");
            return 0;
        }
        catch(Exception e) { Console.WriteLine(e); return 1; }
        finally { if(File.Exists(path)) File.Delete(path); }
    }
}
