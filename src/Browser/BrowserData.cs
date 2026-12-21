using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Xml.Serialization;

public sealed class BrowserData
{
    static readonly XmlSerializer Serializer = new XmlSerializer(typeof(BrowserData));
    static readonly string SettingsPath = Path.Combine(
        Environment.GetEnvironmentVariable("LOCALAPPDATA") ??
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SimpleBrowser", "settings.xml");

    public List<BrowserSiteZoom> SiteZooms { get; set; }
    public string HomePage { get; set; }
    public List<BrowserFavorite> Favorites { get; set; }
    public List<BrowserNote> Notes { get; set; }
    public List<BrowserNote> Snippets { get; set; }
    public List<string> SearchHistory { get; set; }
    public List<BrowserVisit> Visits { get; set; }
    public string TemporaryNote { get; set; }
    public List<BrowserTabGroup> TabGroups { get; set; }
    public int MemoSidebarWidth { get; set; }
    public int FavoritesSidebarWidth { get; set; }
    public List<BrowserCredential> Credentials { get; set; }

    public BrowserData()
    {
        SiteZooms = new List<BrowserSiteZoom>();
        HomePage = "";
        Favorites = new List<BrowserFavorite>();
        Notes = new List<BrowserNote>();
        Snippets = new List<BrowserNote>();
        SearchHistory = new List<string>();
        Visits = new List<BrowserVisit>();
        TemporaryNote = "";
        TabGroups = new List<BrowserTabGroup>();
        Credentials = new List<BrowserCredential>();
    }

    public static BrowserData Load()
    {
        try
        {
            using (var file = new FileStream(SettingsPath, FileMode.Open, FileAccess.Read,
                FileShare.Read | FileShare.Delete))
                return (BrowserData)Serializer.Deserialize(file);
        }
        catch (FileNotFoundException) { return new BrowserData(); }
        catch (DirectoryNotFoundException) { return new BrowserData(); }
    }

    public static void Update(Action<BrowserData> edit)
    {
        using (var mutex = new Mutex(false, @"Local\SimpleBrowserSettings"))
        {
            bool locked;
            try { locked = mutex.WaitOne(TimeSpan.FromSeconds(2)); }
            catch (AbandonedMutexException) { locked = true; }
            if (!locked) throw new IOException("The browser settings are in use.");

            try
            {
                var data = Load();
                edit(data);
                Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath));
                string temporary = SettingsPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
                        Serializer.Serialize(file, data);
                    if (File.Exists(SettingsPath)) File.Replace(temporary, SettingsPath, null);
                    else File.Move(temporary, SettingsPath);
                }
                finally
                {
                    if (File.Exists(temporary)) File.Delete(temporary);
                }
            }
            finally { mutex.ReleaseMutex(); }
        }
    }
}

public sealed class BrowserVisit
{
    public string Url { get; set; }
    public string Title { get; set; }
    public DateTime Time { get; set; }
}

public sealed class BrowserCredential
{
    public bool AllowHttpAutofill { get; set; }
    public string Origin { get; set; }
    public string EncryptedValue { get; set; }
}

public sealed class BrowserTabGroup
{
    public string Id { get; set; }
    public string Name { get; set; }
    public bool IsCollapsed { get; set; }
    public List<string> Pages { get; set; }

    public override string ToString() { return Name; }
}

public sealed class BrowserFavorite
{
    public string Title { get; set; }
    public string Url { get; set; }

    [XmlIgnore]
    public string DisplayTitle { get { return string.IsNullOrWhiteSpace(Title) ? Url : Title; } }
}

public sealed class BrowserNote
{
    public string Id { get; set; }
    string text = "";
    public string Text
    {
        get { return text; }
        set
        {
            // XML readers may return LF, while the WinForms editor expects CRLF.
            text = (value ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", "\r\n");
        }
    }
}

public sealed class BrowserSiteZoom
{
    public string Origin { get; set; }
    public double Factor { get; set; }
}
