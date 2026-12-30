using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

static class OfficePdf
{
    internal static bool IsWord(string path)
    {
        switch (Path.GetExtension(path).ToLowerInvariant())
        {
            case ".doc": case ".docx": case ".docm": case ".dot": case ".dotx": case ".dotm": return true;
            case ".xls": case ".xlsx": case ".xlsm": case ".xlsb": case ".xlt": case ".xltx": case ".xltm": return false;
            default: throw new IOException("対応していないOfficeファイルです。");
        }
    }

    internal static Task Export(string source, string target)
    {
        bool overwrite = File.Exists(target);
        var result = new TaskCompletionSource<bool>();
        var worker = new Thread(() => {
            try
            {
                string temp = Path.Combine(Path.GetDirectoryName(target), Guid.NewGuid().ToString("N")+".pdf");
                try
                {
                    ConvertDocument(source,temp,IsWord(source));
                    using (var file = new BinaryReader(File.OpenRead(temp)))
                        if (new string(file.ReadChars(5)) != "%PDF-") throw new IOException("PDFを作成できませんでした。");
                    if (overwrite) File.Replace(temp,target,null);
                    else File.Move(temp,target);
                }
                finally { if (File.Exists(temp)) File.Delete(temp); }
                result.SetResult(true);
            }
            catch (Exception ex) { result.SetException(ex); }
        });
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
        return result.Task;
    }

    static void ConvertDocument(string source, string output, bool word)
    {
        string name = word ? "Word" : "Excel";
        Type type = Type.GetTypeFromProgID(name+".Application");
        if (type == null) throw new IOException("変換には Microsoft "+name+" が必要です。");
        dynamic app = Activator.CreateInstance(type);
        dynamic files = null, doc = null, sheet = null;
        try
        {
            app.AutomationSecurity = 3; // msoAutomationSecurityForceDisable
            if (word)
            {
                app.DisplayAlerts = 0;
                files = app.Documents;
                doc = files.Open(source, ConfirmConversions:false, ReadOnly:true, AddToRecentFiles:false,
                    PasswordDocument:"", Visible:false);
                doc.ExportAsFixedFormat(output,17); // wdExportFormatPDF, whole document
            }
            else
            {
                app.EnableEvents = false;
                app.DisplayAlerts = false;
                files = app.Workbooks;
                doc = files.Open(source, UpdateLinks:0, ReadOnly:true, Password:"",
                    IgnoreReadOnlyRecommended:true, AddToMru:false);
                sheet = doc.ActiveSheet;
                sheet.Select(true); // Ungroup any other selected sheets in the read-only copy.
                sheet.ExportAsFixedFormat(0,output);
            }
        }
        finally
        {
            try { if (doc != null) doc.Close(false); }
            finally
            {
                try { app.Quit(); }
                finally
                {
                    foreach (object item in new object[] { sheet,doc,files,app })
                        if (item != null && Marshal.IsComObject(item)) Marshal.FinalReleaseComObject(item);
                }
            }
        }
    }
}
