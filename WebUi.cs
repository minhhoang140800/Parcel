using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

// Hosts the HTML interface in WebView2. Everything ships inside Parcel.exe, so the one-file updater keeps working.
sealed class WebBridge {
    public const string SdkVersion = "1.0.3537.50";
    public readonly WebView2 View = new WebView2();
    readonly Action<string> receive;
    readonly Action<Exception> failed;
    public bool Ready;
    public WebBridge(string html,string userData,Action<string> receive,Action ready,Action<Exception> failed){
        this.receive=receive;this.failed=failed;
        View.Dock=DockStyle.Fill;
        View.DefaultBackgroundColor=Color.FromArgb(255,252,249);
        Start(html,userData,ready);
    }
    async void Start(string html,string userData,Action ready){
        try {
            var env=await CoreWebView2Environment.CreateAsync(null,userData);
            await View.EnsureCoreWebView2Async(env);
            var core=View.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled=false;
            core.Settings.IsStatusBarEnabled=false;
            core.Settings.IsZoomControlEnabled=false;
            core.Settings.AreBrowserAcceleratorKeysEnabled=false;
            core.Settings.AreDevToolsEnabled=Environment.GetEnvironmentVariable("PARCEL_DEVTOOLS")=="1";
            core.WebMessageReceived+=(s,e)=>{try{receive(e.TryGetWebMessageAsString());}catch(Exception x){failed(x);}};
            // Dropped files or links must never navigate away from the interface.
            core.NavigationStarting+=(s,e)=>{if(!e.Uri.StartsWith("data:",StringComparison.Ordinal)&&!e.Uri.StartsWith("about:",StringComparison.Ordinal))e.Cancel=true;};
            core.NewWindowRequested+=(s,e)=>e.Handled=true;
            core.NavigationCompleted+=(s,e)=>{Ready=true;ready();};
            core.NavigateToString(html);
        } catch(Exception e){failed(e);}
    }
    // Kept in its own method so the WebView2 assembly is only loaded after Parcel registered where to find it.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    public static void UseLoader(string folder){CoreWebView2Environment.SetLoaderDllFolderPath(folder);}
    public void Post(string json){if(Ready)View.CoreWebView2.PostWebMessageAsString(json);}
}

sealed partial class Parcel {
    static readonly string WebLib=Path.Combine(Data,"webview2",WebBridge.SdkVersion);
    // WebView2 SDK files are embedded resources. They are unpacked next to the user data and loaded from there.
    static void PrepareWebView(){
        Directory.CreateDirectory(WebLib);
        foreach(var name in new[]{"Microsoft.Web.WebView2.Core.dll","Microsoft.Web.WebView2.WinForms.dll","WebView2Loader.dll"}){
            string target=Path.Combine(WebLib,name);
            using(var stream=typeof(Parcel).Assembly.GetManifestResourceStream(name)){
                if(stream==null)throw new IOException("Missing "+name);
                if(File.Exists(target)&&new FileInfo(target).Length==stream.Length)continue;
                using(var file=File.Create(target+".part"))stream.CopyTo(file);
            }
            if(File.Exists(target))File.Delete(target);
            File.Move(target+".part",target);
        }
        AppDomain.CurrentDomain.AssemblyResolve+=(s,e)=>{
            var name=new AssemblyName(e.Name).Name+".dll";
            var path=Path.Combine(WebLib,name);
            return File.Exists(path)?Assembly.LoadFrom(path):null;
        };
        WebBridge.UseLoader(WebLib);
    }
    static string ReadResource(string name){
        using(var stream=typeof(Parcel).Assembly.GetManifestResourceStream(name))
        using(var reader=new StreamReader(stream))return reader.ReadToEnd();
    }

    WebBridge web;
    bool dirty=true;
    string updateMessage;
    sealed class PathCheck { public string Path; public bool Exists; public int At; }
    readonly Dictionary<string,PathCheck> pathCache=new Dictionary<string,PathCheck>();

