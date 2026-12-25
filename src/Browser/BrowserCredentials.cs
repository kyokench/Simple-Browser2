using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Forms;

sealed partial class Browser
{
    ContextMenuStrip credentialChoice;

    static bool SupportsHttpCredentials(Uri page)
    {
        if (page == null || page.Scheme != Uri.UriSchemeHttp || page.IsLoopback || page.UserInfo.Length != 0)
            return false;
        if (page.HostNameType == UriHostNameType.IPv4 || page.HostNameType == UriHostNameType.IPv6)
            return true;
        if (page.HostNameType != UriHostNameType.Dns) return false;
        string host = page.IdnHost;
        if (!host.Contains(".")) return true;
        // A literal IP.aspx hostname is distinct from IP/login.aspx. Never share credentials.
        if (!host.EndsWith(".aspx", StringComparison.OrdinalIgnoreCase)) return false;
        string address = host.Substring(0,host.Length-5);
        System.Net.IPAddress ip;
        return System.Net.IPAddress.TryParse(address,out ip) &&
            ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && ip.ToString() == address;
    }

    void CloseCredentialChoice()
    {
        if (credentialChoice != null) credentialChoice.Close();
    }

    void ShowCredentialChoice(BrowserTab tab, string message)
    {
        string[] parts = message.Split(':');
        int x, y;
        if (parts.Length != 6 || tab.CredentialToken == null || parts[2] != tab.CredentialToken ||
            (parts[3] != "id" && parts[3] != "password") ||
            !int.TryParse(parts[4], out x) || !int.TryParse(parts[5], out y) ||
            !tab.View.ClientRectangle.Contains(x,y) || GetForegroundWindow() != Handle) return;
        CloseCredentialChoice();
        int version = tab.CredentialVersion;
        string source = tab.View.CoreWebView2.Source;
        var menu = new ContextMenuStrip();
        credentialChoice = menu;
        string label = parts[3] == "id" ? "保存済みのIDを入力" : "保存済みのパスワードを入力";
        var page = new Uri(source);
        bool http = SupportsHttpCredentials(page);
        menu.Items.Add(label + "  ·  " + page.Authority + (http ? "（HTTP・暗号化なし）" : ""), null, delegate {
            if (activeTab == tab && version == tab.CredentialVersion && !tab.View.IsDisposed &&
                source == tab.View.CoreWebView2.Source) FillSavedCredential(tab, parts[3]);
        });
        menu.Closed += delegate {
            if (credentialChoice == menu) credentialChoice = null;
            if (!IsDisposed && IsHandleCreated) BeginInvoke((Action)menu.Dispose);
            else menu.Dispose();
        };
        menu.Show(tab.View, new Point(x,y));
    }

    const string CredentialChoices = @"
        ((origin, token) => {
            if (window !== top || location.origin !== origin) return;
            if (window.__simpleBrowserChoice) window.removeEventListener('click', window.__simpleBrowserChoice, true);
            const offer = event => {
                const field = document.activeElement;
                if (!event.isTrusted || !(field instanceof HTMLInputElement) || field !== event.target ||
                    field.disabled || field.readOnly || field.value ||
                    /new-password|one-time-code|cc-/.test(field.autocomplete) ||
                    (field.form && new URL(field.form.action, location.href).origin !== origin)) return;
                const password = field.type === 'password';
                const hint = [field.autocomplete, field.name, field.id, field.placeholder].join(' ');
                if (!password && (!['email','tel','text'].includes(field.type) ||
                    !(field.type === 'email' || /user|login|account|mail|電話|ユーザー|ログイン|ＩＤ|\bid\b/i.test(hint) ||
                      (field.form && field.form.querySelector('input[type=password]'))))) return;
                const rect = field.getBoundingClientRect();
                const x = Math.round(Math.max(0, rect.left)*devicePixelRatio);
                const y = Math.round(Math.min(innerHeight-2,rect.bottom+2)*devicePixelRatio);
                window.chrome.webview.postMessage('simplebrowser:credential:' + token + ':' +
                    (password ? 'password' : 'id') + ':' + x + ':' + y);
            };
            window.__simpleBrowserChoice = offer;
            window.addEventListener('click',offer,true);
        })";

