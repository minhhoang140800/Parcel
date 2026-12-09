using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

sealed class ProfilePref {
    public string Name {get;set;}
    public string Folder {get;set;}
    public bool Off {get;set;}
    // Downloads from this profile stay in its own tab but leave the All tab.
    public bool HideInAll {get;set;}
}

sealed class ChromeProfile {
    public string Dir, ChromeName;
    public bool Installed;
}

// Chrome profiles on this PC: names come from Chrome itself, downloads are grouped by the profile that sent them.
sealed partial class Parcel {
    const string ManualProfile = "parcel";
    // PARCEL_CHROME_DATA points tests at a fake Chrome "User Data" folder.
    static string ChromeUserData(){
        var test=Environment.GetEnvironmentVariable("PARCEL_CHROME_DATA");
        return !String.IsNullOrEmpty(test)?test:Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),@"Google\Chrome\User Data");
    }

    static List<ChromeProfile> ScanProfiles(){
        var list=new List<ChromeProfile>();
        try {
            var parser=new JavaScriptSerializer{MaxJsonLength=Int32.MaxValue};
            var state=parser.Deserialize<Dictionary<string,object>>(File.ReadAllText(Path.Combine(ChromeUserData(),"Local State")));
            var cache=((Dictionary<string,object>)((Dictionary<string,object>)state["profile"])["info_cache"]);
            foreach(var pair in cache){
                var info=pair.Value as Dictionary<string,object>;
                if(info==null||!Directory.Exists(Path.Combine(ChromeUserData(),pair.Key)))continue;
                list.Add(new ChromeProfile{Dir=pair.Key,ChromeName=Value(info,"name"),Installed=HasParcel(pair.Key)});
            }
        } catch(Exception e){Log("PROFILES",e.Message);}
        return list.OrderBy(p=>p.Dir=="Default"?"":p.Dir.PadLeft(12)).ToList();
    }
    sealed class PrefStamp { public long Ticks; public bool Installed; }
    static readonly Dictionary<string,PrefStamp> prefStamps=new Dictionary<string,PrefStamp>();
    // The extension counts as installed when its fixed ID, or the extension folder of this Parcel, is listed in the profile preferences.
    static bool HasParcel(string dir){
        string wanted=Path.GetFullPath(Path.Combine(Root,"extension")).TrimEnd('\\');
        foreach(var file in new[]{"Secure Preferences","Preferences"}){
            try {
                var path=Path.Combine(ChromeUserData(),dir,file);
                var info=new FileInfo(path);
                if(!info.Exists)continue;
                long ticks=info.LastWriteTimeUtc.Ticks;
                PrefStamp cached;
                lock(prefStamps)if(prefStamps.TryGetValue(path,out cached)&&cached.Ticks==ticks){if(cached.Installed)return true;continue;}
                string text;
                using(var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
                using(var reader=new StreamReader(stream))text=reader.ReadToEnd();
                int at=text.IndexOf("\""+ExtensionId+"\"",StringComparison.Ordinal);
                bool found=(at>=0&&text.IndexOf("\"path\"",at,Math.Min(4000,text.Length-at),StringComparison.Ordinal)>=0)
                    ||text.IndexOf(wanted.Replace("\\","\\\\"),StringComparison.OrdinalIgnoreCase)>=0;
                lock(prefStamps)prefStamps[path]=new PrefStamp{Ticks=ticks,Installed=found};
                if(found)return true;
            } catch(Exception){}
        }
        return false;
    }
    // Each extension install stores a random instance ID in chrome.storage.local. Chrome keeps that storage inside the
    // profile folder, so finding the ID there tells which profile sent a download.
    static string ResolveProfile(string instance,Prefs p){
        if(String.IsNullOrEmpty(instance)||instance.Length<16)return "";
        string known;
        if(p.Instances!=null&&p.Instances.TryGetValue(instance,out known))return known;
        try {
            foreach(var dir in Directory.GetDirectories(ChromeUserData())){
                var store=Path.Combine(dir,"Local Extension Settings",ExtensionId);
                if(!Directory.Exists(store))continue;
                foreach(var file in Directory.GetFiles(store)){
                    try {
                        byte[] bytes;
                        using(var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete)){
                            if(stream.Length>8*1024*1024)continue;
                            bytes=new byte[stream.Length];stream.Read(bytes,0,bytes.Length);
                        }
                        if(Encoding.ASCII.GetString(bytes).Contains(instance)){
                            string name=Path.GetFileName(dir);
                            if(p.Instances==null)p.Instances=new Dictionary<string,string>();
                            p.Instances[instance]=name;
                            return name;
                        }
                    } catch(Exception){}
                }
            }
        } catch(Exception e){Log("PROFILES",e.Message);}
        return "";
    }
    static Prefs ReadPrefs(){
        try {string path=Path.Combine(Data,"settings.json");if(File.Exists(path))return Json.Deserialize<Prefs>(File.ReadAllText(path))??new Prefs();}
        catch(Exception){}
        return new Prefs();
    }
    ProfilePref PrefFor(string dir){
        if(prefs.Profiles==null)prefs.Profiles=new Dictionary<string,ProfilePref>();
        ProfilePref p;
        if(!prefs.Profiles.TryGetValue(dir,out p)){p=new ProfilePref();prefs.Profiles[dir]=p;}
        return p;
    }
    string ProfileFolder(string dir){
        ProfilePref p;
        if(prefs.Profiles!=null&&prefs.Profiles.TryGetValue(dir??"",out p)&&!String.IsNullOrWhiteSpace(p.Folder))return p.Folder;
        return DefaultFolder();
    }

    List<ChromeProfile> profiles=new List<ChromeProfile>();
    volatile bool scanning;
    DateTime scannedAt=DateTime.MinValue;
    string pendingAdd;
    DateTime pendingUntil;
    void RefreshProfiles(){
        if(scanning)return;
        scanning=true;
        new Thread(()=>{
            var found=ScanProfiles();
            try{BeginInvoke(new Action(()=>{
                scanning=false;scannedAt=DateTime.UtcNow;
                if(pendingAdd!=null){
                    var added=found.FirstOrDefault(p=>p.Dir==pendingAdd&&p.Installed);
                    if(added!=null){ShowToast("Parcel is connected to "+added.ChromeName+".");pendingAdd=null;}
                }
                profiles=found;
                extensionLoaded=found.Any(p=>p.Installed);
                Draw();
            }));}catch(InvalidOperationException){scanning=false;}
        }){IsBackground=true}.Start();
    }
    void ProfilesTick(){
        bool waiting=pendingAdd!=null&&DateTime.UtcNow<pendingUntil;
        if(pendingAdd!=null&&!waiting)pendingAdd=null;
        if(DateTime.UtcNow-scannedAt>TimeSpan.FromSeconds(waiting?3:60))RefreshProfiles();
    }
    static string ChromeExe(){
        foreach(var root in new[]{Registry.CurrentUser,Registry.LocalMachine}){
            try {
                using(var key=root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\chrome.exe")){
                    var path=key==null?null:key.GetValue("") as string;
                    if(!String.IsNullOrEmpty(path)&&File.Exists(path))return path;
                }
            } catch(Exception){}
        }
        foreach(var guess in new[]{Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)}){
            var path=Path.Combine(guess,@"Google\Chrome\Application\chrome.exe");
            if(File.Exists(path))return path;
        }
        return null;
    }
    // Chrome does not let other apps open chrome://extensions, so Parcel opens the profile on a short guide and puts the address on the clipboard.
    void AddProfile(string dir){
        var chrome=ChromeExe();
        if(chrome==null){ShowToast("Chrome was not found on this PC.");return;}
        string extension=Path.Combine(Root,"extension");
        string guide=Path.Combine(Data,"connect-chrome.html");
        File.WriteAllText(guide,GuidePage(extension),Encoding.UTF8);
        try {Clipboard.SetText("chrome://extensions");} catch(Exception){}
        Process.Start(new ProcessStartInfo(chrome,"--profile-directory="+Arg(dir)+" "+Arg(new Uri(guide).AbsoluteUri)){UseShellExecute=false});
        pendingAdd=dir;pendingUntil=DateTime.UtcNow.AddMinutes(5);
        ShowToast("chrome://extensions is on the clipboard. Paste it in the address bar of the Chrome window that just opened.");
    }
    static string GuidePage(string extension){
        string folder=System.Net.WebUtility.HtmlEncode(extension);
        return "<!doctype html><meta charset=utf-8><title>Connect Parcel</title><style>body{font:15px/1.5 'Segoe UI',sans-serif;color:#192825;background:#fffcf9;margin:0;display:grid;place-items:center;min-height:100vh}"
            +"main{max-width:560px;padding:32px}h1{font-size:26px;margin:0 0 6px}ol{padding-left:20px}li{margin:12px 0}code{background:#f4f1ed;border:1px solid #e0d9d1;border-radius:6px;padding:2px 6px;font:13px Consolas,monospace}"
            +"button{font:600 14px 'Segoe UI';border:1px solid #8b8075;border-radius:7px;background:#fff;padding:6px 12px;cursor:pointer;margin-left:6px}p{color:#535e59}</style>"
            +"<main><h1>Connect Parcel to this profile</h1><p>Three steps, once per Chrome profile.</p><ol>"
            +"<li>Click the address bar, paste with <b>Ctrl+V</b> and press <b>Enter</b>. Parcel already copied <code>chrome://extensions</code>.</li>"
            +"<li>Turn on <b>Developer mode</b> at the top right of that page.</li>"
            +"<li>Click <b>Load unpacked</b> and choose this folder:<br><code id=f>"+folder+"</code><button onclick=\"navigator.clipboard.writeText(document.getElementById('f').textContent);this.textContent='Copied'\">Copy</button></li>"
            +"</ol><p>Parcel notices the new profile by itself and shows it in Settings.</p></main>";
    }
}
