using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32.SafeHandles;

sealed partial class Browser
{
    const int MaximumDocumentLaunchBytes = 65536;

    static bool IsLaunchableDocument(Uri document)
    {
        return IsLocalHtml(document) || IsLocalPdf(document) || IsLocalImage(document) ||
            IsLocalMarkdown(document) || IsInternetShortcut(document);
    }

    static Uri GetExternalLaunchTarget(string input)
    {
        if (IsWebAddress(input))
        {
            var address = new Uri(input);
            return address.UserInfo.Length == 0 ? address : null;
        }
        Uri document = DocumentUri(input);
        // Let the receiving tab check image availability, including slow network paths.
        if (IsLocalImage(document)) return document;
        return IsLaunchableDocument(document) && File.Exists(document.LocalPath) ? document : null;
    }

    static string DocumentPipeName(SecurityIdentifier user)
    {
        using (var process = Process.GetCurrentProcess())
            return "SimpleBrowser.Documents.v3." + user.Value + "." + process.SessionId;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint processId);

    [DllImport("user32.dll")]
    static extern bool AllowSetForegroundWindow(uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool WaitNamedPipe(string name, uint timeout);

    static bool ForwardDocumentToOpenBrowser(Uri target)
    {
        byte[] message = Encoding.UTF8.GetBytes(target.AbsoluteUri);
        if (message.Length > MaximumDocumentLaunchBytes) return false;
        try
        {
            using (var identity = WindowsIdentity.GetCurrent())
            using (var pipe = new NamedPipeClientStream(".", DocumentPipeName(identity.User), PipeDirection.Out))
            {
                // A busy listener still exists while it finishes a previous request.
                string name = @"\\.\pipe\" + DocumentPipeName(identity.User);
                bool busy = IsLocalImage(target) && !WaitNamedPipe(name, 1) &&
                    Marshal.GetLastWin32Error() == 121; // ERROR_SEM_TIMEOUT
                pipe.Connect(busy ? 5000 : 650);
                uint processId;
                if (GetNamedPipeServerProcessId(pipe.SafePipeHandle, out processId))
                    AllowSetForegroundWindow(processId);
                using (var writer = new BinaryWriter(pipe))
                {
                    writer.Write(message.Length);
                    writer.Write(message);
                }
            }
            return true;
        }
        catch (TimeoutException) { return false; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    void StartDocumentListener()
    {
        NamedPipeServerStream pipe;
        try
        {
            using (var identity = WindowsIdentity.GetCurrent())
            {
                var security = new PipeSecurity();
                security.SetAccessRuleProtection(true, false);
                security.AddAccessRule(new PipeAccessRule(identity.User, PipeAccessRights.FullControl, AccessControlType.Allow));
                pipe = new NamedPipeServerStream(DocumentPipeName(identity.User), PipeDirection.In,
                    NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous, 4096, 4096, security);
            }
        }
        catch (IOException) { return; }
        catch (UnauthorizedAccessException) { return; }

        FormClosed += delegate { pipe.Dispose(); };
        Task.Run(() => ReceiveDocumentLaunches(pipe));
    }

    void ReceiveDocumentLaunches(NamedPipeServerStream pipe)
    {
        try
        {
            while (true)
            {
                pipe.WaitForConnection();
                try
                {
                    using (var reader = new BinaryReader(pipe, Encoding.UTF8, true))
                    {
                        int length = reader.ReadInt32();
                        if (length <= 0 || length > MaximumDocumentLaunchBytes) continue;
                        byte[] bytes = reader.ReadBytes(length);
                        if (bytes.Length != length) continue;
                        string path = Encoding.UTF8.GetString(bytes);
                        BeginInvoke((Action)delegate {
                            if (IsDisposed || Disposing) return;
                            Uri target = GetExternalLaunchTarget(path);
                            if (target == null) return;
                            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
                            Activate();
                            AddTab(target.AbsoluteUri);
                        });
                    }
                }
                catch (IOException) { }
                finally { pipe.Disconnect(); }
            }
        }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
        catch (IOException) { }
    }
}