    async void FillSavedCredential(BrowserTab tab, string manual = null)
    {
        try
        {
            var core = tab.View.CoreWebView2;
            Uri page;
            if (core == null) return;
            string source = core.Source;
            if (!Uri.TryCreate(source, UriKind.Absolute, out page)) return;
            bool http = SupportsHttpCredentials(page);
            if (!http && page.Scheme != Uri.UriSchemeHttps && !(page.Scheme == Uri.UriSchemeHttp && page.IsLoopback)) return;
            string origin = page.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped);
            var entry = BrowserData.Load().Credentials.FirstOrDefault(item => item.Origin == origin);
            if (entry == null) return;
            int version = tab.CredentialVersion;
            if (manual == null)
            {
                tab.CredentialToken = Guid.NewGuid().ToString("N");
                await core.ExecuteScriptAsync(CredentialChoices + "(" + JavaScriptText(origin) + "," +
                    JavaScriptText(tab.CredentialToken) + ");");
                if (http && !entry.AllowHttpAutofill) return;
            }
            foreach (int delay in new[] { 0, 500, 1500, 3000 })
            {
                if (delay > 0) await System.Threading.Tasks.Task.Delay(delay);
                if (tab.View.IsDisposed || version != tab.CredentialVersion || core.Source != source) return;
                var values = UnprotectCredential(origin, entry.EncryptedValue);
                string result = await core.ExecuteScriptAsync(CredentialFillScript(origin, values.Item1,
                    manual == "id" ? "" : values.Item2, manual));
                if (manual != null)
                {
                    if (result != "true" && !tab.View.IsDisposed && version == tab.CredentialVersion)
                        SetTabStatus(tab, "入力欄を確認できませんでした。空の入力欄をもう一度クリックしてください。");
                    break;
                }
                if (result != "false") break;
            }
        }
        catch (CryptographicException) { }
        catch (FormatException) { }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (InvalidOperationException) { }
        catch (COMException) { }
    }

    static string JavaScriptText(string text)
    {
        return "\"" + string.Concat(text.Select(character => "\\u" + ((int)character).ToString("x4"))) + "\"";
    }

    static string CredentialFillScript(string origin, string id, string password, string manual)
    {
        return @"((origin, id, secret, manual) => {
            if (window !== window.top || location.origin !== origin) return;
            const visible = field => !field.disabled && !field.readOnly &&
                field.getClientRects().length > 0 && getComputedStyle(field).visibility === 'visible';
            const setValue = Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value').set;
            if (manual) {
                const field = document.activeElement;
                if (!(field instanceof HTMLInputElement) || !visible(field) || field.value ||
                    /new-password|one-time-code|cc-/.test(field.autocomplete) ||
                    (field.form && new URL(field.form.action,location.href).origin !== origin)) return;
                if (manual === 'password' ? field.type !== 'password' : !['email','tel','text'].includes(field.type)) return;
                setValue.call(field,manual === 'password' ? secret : id);
                field.dispatchEvent(new Event('input',{bubbles:true}));
                field.dispatchEvent(new Event('change',{bubbles:true}));
                return true;
            }
            const passwords = [...document.querySelectorAll('input[type=password]')].filter(visible);
            if (passwords.length !== 1) return false;
            const password = passwords[0];
            if (!password.form || password.value || /new-password|one-time-code|cc-/.test(password.autocomplete)) return;
            const form = password.form;
            if (new URL(form.action, location.href).origin !== origin) return;
            const fields = [...form.elements].filter(field => field instanceof HTMLInputElement && visible(field));
            const candidates = fields.filter(field => field.autocomplete === 'username');
            const username = candidates.length === 1 ? candidates[0] :
                candidates.length === 0 ? fields.slice(0, fields.indexOf(password)).reverse().find(field =>
                    field.type === 'email' || field.type === 'text' || field.type === 'tel') : null;
            if (!username) return false;
            if ((username.value && username.value !== id) || /one-time-code|cc-/.test(username.autocomplete)) return;
            if (!username.value) setValue.call(username, id);
            setValue.call(password, secret);
            for (const field of [username, password]) {
                field.dispatchEvent(new Event('input', { bubbles: true }));
                field.dispatchEvent(new Event('change', { bubbles: true }));
            }
            return true;
        })(" + JavaScriptText(origin) + "," + JavaScriptText(id) + "," + JavaScriptText(password) + "," +
            JavaScriptText(manual ?? "") + ");";
    }

    void ShowCredentials()
    {
        string page = CurrentPage();
        string origin = IsWebAddress(page)
            ? new Uri(page).GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped)
            : null;
        var current = origin == null ? null : new Uri(page);
        bool serverHttp = SupportsHttpCredentials(current);
        int offset = serverHttp ? 69 : 0;
        var window = ToolWindow(homeOptions, "ID・パスワード", new Size(500, origin == null ? 83 : 266 + offset));
        if (origin == null)
        {
            window.Controls.Add(new Label {
                Text = "ID・パスワードを登録する Web サイトを開いてください。",
                Location = new Point(14, 16), AutoSize = true
            });
            ShowPopup(window);
            return;
        }

        var originLabel = new Label {
            Text = origin, Location = new Point(14, 14), Size = new Size(472, 26), AutoEllipsis = true
        };
        var idLabel = new Label { Text = "ID", Location = new Point(14, 49), AutoSize = true };
        var id = new TextBox { AccessibleName = "ログインID", MaxLength = 4096 };
        id.SetBounds(14, 74, 346, 30);
        var copyId = new NeutralButton { Text = "IDをコピー" };
        copyId.SetBounds(368, 71, 118, 33);
        var passwordLabel = new Label { Text = "パスワード", Location = new Point(14, 114), AutoSize = true };
        var password = new TextBox { AccessibleName = "ログインパスワード", UseSystemPasswordChar = true, MaxLength = 4096 };
        password.SetBounds(14, 139, 346, 30);
        var copyPassword = new NeutralButton { Text = "パスワードをコピー" };
        copyPassword.SetBounds(368, 137, 118, 33);
        var allowHttp = new CheckBox { Text = "このサーバーで自動入力を許可する", AutoSize = true,
            Location = new Point(14, 183) };
        if (serverHttp)
        {
            window.Controls.Add(allowHttp);
            window.Controls.Add(new Label { Text = "HTTP通信は暗号化されません。オフでも空欄をクリックすると候補が出ます。",
                ForeColor = Color.Maroon, Location = new Point(14, 211), Size = new Size(472, 40) });
        }
        var feedback = new Label { Location = new Point(14, 181 + offset), Size = new Size(472, 27) };
        if (!serverHttp && current.Scheme == Uri.UriSchemeHttp && !current.IsLoopback)
            feedback.Text = "この HTTP ページでは自動入力と候補表示は無効です。";
        var save = new NeutralButton { Text = "暗号化して保存" };
        save.SetBounds(341, 219 + offset, 145, 33);
        var remove = new NeutralButton { Text = "登録を削除", Enabled = false };
        remove.SetBounds(14, 219 + offset, 137, 33);

        var stored = ReadBrowserData().Credentials.FirstOrDefault(item => item.Origin == origin);
        if (stored != null)
        {
            allowHttp.Checked = serverHttp && stored.AllowHttpAutofill;
            remove.Enabled = true;
            try
            {
                var values = UnprotectCredential(origin, stored.EncryptedValue);
                id.Text = values.Item1;
                password.Text = values.Item2;
            }
            catch (CryptographicException) { feedback.Text = "保存済みの情報を復号できませんでした。"; }
            catch (FormatException) { feedback.Text = "保存済みの情報を読み込めませんでした。"; }
            catch (IOException) { feedback.Text = "保存済みの情報を読み込めませんでした。"; }
        }

        bool confirmRemoval = false;
        Action resetRemoval = delegate {
            if (!confirmRemoval) return;
            confirmRemoval = false;
            remove.Text = "登録を削除";
            feedback.Text = "";
        };
        id.TextChanged += delegate { resetRemoval(); };
        password.TextChanged += delegate { resetRemoval(); };
        save.Click += delegate {
            resetRemoval();
            if (string.IsNullOrWhiteSpace(id.Text) || string.IsNullOrEmpty(password.Text))
            {
                feedback.Text = "ID とパスワードを入力してください。";
                return;
            }
            try
            {
                string encrypted = ProtectCredential(origin, id.Text, password.Text);
                string error = SaveBrowserData(data => {
                    data.Credentials.RemoveAll(item => item.Origin == origin);
                    data.Credentials.Add(new BrowserCredential { Origin = origin, EncryptedValue = encrypted,
                        AllowHttpAutofill = serverHttp && allowHttp.Checked });
                }, "ID・パスワードを保存しました。");
                feedback.Text = error ?? "暗号化して保存しました。";
                if (error == null)
                {
                    remove.Enabled = true;
                    foreach (var tab in openTabs)
                    {
                        Uri source;
                        if (!tab.Ready || !Uri.TryCreate(tab.View.CoreWebView2.Source, UriKind.Absolute, out source) ||
                            source.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped) != origin) continue;
                        tab.CredentialVersion++;
                        FillSavedCredential(tab);
                    }
                }
            }
            catch (CryptographicException) { feedback.Text = "暗号化できなかったため、保存できませんでした。"; }
        };
        remove.Click += delegate {
            if (!confirmRemoval)
            {
                confirmRemoval = true;
                remove.Text = "削除する";
                feedback.Text = "登録を削除するには、もう一度押してください。";
                return;
            }
            resetRemoval();
            string error = SaveBrowserData(data => data.Credentials.RemoveAll(item => item.Origin == origin),
                "登録を削除しました。");
            if (error == null)
            {
                id.Clear();
                password.Clear();
                remove.Enabled = false;
                allowHttp.Checked = false;
                foreach (var tab in openTabs)
                {
                    Uri source;
                    if (tab.Ready && Uri.TryCreate(tab.View.CoreWebView2.Source, UriKind.Absolute, out source) &&
                        source.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped) == origin)
                    {
                        tab.CredentialVersion++;
                        tab.CredentialToken = null;
                    }
                }
            }
            feedback.Text = error ?? "登録を削除しました。";
        };
        copyId.Click += delegate { CopyCredentialField(id.Text, "ID", feedback); };
        copyPassword.Click += delegate { CopyCredentialField(password.Text, "パスワード", feedback); };

        window.Controls.AddRange(new Control[] { originLabel, idLabel, id, copyId, passwordLabel,
            password, copyPassword, feedback, remove, save });
        ShowPopup(window);
    }

    static void CopyCredentialField(string value, string label, Label feedback)
    {
        if (string.IsNullOrEmpty(value)) return;
        try
        {
            Clipboard.SetText(value);
            feedback.Text = label + "をコピーしました。";
        }
        catch (ExternalException) { feedback.Text = "クリップボードにコピーできませんでした。"; }
    }

    static byte[] CredentialEntropy(string origin)
    {
        return Encoding.UTF8.GetBytes("SimpleBrowser credentials v1\n" + origin);
    }

    static string ProtectCredential(string origin, string id, string password)
    {
        using (var buffer = new MemoryStream())
        using (var writer = new BinaryWriter(buffer, Encoding.UTF8))
        {
            writer.Write(id);
            writer.Write(password);
            writer.Flush();
            byte[] plain = buffer.ToArray();
            try
            {
                return Convert.ToBase64String(ProtectedData.Protect(plain, CredentialEntropy(origin),
                    DataProtectionScope.CurrentUser));
            }
            finally
            {
                Array.Clear(plain, 0, plain.Length);
                Array.Clear(buffer.GetBuffer(), 0, (int)buffer.Length);
            }
        }
    }

    static Tuple<string, string> UnprotectCredential(string origin, string encrypted)
    {
        if (string.IsNullOrEmpty(encrypted)) throw new FormatException("Empty credential record.");
        byte[] plain = ProtectedData.Unprotect(Convert.FromBase64String(encrypted), CredentialEntropy(origin),
            DataProtectionScope.CurrentUser);
        try
        {
            using (var reader = new BinaryReader(new MemoryStream(plain), Encoding.UTF8))
                return Tuple.Create(reader.ReadString(), reader.ReadString());
        }
        finally { Array.Clear(plain, 0, plain.Length); }
    }
}