    bool JobPathExists(Job j){
        if(String.IsNullOrEmpty(j.Path))return false;
        int now=Environment.TickCount;
        PathCheck c;
        if(pathCache.TryGetValue(j.Id,out c)&&c.Path==j.Path&&unchecked((uint)(now-c.At))<10000)return c.Exists;
        bool exists=File.Exists(j.Path)||Directory.Exists(j.Path);
        pathCache[j.Id]=new PathCheck{Path=j.Path,Exists=exists,At=now};
        return exists;
    }
    void EnsureSurface(){
        if(web!=null)return;
        BuildSurface();
    }
    [System.Runtime.InteropServices.DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd,int attr,ref int value,int size);
    static bool SystemDark(){
        try {using(var k=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize")){var v=k==null?null:k.GetValue("AppsUseLightTheme");return v is int&&(int)v==0;}}
        catch(Exception){return false;}
    }
    bool DarkLook(){return prefs.Theme=="dark"||(prefs.Theme!="light"&&SystemDark());}
    // Title bar and the colour behind the page follow the chosen look, so there is no white flash or light frame in dark mode.
    void ApplyLook(){
        bool dark=DarkLook();
        BackColor=dark?Color.FromArgb(14,15,17):Color.White;
        if(!IsHandleCreated)return;
        int on=dark?1:0;
        try {if(DwmSetWindowAttribute(Handle,20,ref on,4)!=0)DwmSetWindowAttribute(Handle,19,ref on,4);}catch(Exception){}
    }
    object diskView;int diskAt;
    object DiskView(){
        int now=Environment.TickCount;
        if(diskView!=null&&unchecked((uint)(now-diskAt))<10000)return diskView;
        diskAt=now;diskView=ReadDisk();return diskView;
    }
    object ReadDisk(){
        try {
            string folder=DefaultFolder();
            var root=Path.GetPathRoot(Path.GetFullPath(folder));
            if(String.IsNullOrEmpty(root)||root.StartsWith(@"\\"))return null;
            var d=new DriveInfo(root);
            if(!d.IsReady)return null;
            return new {name=root.TrimEnd('\\'),free=SizeOf(d.AvailableFreeSpace),total=SizeOf(d.TotalSize),used=d.TotalSize>0?Math.Round(100.0*(d.TotalSize-d.AvailableFreeSpace)/d.TotalSize,1):0};
        } catch(Exception){return null;}
    }
    void BuildSurface(){
        Size=new Size(1080,700);MinimumSize=new Size(820,520);
        ApplyLook();
        HandleCreated+=(s,e)=>ApplyLook();
        Microsoft.Win32.SystemEvents.UserPreferenceChanged+=(s,e)=>{if(String.IsNullOrEmpty(prefs.Theme)&&IsHandleCreated){BeginInvoke((Action)(()=>{ApplyLook();dirty=true;PushState();}));}};
        web=new WebBridge(ReadResource("ui.html"),Path.Combine(Data,"webview2-data"),OnWebMessage,()=>{dirty=true;PushState();},
            e=>{Log("UI",e.ToString());if(!web.Ready)ShowWebError(e);});
        Controls.Add(web.View);
    }
    void ShowWebError(Exception e){
        var label=new Label{Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleCenter,Font=new Font("Segoe UI",11),
            Text="Parcel needs Microsoft Edge WebView2 Runtime to show its window.\nInstall it from https://go.microsoft.com/fwlink/p/?LinkId=2124703 and reopen Parcel.\n\n"+e.Message};
        Controls.Add(label);label.BringToFront();
    }

    // Engine hooks: any change marks the view dirty; the timer pushes at most two updates per second.
    void Draw(){dirty=true;}
    void UpdateProgress(Job job){dirty=true;}
    void UpdateGuide(){dirty=true;}
    void ShowUpdate(string message,string tag){updateMessage=message;if(tag!=null)offeredTag=tag;dirty=true;}
    void ShowToast(string text){ShowToast(text,null);}
    void ShowToast(string text,string path){
        if(web!=null&&web.Ready)web.Post(Json.Serialize(new {type="notice",text,path}));
    }
    void OpenSettingsPanel(){EnsureSurface();if(web!=null)web.Post(Json.Serialize(new {type="openSettings"}));}

    static string StatusKey(Job j){
        switch(j.Status){
            case "Downloading":return "downloading";
            case "Queued":return "queued";
            case "Paused":return "paused";
            case "Failed":return "failed";
            default:return "done";
        }
    }
    string ProfileName(string dir){
        if(dir==ManualProfile)return "Added in Parcel";
        if(String.IsNullOrEmpty(dir))return "Chrome";
        ProfilePref p;
        if(prefs.Profiles!=null&&prefs.Profiles.TryGetValue(dir,out p)&&!String.IsNullOrWhiteSpace(p.Name))return p.Name;
        var found=profiles.FirstOrDefault(x=>x.Dir==dir);
        return found!=null?found.ChromeName:dir;
    }
    bool IsOff(string dir){ProfilePref p;return !String.IsNullOrEmpty(dir)&&prefs.Profiles!=null&&prefs.Profiles.TryGetValue(dir,out p)&&p.Off;}
    bool HiddenInAll(string dir){ProfilePref p;return !String.IsNullOrEmpty(dir)&&prefs.Profiles!=null&&prefs.Profiles.TryGetValue(dir,out p)&&p.HideInAll;}
    static readonly System.Text.RegularExpressions.Regex AudioFileExt=new System.Text.RegularExpressions.Regex(@"\.(mp3|wav|flac|ogg|opus|m4a|aac)$",System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    static string SiteOf(string url){
        Uri u;
        if(String.IsNullOrEmpty(url)||!Uri.TryCreate(url,UriKind.Absolute,out u)||String.IsNullOrEmpty(u.Host))return null;
        var h=u.Host;return h.StartsWith("www.",StringComparison.OrdinalIgnoreCase)?h.Substring(4):h;
    }
    object JobView(Job j){
        Run r;
        active.TryGetValue(j.Id,out r);
        bool engineSpeed=j.Video||!String.IsNullOrEmpty(j.Kind);
        long rate=r==null?0:(engineSpeed?System.Threading.Interlocked.Read(ref r.Speed):r.Rate);
        long eta=r==null?-1:(j.Video?System.Threading.Interlocked.Read(ref r.Eta):(rate>0&&j.Total>j.Bytes?(j.Total-j.Bytes)/rate:-1));
        string detail;
        if(j.Status=="Complete")detail=SizeOf(j.Bytes)+(j.ElapsedSeconds>0?" · "+Duration(j.ElapsedSeconds):"");
        else if(j.Status=="Failed")detail=j.Error??"Download failed";
        else if(j.Bytes>0)detail=SizeOf(j.Bytes)+(j.Total>0?" / "+SizeOf(j.Total):"")+(r!=null&&r.Note!=null&&!String.IsNullOrEmpty(j.Kind)?" · "+r.Note:"");
        else if(j.Status=="Downloading")detail=r!=null&&r.Note!=null?r.Note:j.Video&&helperBusy?"Waiting for video helpers":j.Audio?"Finding audio":j.Video?"Finding video":"Connecting";
        else detail=j.Total>0?SizeOf(j.Total):"";
        bool isAudio=j.Audio||AudioFileExt.IsMatch(j.Name??"");
        return new {
            id=j.Id,name=j.Name,status=StatusKey(j),audio=isAudio,video=!isAudio&&(j.Video||j.Name.EndsWith(".mp4",StringComparison.OrdinalIgnoreCase)||j.Name.EndsWith(".webm",StringComparison.OrdinalIgnoreCase)||j.Name.EndsWith(".mkv",StringComparison.OrdinalIgnoreCase)),
            detail,pct=j.Total>0?Math.Min(100,j.Bytes*100.0/j.Total):-1,
            size=j.Total>0?SizeOf(j.Total):j.Status=="Complete"&&j.Bytes>0?SizeOf(j.Bytes):"",site=SiteOf(j.Page)??SiteOf(j.Url)??"",took=j.Status=="Complete"&&j.ElapsedSeconds>0?Duration(j.ElapsedSeconds):"",
            speed=rate>0?SizeOf(rate)+"/s":"",rate,eta=eta>=0?Duration(eta)+" left":"",
            profile=String.IsNullOrEmpty(j.Profile)?"":j.Profile,profileName=ProfileName(j.Profile),
            error=j.Error,hasPage=HttpUrl(j.Page),canRelink=String.IsNullOrEmpty(j.Kind)&&!j.Video&&j.Status!="Complete",canOpen=j.Status=="Complete"&&JobPathExists(j),hideInAll=HiddenInAll(j.Profile),queue=j.QueuePos
        };
    }
    void PushState(){
        if(web==null||!web.Ready||!dirty||!Visible||WindowState==FormWindowState.Minimized)return;
        dirty=false;
        // Connected profiles get a tab and a settings card. Turned-off profiles leave the main screen
        // and wait in the "add" list together with profiles that do not have the extension yet.
        var connected=profiles.Where(p=>p.Installed&&!IsOff(p.Dir)).ToList();
        var cards=connected.Select(p=>new {dir=p.Dir,name=ProfileName(p.Dir),chromeName=p.ChromeName,folder=ProfileFolder(p.Dir),hideInAll=HiddenInAll(p.Dir)}).ToList();
        var others=profiles.Where(p=>!connected.Contains(p)).Select(p=>new {dir=p.Dir,name=p.ChromeName,off=p.Installed&&IsOff(p.Dir)}).ToList();
        var tabs=cards.Select(c=>(object)new {dir=c.dir,name=c.name}).ToList();
        string banner=null,bannerKind=null;
        if(offeredTag!=null&&!applyingUpdate){bannerKind="update";banner="Parcel "+offeredTag.Substring(1)+" is available. It installs in a few seconds and reopens by itself.";}
        else if(helperBusy&&!File.Exists(VideoTool("yt-dlp.exe"))){bannerKind="helpers";banner=(helperStatus??"Preparing video helpers")+" · one-time download of yt-dlp, Deno and FFmpeg";}
        else if(!extensionLoaded&&profiles.Count>0){bannerKind="setup";banner="Connect Parcel to Chrome: open Settings and press Add next to a Chrome profile.";}
        web.Post(Json.Serialize(new {
            type="state",version=CurrentVersion().ToString(3),
            jobs=jobs.Where(j=>!IsOff(j.Profile)).Reverse().Select(JobView).ToArray(), // newest first
            tabs,profiles=cards,addable=others,
            banner,bannerKind,updateMessage,offered=offeredTag,applying=applyingUpdate,
            settings=new {parallel=Parallel(),connections=AutoConnections()?0:Connections(),startup=StartupEnabled(),notify=!prefs.Quiet,minSize=prefs.MinSizeMB,theme=prefs.Theme??""},
            dark=DarkLook(),disk=DiskView(),
            canPauseAll=jobs.Any(j=>j.Status=="Downloading"||j.Status=="Queued"),canResumeAll=jobs.Any(j=>j.Status=="Paused")
        }));
    }

    Job[] Find(Dictionary<string,object> m){
        var ids=new HashSet<string>();
        object list;
        if(m.TryGetValue("ids",out list)&&list is System.Collections.IEnumerable)foreach(var o in (System.Collections.IEnumerable)list)ids.Add(Convert.ToString(o));
        var one=Value(m,"id");if(one.Length>0)ids.Add(one);
        return jobs.Where(j=>ids.Contains(j.Id)).ToArray();
    }
    void OnWebMessage(string text){
        var m=Json.Deserialize<Dictionary<string,object>>(text);
        var group=Find(m);
        var job=group.FirstOrDefault();
        string dir=Value(m,"dir");
        switch(Value(m,"cmd")){
            case "ready":dirty=true;PushState();break;
            case "primary":
                if(job==null)break;
                if(IsActive(job))PauseJob(job);
                else if(job.Status=="Queued"){jobs.Remove(job);jobs.Insert(0,job);if(job.QueuePos>0){job.QueuePos=0;foreach(var q in jobs.Where(x=>x.QueuePos>0))q.QueuePos++;job.QueuePos=1;Renumber();}Save();Draw();}
                else if(job.Status=="Paused"||job.Status=="Failed")ResumeJob(job);
                else OpenLocation(job.Path);
                break;
            case "open":if(job!=null)OpenJob(job);break;
            case "theme":{var t=Value(m,"value");prefs.Theme=t=="dark"||t=="light"?t:null;SavePrefs();ApplyLook();Draw();break;}
            case "resumeAll":ResumeAll();break;
            case "pauseAll":PauseAll();break;
            case "show":if(job!=null)OpenLocation(job.Path);break;
            case "pause":foreach(var j in group)PauseJob(j);break;
            case "resume":foreach(var j in group)ResumeJob(j);break;
            case "queueAdd":{
                int last=jobs.Count==0?0:jobs.Max(x=>x.QueuePos);
                foreach(var j in group)if(j.Status!="Complete"&&j.QueuePos==0)j.QueuePos=++last;
                Renumber();Save();Draw();break;
            }
            case "queueRemove":foreach(var j in group)j.QueuePos=0;Renumber();Save();Draw();break;
            case "queueOrder":{
                // The ids arrive in their new order; they take over the places they held before, so hidden files keep theirs.
                var slots=group.Where(j=>j.QueuePos>0).Select(j=>j.QueuePos).OrderBy(x=>x).ToList();
                var order=new List<string>();
                object list;
                if(m.TryGetValue("ids",out list)&&list is System.Collections.IEnumerable)foreach(var o in (System.Collections.IEnumerable)list)order.Add(Convert.ToString(o));
                int k=0;
                foreach(var id in order){var j=group.FirstOrDefault(x=>x.Id==id&&x.QueuePos>0);if(j!=null&&k<slots.Count)j.QueuePos=slots[k++];}
                Renumber();Save();Draw();break;
            }
            case "remove":RemoveJobs(group);break;
            case "delete":DeleteJobs(group);break;
            case "copy":ClipboardJobs(group,false);ShowToast(group.Length==1?"Copied. Paste it in File Explorer.":group.Length+" files copied. Paste them in File Explorer.");break;
            case "cut":ClipboardJobs(group,true);break;
            case "copyAddress":if(job!=null)Clipboard.SetText(job.Url);break;
            case "openPage":if(job!=null&&HttpUrl(job.Page))System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(job.Page){UseShellExecute=true});break;
            case "add":{
                int n=AddText(Value(m,"text"),false);
                ShowToast(n>0?"Added "+n+(n==1?" download":" downloads"):"Paste or drop a web, FTP, magnet, eD2k or Thunder link.");
                break;
            }
            case "minsize":{int v;if(Int32.TryParse(Value(m,"value"),out v)){prefs.MinSizeMB=Math.Max(0,Math.Min(10000,v));SavePrefs();Draw();}break;}
            case "connections":{int v;if(Int32.TryParse(Value(m,"value"),out v)){prefs.Connections=Math.Max(0,Math.Min(64,v));SavePrefs();Draw();}break;}
            case "parallel":{int v;if(Int32.TryParse(Value(m,"value"),out v)){prefs.Parallel=Math.Max(1,Math.Min(5,v));SavePrefs();Draw();}break;}
            case "startup":SetStartup(Value(m,"value")=="True");Draw();break;
            case "notify":prefs.Quiet=Value(m,"value")!="True";SavePrefs();Draw();break;
            case "rename":{var name=Value(m,"name").Trim();PrefFor(dir).Name=name.Length==0?null:name.Substring(0,Math.Min(40,name.Length));SavePrefs();Draw();break;}
            case "profileOff":PrefFor(dir).Off=true;SavePrefs();Draw();ShowToast(ProfileName(dir)+" is turned off. Add it again in Settings to turn it back on.");break;
            case "profileOn":PrefFor(dir).Off=false;SavePrefs();Draw();break;
            case "profileAdd":{
                var known=profiles.FirstOrDefault(p=>p.Dir==dir);
                if(known!=null&&known.Installed){PrefFor(dir).Off=false;SavePrefs();Draw();ShowToast(ProfileName(dir)+" is back in Parcel.");}
                else AddProfile(dir);
                break;
            }
            case "toggleAll":{var pref=PrefFor(dir);pref.HideInAll=!pref.HideInAll;SavePrefs();Draw();break;}
            case "chooseFolder":ChooseFolder(dir);break;
            case "openFolder":{var folder=ProfileFolder(dir);Directory.CreateDirectory(folder);System.Diagnostics.Process.Start("explorer.exe",Arg(folder));break;}
            case "checkUpdate":CheckUpdate(false);break;
            case "updateNow":if(offeredTag!=null)ApplyUpdate(offeredTag);break;
            case "openLog":OpenLog();break;
            case "relink":if(job!=null)Relink(job,Value(m,"url").Trim());break;
        }
    }
    // Change link: a fresh address for an unfinished web download. The bytes already on disk are kept
    // when the new address serves a file of the same size (checked when the download continues).
    void Relink(Job j,string url){
        if(!HttpUrl(url)){ShowToast("Paste an HTTP or HTTPS link.");return;}
        if(!String.IsNullOrEmpty(j.Kind)||j.Video||j.Status=="Complete")return;
        Run r;
        bool running=active.TryGetValue(j.Id,out r);
        j.Url=url;j.Relinked=true;j.Error=null;j.Page=null;j.Referer=null;j.Origin=null;
        if(running){r.ResumeAfter=true;PauseJob(j);}
        else if(j.Status=="Paused"||j.Status=="Failed")j.Status="Queued";
        Log(j.Id,"Link changed to "+url);
        Save();Draw();
        ShowToast(j.Bytes>0?"Link changed. The download continues from "+SizeOf(j.Bytes)+".":"Link changed.");
    }
    void ChooseFolder(string dir){
        using(var pick=new FolderBrowserDialog{Description="Downloads from "+ProfileName(dir)+" are saved here.",SelectedPath=ProfileFolder(dir)}){
            if(pick.ShowDialog(this)!=DialogResult.OK)return;
            PrefFor(dir).Folder=pick.SelectedPath;SavePrefs();Draw();
        }
    }
    bool? startupCached;
    static string StartupLink(){
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup),"Parcel.lnk");
    }
    static string ShortcutTarget(string lnk){
        try {
            if(!File.Exists(lnk))return null;
            Type type=Type.GetTypeFromProgID("WScript.Shell");
            object shell=Activator.CreateInstance(type);
            object link=type.InvokeMember("CreateShortcut",BindingFlags.InvokeMethod,null,shell,new object[]{lnk});
            return Convert.ToString(link.GetType().InvokeMember("TargetPath",BindingFlags.GetProperty,null,link,null));
        } catch(Exception){return null;}
    }
    static bool IsStartupValid(){
        string target=ShortcutTarget(StartupLink());
        return !String.IsNullOrEmpty(target)&&String.Equals(target,Application.ExecutablePath,StringComparison.OrdinalIgnoreCase)&&File.Exists(target);
    }
    bool StartupEnabled(){
        if(!startupCached.HasValue)startupCached=IsStartupValid();
        return startupCached.Value;
    }
    static void WriteStartupLink(string startup){
        Type type=Type.GetTypeFromProgID("WScript.Shell");
        object shell=Activator.CreateInstance(type);
        var flags=BindingFlags.InvokeMethod;
        object link=type.InvokeMember("CreateShortcut",flags,null,shell,new object[]{startup});
        var lt=link.GetType();
        lt.InvokeMember("TargetPath",BindingFlags.SetProperty,null,link,new object[]{Application.ExecutablePath});
        lt.InvokeMember("WorkingDirectory",BindingFlags.SetProperty,null,link,new object[]{Path.GetDirectoryName(Application.ExecutablePath)});
        lt.InvokeMember("Arguments",BindingFlags.SetProperty,null,link,new object[]{"--tray"});
        lt.InvokeMember("Save",flags,null,link,null);
    }
    // Self-heals Parcel.lnk when the app folder was moved or renamed, just like RegisterHost does for Chrome.
    void RepairStartup(){
        if(!String.IsNullOrEmpty(Environment.GetEnvironmentVariable("PARCEL_DATA")))return;
        string startup=StartupLink();
        if(!File.Exists(startup)||IsStartupValid()){startupCached=IsStartupValid();return;}
        try {
            WriteStartupLink(startup);
            startupCached=true;
            Log("STARTUP","Updated startup shortcut to "+Application.ExecutablePath);
        } catch(Exception e){startupCached=false;Log("STARTUP",e.Message);}
    }
    void SetStartup(bool on){
        string startup=StartupLink();
        try {
            if(on)WriteStartupLink(startup);
            else if(File.Exists(startup))File.Delete(startup);
            startupCached=IsStartupValid();
        } catch(Exception err){startupCached=null;ShowToast(err.Message);}
    }
}
