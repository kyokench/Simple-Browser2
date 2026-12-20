using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

#if TEXT_EDITOR
[assembly: System.Reflection.AssemblyTitle("SimpleBrowser Text")]
[assembly: System.Reflection.AssemblyProduct("SimpleBrowser Text")]
#else
[assembly: System.Reflection.AssemblyTitle("SimpleBrowser PDF")]
[assembly: System.Reflection.AssemblyProduct("SimpleBrowser PDF")]
#endif

static class DocumentLauncher
{
#if TEXT_EDITOR
    const string Name = "SimpleBrowser Text";
    const string ProgId = "SimpleBrowser.Text";
    const string Capabilities = @"Software\SimpleBrowser\Text\Capabilities";
    const string Extension = ".txt";
    const string FileType = "テキスト文書";
#else
    const string Name = "SimpleBrowser PDF";
    const string ProgId = "SimpleBrowser.PDF";
    const string Capabilities = @"Software\SimpleBrowser\PDF\Capabilities";
    const string Extension = ".pdf";
    const string FileType = "PDF 文書";
#endif

    [DllImport("shell32.dll")]
    static extern void SHChangeNotify(int change, uint flags, IntPtr first, IntPtr second);

    static void Set(string path, string name, string value)
    {
        using (var key = Registry.CurrentUser.CreateSubKey(path))
            key.SetValue(name, value, RegistryValueKind.String);
    }

    static void Register()
    {
        string exe = Application.ExecutablePath;
        string icon = "\"" + exe + "\",0";
        string type = @"Software\Classes\" + ProgId;
        Set(type, "", FileType);
        Set(type + @"\DefaultIcon", "", icon);
        Set(type + @"\Application", "ApplicationName", Name);
        Set(type + @"\Application", "ApplicationIcon", icon);
        Set(type + @"\shell\open\command", "", "\"" + exe + "\" \"%1\"");
        Set(Capabilities, "ApplicationName", Name);
        Set(Capabilities, "ApplicationDescription", FileType + "をシンプルブラウザで開きます。");
        Set(Capabilities, "ApplicationIcon", icon);
        Set(Capabilities + @"\FileAssociations", Extension, ProgId);
        Set(@"Software\RegisteredApplications", Name, Capabilities);
        SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
    }

    [STAThread]
    static void Main(string[] args)
    {
        try
        {
            string browser = Path.Combine(Application.StartupPath, "SimpleBrowser.exe");
            if (!File.Exists(browser)) throw new IOException("同じフォルダーに SimpleBrowser.exe が必要です。");
            if (args.Length == 0)
            {
                Register();
                Process.Start("ms-settings:defaultapps?registeredAppUser=" + Uri.EscapeDataString(Name));
                return;
            }
            if (args.Length != 1 || !String.Equals(Path.GetExtension(args[0]), Extension, StringComparison.OrdinalIgnoreCase)
                || !File.Exists(args[0])) throw new IOException(FileType + "を確認してください。");
            Process.Start(new ProcessStartInfo(browser, "\"" + Path.GetFullPath(args[0]) + "\"") {
                UseShellExecute = false, WorkingDirectory = Application.StartupPath
            });
        }
        catch (Exception error) { MessageBox.Show(error.Message, Name, MessageBoxButtons.OK, MessageBoxIcon.Error); }
    }
}
