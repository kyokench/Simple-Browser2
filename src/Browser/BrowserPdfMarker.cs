using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

sealed partial class Browser
{
    sealed class PdfMarker : Form
    {
        readonly string origin = "https://" + Guid.NewGuid().ToString("N") + ".marker.invalid/";
        readonly WebView2 web = new WebView2 { Dock = DockStyle.Fill };
        readonly string path;
        readonly Action saved;
        byte[] original;
        string backup;
        bool dirty;
        MemoryStream output;
        ZipArchive assets;

        internal PdfMarker(string file, Action onSaved)
        {
            path=file;
            saved=onSaved;
            Text="マーカー  —  "+Path.GetFileName(file);
            Controls.Add(web);
            Shown += Start;
            FormClosing += (s,e) => {
                if (output!=null) { e.Cancel=true; return; }
                if (dirty && MessageBox.Show(this,"保存していないマーカーを破棄しますか？",Text,
                    MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)
                    e.Cancel=true;
            };
            Disposed += delegate { if (assets!=null) assets.Dispose(); };
        }

        async void Start(object sender,EventArgs args)
        {
            try
            {
                original=await System.Threading.Tasks.Task.Run(()=>File.ReadAllBytes(path));
                if (IsDisposed) return;
                assets=new ZipArchive(typeof(Browser).Assembly.GetManifestResourceStream("marker.zip"),ZipArchiveMode.Read);
                var env=await CoreWebView2Environment.CreateAsync(null,Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"SimpleBrowser","PdfMarker"));
                if (IsDisposed) return;
                await web.EnsureCoreWebView2Async(env);
                if (IsDisposed) return;
                var core=web.CoreWebView2;
                web.AllowExternalDrop=false;
                core.Settings.AreDevToolsEnabled=false;
                core.Settings.AreDefaultContextMenusEnabled=false;
                core.Settings.AreBrowserAcceleratorKeysEnabled=false;
                core.Settings.AreHostObjectsAllowed=false;
                bool loaded=false;
                core.NavigationStarting+=(s,e)=>{e.Cancel=loaded || e.Uri!=origin;loaded=true;};
                core.NewWindowRequested+=(s,e)=>e.Handled=true;
                core.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.All);
                core.WebResourceRequested+=(s,e)=>{
                    string url=e.Request.Uri;
                    string key=url.StartsWith(origin,StringComparison.Ordinal)?url.Substring(origin.Length):"invalid";
                    Stream stream=null;
                    string mime="application/octet-stream";
                    if (key=="document.pdf") {stream=new MemoryStream(original,false);mime="application/pdf";}
                    else if (key=="" || key=="marker.js")
                    {
                        stream=typeof(Browser).Assembly.GetManifestResourceStream(key==""?"marker.html":key);
                        mime=key==""?"text/html; charset=utf-8":"application/javascript; charset=utf-8";
                    }
                    else
                    {
                        var entry=assets.GetEntry(key);
                        if (entry!=null)
                        {
                            stream=new MemoryStream();
                            using(var input=entry.Open()) input.CopyTo(stream);
                            stream.Position=0;
                            if(key.EndsWith(".js")||key.EndsWith(".mjs")) mime="application/javascript";
                            if(key.EndsWith(".wasm")) mime="application/wasm";
                        }
                    }
                    e.Response=env.CreateWebResourceResponse(stream,stream==null?404:200,stream==null?"Not Found":"OK",
                        "Content-Type: "+mime+"\r\nCache-Control: no-store");
                };
                core.WebMessageReceived+=(s,e)=>{
                    if (e.Source==origin) Receive(e.TryGetWebMessageAsString());
                };
                core.Navigate(origin);
            }
            catch(Exception ex)
            {
                if (!IsDisposed) {MessageBox.Show(this,ex.Message,"PDFを開けません");Close();}
            }
        }

        void Receive(string msg)
        {
            try
            {
                if(msg=="dirty"||msg=="clean"){dirty=msg=="dirty";return;}
                if(msg=="begin"){output=new MemoryStream();return;}
                if(output==null)return;
                if(msg.StartsWith("data:"))
                {
                    var part=Convert.FromBase64String(msg.Substring(5));
                    output.Write(part,0,part.Length);
                    return;
                }
                if(msg!="save"){output=null;return;}
                var bytes=output.ToArray();
                output.Dispose();output=null;
                if(bytes.Length<8 || System.Text.Encoding.ASCII.GetString(bytes,0,5)!="%PDF-")
                    throw new IOException("PDFを作成できませんでした。");
                if(!File.ReadAllBytes(path).SequenceEqual(original))throw new IOException("元のPDFが変更されたため、上書きしませんでした。");
                if(backup==null)
                {
                    string copy=path+".bak";
                    for(int i=1;File.Exists(copy);i++)copy=path+"."+i+".bak";
                    using(var fs=new FileStream(copy,FileMode.CreateNew,FileAccess.Write))fs.Write(original,0,original.Length);
                    backup=copy;
                }
                SaveSource(path,original,bytes);
                original=bytes;
                dirty=false;
                web.CoreWebView2.PostWebMessageAsString("saved:"+Path.GetFileName(backup));
                BeginInvoke(saved);
            }
            catch(Exception ex)
            {
                output=null;
                web.CoreWebView2.PostWebMessageAsString("error:"+ex.Message);
            }
        }
    }
}
