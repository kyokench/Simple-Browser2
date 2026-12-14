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
    async void FillSavedCredential(BrowserTab tab)
    {
        try
        {
            var core = tab.View.CoreWebView2;
            Uri page;
            if (core == null || !Uri.TryCreate(core.Source, UriKind.Absolute, out page) ||
                (page.Scheme != Uri.UriSchemeHttps && !(page.Scheme == Uri.UriSchemeHttp && page.IsLoopback))) return;
            string origin = page.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped);
            var entry = BrowserData.Load().Credentials.FirstOrDefault(item => item.Origin == origin);
            if (entry == null) return;
            var values = UnprotectCredential(origin, entry.EncryptedValue);
            await core.ExecuteScriptAsync(CredentialFillScript(origin, values.Item1, values.Item2));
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

    static string CredentialFillScript(string origin, string id, string password)
    {
        return @"((origin, id, secret) => {
            if (window !== window.top || location.origin !== origin) return;
            const visible = field => !field.disabled && !field.readOnly &&
                field.getClientRects().length > 0 && getComputedStyle(field).visibility === 'visible';
            const passwords = [...document.querySelectorAll('input[type=password]')].filter(visible);
            if (passwords.length !== 1) return;
            const password = passwords[0];
            if (!password.form || password.value || password.autocomplete === 'new-password') return;
            const form = password.form;
            if (new URL(form.action, location.href).origin !== origin) return;
            const fields = [...form.elements].filter(field => field instanceof HTMLInputElement && visible(field));
            const candidates = fields.filter(field => field.autocomplete === 'username');
            const username = candidates.length === 1 ? candidates[0] :
                candidates.length === 0 ? fields.slice(0, fields.indexOf(password)).reverse().find(field =>
                    field.type === 'email' || field.type === 'text' || field.type === 'tel') : null;
            if (!username || (username.value && username.value !== id)) return;
            const setValue = Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value').set;
            if (!username.value) setValue.call(username, id);
            setValue.call(password, secret);
            for (const field of [username, password]) {
                field.dispatchEvent(new Event('input', { bubbles: true }));
                field.dispatchEvent(new Event('change', { bubbles: true }));
            }
        })(" + JavaScriptText(origin) + "," + JavaScriptText(id) + "," + JavaScriptText(password) + ");";
    }

    void ShowCredentials()
    {
        string page = CurrentPage();
        string origin = IsWebAddress(page)
            ? new Uri(page).GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped)
            : null;
        var window = ToolWindow(homeOptions, "ID・パスワード", new Size(500, origin == null ? 83 : 266));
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
        var feedback = new Label { Location = new Point(14, 181), Size = new Size(472, 27) };
        var save = new NeutralButton { Text = "暗号化して保存" };
        save.SetBounds(341, 219, 145, 33);
        var remove = new NeutralButton { Text = "登録を削除", Enabled = false };
        remove.SetBounds(14, 219, 137, 33);

        var stored = ReadBrowserData().Credentials.FirstOrDefault(item => item.Origin == origin);
        if (stored != null)
        {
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
                    data.Credentials.Add(new BrowserCredential { Origin = origin, EncryptedValue = encrypted });
                }, "ID・パスワードを保存しました。");
                feedback.Text = error ?? "暗号化して保存しました。";
                if (error == null)
                {
                    remove.Enabled = true;
                    if (activeTab != null) FillSavedCredential(activeTab);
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
