using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: System.Reflection.AssemblyVersion("2.0.1.0")]
[assembly: System.Reflection.AssemblyProduct("Parcel")]
[assembly: System.Reflection.AssemblyFileVersion("2.0.1.0")]

sealed class Job {
    public string Id {get;set;}
    public string Url {get;set;}
    public string Page {get;set;}
    public string Name {get;set;}
    public string Path {get;set;}
    public string Status {get;set;}
    public string Validator {get;set;}
    public bool Video {get;set;}
    public bool Audio {get;set;}
    public int Bitrate {get;set;}
    public int Height {get;set;}
    public double ElapsedSeconds {get;set;}
    public long Bytes {get;set;}
    public long Total {get;set;}
    public string Error {get;set;}
    // Netscape cookie text from Chrome, protected with Windows DPAPI for the current user. Cleared when the job completes.
    public string Cookies {get;set;}
    public string Agent {get;set;}
    // Referer and Origin Chrome sent when the player loaded this address; some CDNs refuse requests without them.
    public string Referer {get;set;}
    public string Origin {get;set;}
    // Length in seconds of the stream Chrome saw; 0 when unknown. Lets a refreshed link prove it found the same video.
    public int Duration {get;set;}
    // Taken over from a Chrome download. Chrome keeps its paused copy until Parcel has the file, so a web page
    // instead of the file is an error here (not a reason to look for a video).
    public bool Captured {get;set;}
    // Rename the finished video to the title reported by yt-dlp.
    public bool AutoName {get;set;}
    // Chrome profile folder name ("Default", "Profile 1"), "parcel" for links added in the app, empty when unknown.
    public string Profile {get;set;}
    // Place in the user's queue (1 = next); 0 = not queued. The queue downloads one file at a time, in this order.
    public int QueuePos {get;set;}
    // The .part file was written by several connections at once; only its map in Data\parts says which bytes are real.
    public bool Split {get;set;}
    // "bt" (torrent or magnet), "ftp" or "ed2k"; empty for web downloads and videos.
    public string Kind {get;set;}
    // The user gave a fresh link for this unfinished file. Bytes already received are kept when the new link
    // serves a file of the same size, so the old ETag is not asked for.
    public bool Relinked {get;set;}
}

sealed class Run {
    public Job Job;
    public volatile bool Pause, Cancel;
    public long Bytes, Total, Speed, Eta=-1, LastBytes, Rate;
    public readonly Stopwatch Clock=new Stopwatch();
    public Process Proc;
    // Cancelled because Chrome took the download back: remove only this job's own .part file.
    public bool ExactCleanup;
    // Short state shown under the name while no bytes arrive yet (helper download, peers, sources).
    public volatile string Note;
    // Paused only to take a new link: queue it again once it has stopped.
    public bool ResumeAfter;
    public CookieContainer Cookies;
}

sealed class Prefs {
    public string Folder {get;set;}
    public int Parallel {get;set;}
    // Chrome downloads smaller than this (MB) stay in Chrome; 0 = every size goes to Parcel.
    public int MinSizeMB {get;set;}
    // Connections per file for large files that allow byte ranges; 0 = default (4), 1 = one connection.
    public int Connections {get;set;}
    // Servers that refused extra connections: how many they accepted. Raised again after a clean download.
    public Dictionary<string,int> HostConnections {get;set;}
    // Auto mode: the number of connections that last gave the best speed on each server.
    public Dictionary<string,int> HostBest {get;set;}
    // Set once Auto became the default, so a number chosen before 1.7.7 switches to Auto one time only.
    public bool AutoDefault {get;set;}
    public long HelperChecked {get;set;}
    public bool Quiet {get;set;}
    // Window look: "dark", "light", or empty to follow Windows.
    public string Theme {get;set;}
    public Dictionary<string,ProfilePref> Profiles {get;set;}
    public Dictionary<string,string> Instances {get;set;}
}

sealed class HtmlPageException : Exception {}

sealed partial class Parcel : Form {
    const string Host = "com.parcel.downloads";
    static readonly string Root = AppDomain.CurrentDomain.BaseDirectory;
    // PARCEL_DATA runs a separate test profile next to the everyday one.
    static readonly string Data = String.IsNullOrEmpty(Environment.GetEnvironmentVariable("PARCEL_DATA"))
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Parcel") : Environment.GetEnvironmentVariable("PARCEL_DATA");
    static readonly string Instance = @"Local\Parcel.Downloads"+(String.IsNullOrEmpty(Environment.GetEnvironmentVariable("PARCEL_DATA"))?"":"."+Math.Abs(Environment.GetEnvironmentVariable("PARCEL_DATA").ToLowerInvariant().GetHashCode()));
    static readonly string Inbox = Path.Combine(Data, "inbox");
    static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
    static readonly Color Teal = ColorTranslator.FromHtml("#084859");
    static readonly Color Cream = ColorTranslator.FromHtml("#FFFCF9");
    readonly List<Job> jobs = new List<Job>();
    readonly NotifyIcon tray = new NotifyIcon();
    readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
    readonly Dictionary<string,Run> active=new Dictionary<string,Run>();
    Prefs prefs=new Prefs();
    bool exiting;
    string notificationPath;
    int ticks;
    bool IsActive(Job j){return j!=null&&active.ContainsKey(j.Id);}
    // 0 = Auto: start from what worked on the server last time and add connections while the speed keeps rising.
    bool AutoConnections(){return prefs.Connections<=0;}
    int Connections(){return AutoConnections()?64:Math.Max(1,Math.Min(64,prefs.Connections));}
    int Parallel(){return Math.Max(1,Math.Min(5,prefs.Parallel<=0?3:prefs.Parallel));}
    string DefaultFolder(){
        return !String.IsNullOrWhiteSpace(prefs.Folder)?prefs.Folder:Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Downloads");
    }
    void LoadPrefs(){
        try {string path=Path.Combine(Data,"settings.json");if(File.Exists(path))prefs=Json.Deserialize<Prefs>(File.ReadAllText(path))??new Prefs();}
        catch(Exception e){Log("SETTINGS",e.Message);}
        if(!prefs.AutoDefault){prefs.AutoDefault=true;prefs.Connections=0;SavePrefs();}
    }
    void SavePrefs(){
        try {File.WriteAllText(Path.Combine(Data,"settings.json"),Json.Serialize(prefs));}catch(Exception e){Log("SETTINGS",e.Message);}
    }
    static string Protect(string text){
        if(String.IsNullOrEmpty(text))return null;
        return Convert.ToBase64String(System.Security.Cryptography.ProtectedData.Protect(Encoding.UTF8.GetBytes(text),null,System.Security.Cryptography.DataProtectionScope.CurrentUser));
    }
    static string Unprotect(string value){
        if(String.IsNullOrEmpty(value))return null;
        try {return Encoding.UTF8.GetString(System.Security.Cryptography.ProtectedData.Unprotect(Convert.FromBase64String(value),null,System.Security.Cryptography.DataProtectionScope.CurrentUser));}
        catch(Exception){return null;}
    }

    [STAThread]
    static void Main(string[] args) {
        Directory.CreateDirectory(Data);
        Directory.CreateDirectory(Inbox);
        if (args.Length > 0 && args[0].StartsWith("chrome-extension://", StringComparison.Ordinal)) {
            Native(args[0]); return;
        }
        int wait=Array.IndexOf(args,"--wait-pid");
        if(wait>=0&&wait+1<args.Length){
            int pid;
            if(Int32.TryParse(args[wait+1],out pid))try{using(var old=Process.GetProcessById(pid))old.WaitForExit(20000);}catch(ArgumentException){}
        }
        bool first;
        using (var one = new Mutex(true, Instance, out first)) {
            if (!first) {
                if (!args.Contains("--tray")) SignalShow();
                return;
            }
            CleanOldFiles();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            // Log UI errors instead of stacking message boxes, which could leave a hidden window stuck behind a modal box.
            Application.ThreadException+=(sender,e)=>Log("UI",e.Exception.ToString());
            AppDomain.CurrentDomain.UnhandledException+=(sender,e)=>Log("CRASH",Convert.ToString(e.ExceptionObject));
            Log("START","Parcel "+typeof(Parcel).Assembly.GetName().Version.ToString(3));
            try { ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072 | (SecurityProtocolType)12288; }
            catch { ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; }
            ServicePointManager.DefaultConnectionLimit = 1024; // default is 2 per server, too few for split downloads
            ServicePointManager.Expect100Continue = false;
            ServicePointManager.UseNagleAlgorithm = false;
            try {PrepareWebView();} catch(Exception e){Log("UI",e.ToString());}
            var window=new Parcel(args.Contains("--tray"));
            if(args.Contains("--updated")||args.Contains("--update-failed"))window.Shown+=(sender,e)=>window.ShowUpdateToast(args.Contains("--updated"));
            Application.Run(window);
        }
    }

    static string Value(Dictionary<string,object> d,string k) {
        object v; return d.TryGetValue(k,out v) ? Convert.ToString(v) : "";
    }
    static bool HttpUrl(string address) {
        Uri uri; return Uri.TryCreate(address,UriKind.Absolute,out uri) && (uri.Scheme=="http" || uri.Scheme=="https");
    }
    static void Native(string origin) {
        var input=Console.OpenStandardInput();
        var output=Console.OpenStandardOutput();
        try {
            var manifest=Json.Deserialize<Dictionary<string,object>>(File.ReadAllText(Path.Combine(Data,"host.json")));
            var allowed=(System.Collections.IEnumerable)manifest["allowed_origins"];
            if(!allowed.Cast<object>().Any(a=>String.Equals(Convert.ToString(a),origin,StringComparison.Ordinal))) return;
            var reader=new BinaryReader(input,Encoding.UTF8);
            int length=reader.ReadInt32();
            if(length<1 || length>1024*1024) return;
            var bytes=reader.ReadBytes(length);
            if(bytes.Length!=length)return;
            var d=Json.Deserialize<Dictionary<string,object>>(Encoding.UTF8.GetString(bytes));
            string op=Value(d,"op");
            string profile=ResolveProfile(Value(d,"instance"),ReadPrefs());
            var stored=ReadPrefs();
            ProfilePref pref;
            bool off=profile.Length>0&&stored.Profiles!=null&&stored.Profiles.TryGetValue(profile,out pref)&&pref.Off;
            if(off&&(op=="download"||op=="formats"))throw new InvalidOperationException("Parcel is turned off for this Chrome profile. Turn it on in Parcel Settings.");
            long minBytes=(long)Math.Max(0,stored.MinSizeMB)*1024*1024;
            if(op=="download") {
                if(!Addable(Value(d,"url"))) throw new InvalidDataException("Invalid URL");
                if(Value(d,"capture")=="True"&&minBytes>0){
                    long size;
                    if(!Int64.TryParse(Value(d,"size"),out size)||size<minBytes){
                        Reply(output,new {ok=false,error="Below minimum file size.",minSize=minBytes});
                        return;
                    }
                }
                // Cookies never reach the disk in plain text.
                d["cookies"]=Protect(Value(d,"cookies"));
                string id=Guid.NewGuid().ToString("N");
                string temp=Path.Combine(Inbox,id+".tmp");
                File.WriteAllText(temp,Json.Serialize(d));
                File.Move(temp,Path.ChangeExtension(temp,".json"));
                // The queue file waits in the inbox; a closed Parcel starts quietly in the tray and picks it up.
                StartIfNeeded("--tray");
                Log("CHROME",op);
                Reply(output,new {ok=true,id,minSize=minBytes});
                return;
            } else if(op=="formats") {
                string url=Value(d,"url");
                if(!HttpUrl(url))throw new InvalidDataException("Invalid video URL.");
                Reply(output,VideoFormats(url,Value(d,"page"),Value(d,"cookies"),Value(d,"agent"),Value(d,"referer"),Value(d,"origin")));
                return;
            } else if(op=="drop") {
                // Chrome keeps the download after all: withdraw Parcel's copy so there are not two.
                string id=Value(d,"id");
                if(!Regex.IsMatch(id??"",@"^[0-9a-f]{32}$"))throw new InvalidDataException("Invalid job.");
                var queued=Path.Combine(Inbox,id+".json");
                var folder=Path.Combine(Data,"drop");
                Directory.CreateDirectory(folder);
                // The signal is written even when the inbox file is still there: Parcel may already have read it.
                File.WriteAllText(Path.Combine(folder,id),"");
                if(File.Exists(queued)){File.Delete(queued);Reply(output,new {ok=true,dropped=true});return;}
                StartIfNeeded("--tray");
                Reply(output,new {ok=true,dropped=false,pending=true});
                return;
            } else if(op=="job") {
                // Lets the extension keep Chrome's paused copy until Parcel has really started receiving the file.
                Reply(output,JobState(Value(d,"id")));
                return;
            } else if(op=="show") {
                if(!StartIfNeeded(""))SignalShow();
            } else if(op=="update") { StartIfNeeded(""); File.WriteAllText(Path.Combine(Data,"update"), ""); }
            else if(op=="ping") {
                bool running=IsRunning();
                Reply(output,new {ok=running,off,error=running?null:"Parcel is not running. Click Open Parcel to start it.",version=CurrentVersion().ToString(3),
                    minSize=(long)Math.Max(0,stored.MinSizeMB)*1024*1024});
                return;
            }
            else throw new InvalidDataException("Unknown command");
            Log("CHROME",op);
            Reply(output,new {ok=true});
        } catch(Exception e) { Log("CHROME ERROR",e.Message); try { Reply(output,new {ok=false,error=e.Message}); } catch {} }
    }
    // Bytes of the file actually written so far; an empty .part (headers only) does not count as received.
    static long PartBytes(string path){
        try {var f=new FileInfo(path+".part");return f.Exists?f.Length:0;} catch(Exception){return 0;}
    }
    static object JobState(string id){
        if(!Regex.IsMatch(id??"",@"^[0-9a-f]{32}$"))return new {ok=false,error="Invalid job."};
        if(File.Exists(Path.Combine(Inbox,id+".json")))return new {ok=true,status="Queued",received=false};
        try {
            var path=Path.Combine(Data,"jobs.json");
            var list=File.Exists(path)?Json.Deserialize<List<Job>>(File.ReadAllText(path)):new List<Job>();
            var j=list.FirstOrDefault(x=>x.Id==id);
            if(j==null)return new {ok=true,status="Unknown",received=false};
            bool received=j.Status=="Complete"||(j.Status=="Downloading"&&!String.IsNullOrEmpty(j.Path)&&PartBytes(j.Path)>0);
            return new {ok=true,status=j.Status,received,error=j.Error};
        } catch(Exception e){return new {ok=true,status="Unknown",received=false,error=e.Message};}
    }
    static bool IsRunning(){
        try {using(var open=Mutex.OpenExisting(Instance)){} return true;}
        catch(WaitHandleCannotBeOpenedException){return false;}
    }
    // Starts Parcel from the browser when it is closed. WMI creates the process outside the browser's
    // native-host process tree, so it keeps running after Chrome closes the host.
    static bool StartIfNeeded(string arguments){
        if(IsRunning())return false;
        string command="\""+Application.ExecutablePath+"\""+(arguments.Length>0?" "+arguments:"");
        try {
            // A PARCEL_DATA test profile must keep its environment, which WMI does not pass on.
            if(!String.IsNullOrEmpty(Environment.GetEnvironmentVariable("PARCEL_DATA")))throw new InvalidOperationException("test profile");
            using(var process=new System.Management.ManagementClass("Win32_Process")){
                var input=process.GetMethodParameters("Create");
                input["CommandLine"]=command;
                input["CurrentDirectory"]=Root.TrimEnd('\\');
                var result=process.InvokeMethod("Create",input,null);
                if(Convert.ToInt32(result["ReturnValue"])!=0)throw new InvalidOperationException("WMI returned "+result["ReturnValue"]);
            }
        } catch(Exception e){
            Log("CHROME","WMI start failed, starting directly: "+e.Message);
            Process.Start(new ProcessStartInfo(Application.ExecutablePath,arguments){UseShellExecute=true});
        }
        for(int i=0;i<40&&!IsRunning();i++)Thread.Sleep(250);
        return true;
    }
    static void Reply(Stream output,object result) {
        var bytes=Encoding.UTF8.GetBytes(Json.Serialize(result));
        output.Write(BitConverter.GetBytes(bytes.Length),0,4);
        output.Write(bytes,0,bytes.Length);
        output.Flush();
    }
    static readonly string LogPath=Path.Combine(Data,"Parcel.log");
    static readonly object LogGate=new object();
    static string Redact(string msg){
        return Regex.Replace(msg??"",@"https?://[^\s<>]+",m=>{
            Uri uri;
            return Uri.TryCreate(m.Value,UriKind.Absolute,out uri)?uri.Scheme+"://"+uri.Host:"[URL]";
        },RegexOptions.IgnoreCase);
    }
    static void Log(string category,string msg) {
        try {
            lock(LogGate)using(var gate=new Mutex(false,@"Local\Parcel.Log")){
                bool held=false;
                try {
                    try {held=gate.WaitOne(200);} catch(AbandonedMutexException){held=true;}
                    if(!held)return;
                    if(File.Exists(LogPath)&&new FileInfo(LogPath).Length>1024*1024){
                        string old=LogPath+".previous";
                        if(File.Exists(old))File.Delete(old);
                        File.Move(LogPath,old);
                    }
                    string safe=Redact(msg).Replace("\r"," ").Replace("\n"," ");
                    if(safe.Length>8000)safe=safe.Substring(0,8000);
                    File.AppendAllText(LogPath,DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss.fff")+"Z ["+category+"] "+safe+Environment.NewLine);
                } finally {if(held)gate.ReleaseMutex();}
            }
        } catch(IOException){} catch(UnauthorizedAccessException){}
    }
    static void OpenLog(){
        Directory.CreateDirectory(Data);
        string arguments=File.Exists(LogPath)?"/select,"+Arg(LogPath):Arg(Data);
        Process.Start(new ProcessStartInfo("explorer.exe",arguments){UseShellExecute=true});
    }
    Parcel(bool hidden) {
        Text="Parcel"; BackColor=Color.FromArgb(14,15,17); ForeColor=Teal; Font=new Font("Segoe UI",10);
        Size=new Size(800,540); MinimumSize=new Size(545,360); StartPosition=FormStartPosition.CenterScreen;
        Icon=System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        LoadPrefs();
        if(!hidden)EnsureSurface();
        Resize+=(s,e)=>{if(Visible&&WindowState!=FormWindowState.Minimized)PushState();};
        tray.Icon=Icon; tray.Text="Parcel"; tray.Visible=true;
        tray.DoubleClick+=(s,e)=>ShowWindow();
        tray.BalloonTipClicked+=(s,e)=>OpenLocation(notificationPath);
        var menu=new ContextMenuStrip(); menu.Items.Add("Open Parcel",null,(s,e)=>ShowWindow());
        menu.Items.Add("Pause all",null,(s,e)=>PauseAll());
        menu.Items.Add("Resume all",null,(s,e)=>ResumeAll());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit",null,(s,e)=>{exiting=true;Close();}); tray.ContextMenuStrip=menu;
        FormClosing+=(s,e)=>{if(!exiting&&e.CloseReason==CloseReason.UserClosing){e.Cancel=true;Hide();return;}foreach(var r in active.Values){r.Pause=true;KillTree(r.Proc);}foreach(var w in watchers)w.Dispose();SaveNow();tray.Dispose();};
        startHidden=hidden;
        WatchSignals();
        ListenForShow();
        LoadJobs(); Draw(); PrepareMachine(); timer.Interval=500; timer.Tick+=(s,e)=>Tick(); timer.Start();
    }
    volatile bool signalDirty=true;
    int idleTicks;
    readonly List<FileSystemWatcher> watchers=new List<FileSystemWatcher>();
    void WatchSignals(){
        foreach(var folder in new[]{Data,Inbox,Path.Combine(Data,"drop")}){
            try {
                Directory.CreateDirectory(folder);
                var w=new FileSystemWatcher(folder){NotifyFilter=NotifyFilters.FileName|NotifyFilters.LastWrite,EnableRaisingEvents=true};
                FileSystemEventHandler hit=(s,e)=>signalDirty=true;
                w.Created+=hit;w.Changed+=hit;w.Renamed+=(s,e)=>signalDirty=true;w.Error+=(s,e)=>signalDirty=true;
                watchers.Add(w);
            } catch(Exception){signalDirty=true;}
        }
    }
    bool startHidden;
    // Starting in the tray creates the window handle without showing it, so later "show" requests never recreate the window.
    protected override void SetVisibleCore(bool value){
        if(startHidden&&!IsHandleCreated){CreateHandle();value=false;}
        base.SetVisibleCore(value);
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hWnd);
    void ShowWindow(){
        startHidden=false;
        pathCache.Clear();
        startupCached=null;
        EnsureSurface();
        if(!Visible)Show();
        if(WindowState==FormWindowState.Minimized)WindowState=FormWindowState.Normal;
        TopMost=true;TopMost=false;
        Activate();SetForegroundWindow(Handle);
        dirty=true;PushState();
    }
    static string ShowEventName(){return Instance+".Show";}
    static void SignalShow(){
        try {using(var signal=EventWaitHandle.OpenExisting(ShowEventName()))signal.Set();return;}
        catch(Exception){}
        try {File.WriteAllText(Path.Combine(Data,"show"),"");}catch(Exception){}
    }
    // Other Parcel processes (a second start, the browser extension) raise this event to bring the window up.
    void ListenForShow(){
        var signal=new EventWaitHandle(false,EventResetMode.AutoReset,ShowEventName());
        new Thread(()=>{
            while(true){
                signal.WaitOne();
                try{BeginInvoke(new Action(ShowWindow));}catch(InvalidOperationException){return;}
            }
        }){IsBackground=true}.Start();
    }
    void LoadJobs() {
        try {
            string path=Path.Combine(Data,"jobs.json");
            if(File.Exists(path)) jobs.AddRange(Json.Deserialize<List<Job>>(File.ReadAllText(path)));
            foreach(var j in jobs.Where(j=>j.Status=="Downloading")) j.Status="Paused";
        } catch(Exception e){MessageBox.Show("Could not read download history. "+e.Message,"Parcel");}
    }
    bool savePending;
    void Save(){savePending=true;}
    void SaveNow(){
        savePending=false;
        try {
            string path=Path.Combine(Data,"jobs.json"), temp=path+".tmp";
            File.WriteAllText(temp,Json.Serialize(jobs));
            if(File.Exists(path))File.Replace(temp,path,null);else File.Move(temp,path);
        } catch(Exception e){savePending=true;Log("SAVE",e.Message);}
    }
    static string SizeOf(long n){
        if(n<=0)return "—";
        if(n<1024)return n+" B";
        if(n<1048576)return (n/1024.0).ToString("0.0")+" KB";
        return n>=1073741824 ? (n/1073741824.0).ToString("0.0")+" GB" : (n/1048576.0).ToString("0.0")+" MB";
    }
    long updateBlocked;
    static string Duration(double seconds){
        var span=TimeSpan.FromSeconds(Math.Min(35999999,Math.Max(0,seconds)));
        return span.TotalHours>=1?((int)span.TotalHours)+":"+span.Minutes.ToString("00")+":"+span.Seconds.ToString("00"):span.Minutes+":"+span.Seconds.ToString("00");
    }
    void Tick(){
        try {TickCore();} catch(Exception e){Log("TICK",e.ToString());}
    }
    void TickCore(){
        AutoUpdateTick();
        if(signalDirty||++idleTicks>=10){
            signalDirty=false;idleTicks=0;
            var updateSignal=Path.Combine(Data,"update");
            if(File.Exists(updateSignal)){File.Delete(updateSignal);ShowWindow();CheckUpdate();}
            var showSignal=Path.Combine(Data,"show");
            if(File.Exists(showSignal)){File.Delete(showSignal);ShowWindow();}
            bool changed=false;
            foreach(var file in Directory.GetFiles(Inbox,"*.json").OrderBy(File.GetCreationTimeUtc)){
                try {
                    var msg=Json.Deserialize<Dictionary<string,object>>(File.ReadAllText(file));
                    string id=Path.GetFileNameWithoutExtension(file);
                    if(!jobs.Any(j=>j.Id==id)) {
                        string profile=ResolveProfile(Value(msg,"instance"),prefs);
                        ProfilePref pp;
                        string folder=prefs.Profiles!=null&&prefs.Profiles.TryGetValue(profile,out pp)&&!String.IsNullOrWhiteSpace(pp.Folder)?pp.Folder:Value(msg,"folder");
                        var job=Enqueue(Value(msg,"url"),Value(msg,"page"),Value(msg,"name"),folder,Value(msg,"video")=="True",id,ReadHeight(Value(msg,"height")),false,Value(msg,"audio")=="True",ReadBitrate(Value(msg,"bitrate")));
                        job.Profile=profile;
                        if(profile.Length>0)SavePrefs();
                        job.Cookies=Value(msg,"cookies");
                        job.Agent=Value(msg,"agent");
                        if(job.Agent.Length>400)job.Agent=null;
                        job.Referer=HttpUrl(Value(msg,"referer"))?Value(msg,"referer"):null;
                        job.Origin=OriginValue(Value(msg,"origin"));
                        job.Captured=Value(msg,"capture")=="True";
                        int duration;
                        job.Duration=Int32.TryParse(Value(msg,"duration"),out duration)&&duration>0&&duration<86400?duration:0;
                        Save(); changed=true;
                    }
                    File.Delete(file);
                } catch(Exception e) {
                    Log("QUEUE ERROR",e.ToString());
                    string failed=file+".error";
                    File.WriteAllText(failed,e.Message);
                    File.Delete(file);
                    ShowToast(e.Message);
                }
            }
            if(changed)Draw();
            DropTick();
        }
        ProfilesTick();
        if(helperBusy)UpdateGuide();
        while(updateBlocked==0) {
            // Queued files share the "at the same time" slots. The user's queue runs beside them, one file at a time.
            int lane=active.Values.Count(r=>r.Job.QueuePos>0);
            Job job=null;
            if(active.Count-lane<Parallel())
                // Downloads taken from Chrome go first: Chrome holds its paused copy until Parcel receives the file.
                job=jobs.FirstOrDefault(j=>j.Status=="Queued"&&j.QueuePos==0&&j.Captured)??jobs.FirstOrDefault(j=>j.Status=="Queued"&&j.QueuePos==0);
            if(job==null&&lane==0)job=jobs.Where(j=>j.Status=="Queued"&&j.QueuePos>0).OrderBy(j=>j.QueuePos).FirstOrDefault();
            if(job==null)break;
            Begin(job);
        }
        if(active.Count>0&&++ticks%2==0) {
            foreach(var r in active.Values.ToArray()){
                long bytes=Interlocked.Read(ref r.Bytes);
                r.Job.Bytes=bytes;
                r.Job.Total=Interlocked.Read(ref r.Total);
                long delta=Math.Max(0,bytes-r.LastBytes);
                r.Rate=delta==0?(r.Rate<1024?0:r.Rate/2):(r.Rate<=0?delta:(r.Rate*2+delta)/3);
                r.Job.ElapsedSeconds=r.Clock.Elapsed.TotalSeconds;
                r.LastBytes=bytes;
                UpdateProgress(r.Job);
            }
        }
        if(savePending)SaveNow();
        if(pendingToast!=null&&web!=null&&web.Ready&&Visible){ShowToast(pendingToast);pendingToast=null;}
        PushState();
    }
    string pendingToast;
    void PauseAll(){foreach(var r in active.Values)r.Pause=true;foreach(var j in jobs.Where(j=>j.Status=="Queued"))j.Status="Paused";Save();Draw();}
    void ResumeAll(){foreach(var j in jobs.Where(j=>j.Status=="Paused"))j.Status="Queued";Save();Draw();}
    static void KillTree(Process p){
        try {
            if(p==null||p.HasExited)return;
            var kill=Process.Start(new ProcessStartInfo("taskkill.exe","/PID "+p.Id+" /T /F"){UseShellExecute=false,CreateNoWindow=true});
            if(kill!=null)kill.WaitForExit(5000);
            if(!p.HasExited)p.Kill();
        } catch(Exception){}
    }
    static string Clean(string name){
        name=new string(name.Select(c=>Array.IndexOf(Path.GetInvalidFileNameChars(),c)>=0?'_':c).ToArray()).Trim().TrimEnd('.');
        if(name.Length>135){
            // Shorten the part before the extension so "very long name.pdf" stays a .pdf.
            var ext=Regex.Match(name,@"\.[A-Za-z0-9]{1,8}$").Value;
            name=name.Substring(0,135-ext.Length).TrimEnd('.',' ')+ext;
        }
        if(String.IsNullOrWhiteSpace(name))name="Download";
        if(Regex.IsMatch(name,@"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])([.]|$)",RegexOptions.IgnoreCase))name="_"+name;
        return name;
    }
    static int ReadHeight(string value){
        int height;
        return Int32.TryParse(value,out height)&&height>0&&height<=8640?height:0;
    }
    static int ReadBitrate(string value){
        int kbps;
        return Int32.TryParse(value,out kbps)&&kbps>=32&&kbps<=320?kbps:0;
    }
    static readonly Regex MediaFile=new Regex(@"\.(m3u8|mpd|mp4|m4v|webm|mov|mkv|flv|mp3|wav|flac|ogg|opus|m4a|aac)$",RegexOptions.IgnoreCase);
    static readonly Regex KnownFileExt=new Regex(@"\.(zip|rar|7z|exe|msi|iso|dmg|tar|gz|bz2|apk|pdf|mp4|m4v|webm|mov|mkv|flv|mp3|wav|flac|ogg|opus|m4a|aac|csv|xlsx|xls|docx|doc|pptx|ppt|txt|json|png|jpg|jpeg|webp|gif)$",RegexOptions.IgnoreCase);
    static readonly Regex ScriptExt=new Regex(@"^\.(php|asp|aspx|jsp|cgi|html|htm)$",RegexOptions.IgnoreCase);
    string UniquePath(string folder,string name){
        var path=Path.Combine(folder,name);
        int n=2;
        while(File.Exists(path)||File.Exists(path+".part")||jobs.Any(j=>String.Equals(j.Path,path,StringComparison.OrdinalIgnoreCase)))
            path=Path.Combine(folder,Path.GetFileNameWithoutExtension(name)+" ("+(n++)+")"+Path.GetExtension(name));
        return path;
    }
    Job Enqueue(string url,string page,string name,string folder,bool video,string id,int height,bool named,bool audio=false,int bitrate=0){
        url=Unwrap(url);
        string kind=PeerKind(url);
        if(kind==null&&!HttpUrl(url))throw new ArgumentException("Enter an HTTP, HTTPS, FTP, magnet, eD2k or Thunder link.");
        if(String.IsNullOrWhiteSpace(folder))folder=DefaultFolder();
        if(!Regex.IsMatch(folder,@"^[A-Za-z]:\\")||folder.StartsWith(@"\\",StringComparison.Ordinal))throw new ArgumentException("Choose an absolute local folder, such as C:\\Downloads.");
        if(kind!=null)return EnqueuePeer(url,kind,name,folder,id);
        var uri=new Uri(url);
        if(String.IsNullOrWhiteSpace(name))name=Uri.UnescapeDataString(uri.Segments.Last().Trim('/'));
        name=Clean(name);
        string defExt=audio?".mp3":".mp4";
        if(video&&!name.EndsWith(defExt,StringComparison.OrdinalIgnoreCase))name+=defExt;
        // A page title used as the name has no extension. Borrow the one from the link (even if the title contains a dot like "Vol.2").
        var linkExt=Path.GetExtension(uri.AbsolutePath);
        if(!video&&!KnownFileExt.IsMatch(name)&&Regex.IsMatch(linkExt,@"^\.[A-Za-z0-9]{1,5}$")&&!ScriptExt.IsMatch(linkExt))name+=linkExt.ToLowerInvariant();
        var path=UniquePath(folder,name);
        var job=new Job{Id=id??Guid.NewGuid().ToString("N"),Url=url,Page=page,Name=Path.GetFileName(path),Path=path,Video=video,Audio=audio,Bitrate=bitrate,Height=height,Status="Queued",
            AutoName=video&&!named&&!MediaFile.IsMatch(uri.AbsolutePath)};
        jobs.Add(job);
        return job;
    }
    void Begin(Job j){
        var r=new Run{Job=j,Bytes=j.Bytes,Total=j.Total,LastBytes=j.Bytes};
        active[j.Id]=r;
        j.ElapsedSeconds=0;r.Clock.Restart();
        j.Status="Downloading"; j.Error=null; Log(j.Id,"Starting "+(j.Video?"video":"file")+" "+j.Url); SaveNow(); Draw();
        new Thread(()=> {
            string error=null; bool finished=false;
            try {
                Directory.CreateDirectory(Path.GetDirectoryName(j.Path));
                if(!String.IsNullOrEmpty(j.Kind))Peer(r);
                else if(j.Video)VideoWithRefresh(r);
                else {
                    try {Transfer(r);}
                    catch(HtmlPageException){
                        if(j.Captured)throw new IOException("The site sent a web page instead of the file. Chrome keeps the download.");
                        // The link is a web page, not a file. Let yt-dlp find the video on it.
                        Log(j.Id,"Web page received, switching to video download");
                        Invoke(new Action(()=>{
                            j.Video=true;j.AutoName=true;
                            j.Path=UniquePath(Path.GetDirectoryName(j.Path),Path.GetFileNameWithoutExtension(j.Name)+".mp4");
                            j.Name=Path.GetFileName(j.Path);Save();Draw();
                        }));
                        Video(r);
                    }
                }
                finished=true;
            }
            catch(Exception e){error=r.Pause?null:FileError(j,e);Log(j.Id,e.ToString());}
            try {BeginInvoke(new Action(()=> {
                j.Bytes=Interlocked.Read(ref r.Bytes);j.Total=Interlocked.Read(ref r.Total);
                j.Status=finished?"Complete":r.Pause?"Paused":"Failed";j.Error=error;active.Remove(j.Id);
                if(finished){j.Cookies=null;j.Relinked=false;if(j.QueuePos>0){j.QueuePos=0;Renumber();}}
                if(!finished&&r.ResumeAfter&&!r.Cancel&&j.Status=="Paused")j.Status="Queued";
                r.Clock.Stop();j.ElapsedSeconds=r.Clock.Elapsed.TotalSeconds;
                pathCache.Remove(j.Id);
                if(r.Cancel&&!finished){jobs.Remove(j);if(r.ExactCleanup){DeleteQuietly(j.Path+".part");DeleteQuietly(MapPath(j));}else DeletePartials(j);Log(j.Id,"Canceled");SaveNow();Draw();return;}
                Log(j.Id,j.Status+" · "+j.Bytes+" bytes");
                SaveNow();Draw();if(finished)Notify(j);
            }));} catch(InvalidOperationException){}
        }){IsBackground=true}.Start();
    }
    // Errors of web downloads that a fresh link can fix say so: Change link keeps the bytes already received.
    static string FileError(Job j,Exception e){
        var web=e as WebException;
        var response=web!=null?web.Response as HttpWebResponse:null;
        if(response!=null&&response.Headers["cf-mitigated"]!=null)
            return "The site's bot check (Cloudflare) blocked the download. Open the page in Chrome, pass the check, then download again.";
        string message=Friendly(Redact(e.Message));
        if(String.IsNullOrEmpty(j.Kind)&&!j.Video&&j.Bytes>0&&LinkRefused(e.Message)&&!message.Contains("Change link"))
            message="The link has expired or was refused. Right-click the file, choose Change link and paste a fresh link; the download continues where it stopped.";
        return message;
    }
    static string Friendly(string message){
        var m=message??"";
        if(Regex.IsMatch(m,@"DRM",RegexOptions.IgnoreCase))return "This video is DRM-protected and cannot be downloaded.";
        if(Regex.IsMatch(m,@"Unsupported URL|No video formats found|no suitable formats",RegexOptions.IgnoreCase))
            return "No downloadable video found on this page. Play the video in Chrome, then use the Download button on the player or Media on this page.";
        if(Regex.IsMatch(m,@"log ?in|sign ?in|--cookies|private video|registered users|confirm your age",RegexOptions.IgnoreCase))
            return "This video needs your Chrome sign-in. Open it in Chrome while signed in and use the Download button on the player.";
        if(Regex.IsMatch(m,@"HTTP Error 403|\(403\) Forbidden|Forbidden",RegexOptions.IgnoreCase))
            return "The site refused the download (403). Refresh the page in Chrome and download again.";
        if(Regex.IsMatch(m,@"HTTP Error 404|\(404\) Not Found",RegexOptions.IgnoreCase))
            return "The link has expired or no longer exists (404). Download again from the page.";
        if(Regex.IsMatch(m,@"timed out|timeout",RegexOptions.IgnoreCase))
            return "The connection timed out. Resume to try again.";
        return message;
    }
    static CookieContainer CookieJar(string netscape){
        if(String.IsNullOrEmpty(netscape))return null;
        var jar=new CookieContainer();
        foreach(var line in netscape.Split('\n')){
            var f=line.TrimEnd('\r').Split('\t');
            if(f.Length<7||f[0].StartsWith("#",StringComparison.Ordinal))continue;
            try {jar.Add(new Cookie(f[5],f[6],f[2],f[0]){Secure=f[3]=="TRUE"});}catch(Exception){}
        }
        return jar;
    }
    const string BrowserAgent="Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";
    HttpWebRequest NewRequest(Job j,CookieContainer cookies=null){
        var request=(HttpWebRequest)WebRequest.Create(j.Url);
        request.Timeout=20000;request.ReadWriteTimeout=30000;
        request.AutomaticDecompression=DecompressionMethods.None;
        if(HttpUrl(j.Referer))request.Referer=j.Referer;
        else if(HttpUrl(j.Page))request.Referer=j.Page;
        if(j.Origin!=null)request.Headers["Origin"]=j.Origin;
        request.UserAgent=String.IsNullOrEmpty(j.Agent)?BrowserAgent:j.Agent;
        request.CookieContainer=cookies??CookieJar(Unprotect(j.Cookies))??new CookieContainer();
        return request;
    }
    void Transfer(Run r) {
        var j=r.Job;
        if(r.Cookies==null)r.Cookies=CookieJar(Unprotect(j.Cookies))??new CookieContainer();
        string partial=j.Path+".part";
        // A file split over several connections resumes from its progress map. Without a usable map its .part
        // has gaps, so the length of the file says nothing: start again from byte 0.
        if(File.Exists(MapPath(j))&&File.Exists(partial)&&!String.IsNullOrEmpty(j.Validator)){Segmented(r,null,null);return;}
        if(j.Split||File.Exists(MapPath(j))){
            DeleteQuietly(MapPath(j));DeleteQuietly(partial);j.Split=false;
            Log(j.Id,"No usable progress map for the split file; starting again");
        }
        long offset=File.Exists(partial)?new FileInfo(partial).Length:0;
        if(offset>0&&String.IsNullOrEmpty(j.Validator)&&!j.Relinked)throw new IOException("The server did not provide a resume validator. Add the URL again to restart.");
        var request=NewRequest(j,r.Cookies);
        // A new link comes from another server with its own ETag; the file size proves it is the same file.
        if(offset>0){request.AddRange(offset);if(!j.Relinked)request.Headers["If-Range"]=j.Validator;}
        using(var response=(HttpWebResponse)request.GetResponse()){
            Log(j.Id,"HTTP "+(int)response.StatusCode+" · offset "+offset+" · length "+response.ContentLength);
            if(offset==0&&(response.ContentType??"").StartsWith("text/html",StringComparison.OrdinalIgnoreCase))throw new HtmlPageException();
            if(response.StatusCode==HttpStatusCode.PartialContent) {
                var match=Regex.Match(response.Headers["Content-Range"]??"",@"^bytes (\d+)-(\d+)/(\d+)$");
                if(!match.Success||Int64.Parse(match.Groups[1].Value)!=offset||offset==0)throw new IOException("The server returned an unexpected byte range.");
                if(j.Relinked&&j.Total>0&&Int64.Parse(match.Groups[3].Value)!=j.Total)throw new IOException(DifferentFile(Int64.Parse(match.Groups[3].Value),j.Total));
                Interlocked.Exchange(ref r.Total,Int64.Parse(match.Groups[3].Value));
            } else {
                if(offset>0)throw new IOException(j.Relinked?"The new link's server cannot continue a download. Add it as a separate download."
                    :"The server did not confirm the original file can be resumed. Use Change link with a fresh link, or add the new URL as a separate download.");
                long minBytes=(long)Math.Max(0,prefs.MinSizeMB)*1024*1024;
                if(j.Captured&&minBytes>0&&response.ContentLength<minBytes)
                    throw new IOException("Smaller than the minimum file size. Chrome keeps the download.");
                Interlocked.Exchange(ref r.Total,response.ContentLength);
            }
            var etag=response.Headers["ETag"];
            if(offset>0&&!j.Relinked) {
                var remote=j.Validator.StartsWith("\"")?etag:response.Headers["Last-Modified"];
                if(remote!=null && !String.Equals(remote,j.Validator,StringComparison.Ordinal))
                    throw new IOException("The remote file has changed. Add it as a new download.");
            }
            if(offset==0)j.Validator=!String.IsNullOrEmpty(etag)&&!etag.StartsWith("W/")?etag:response.Headers["Last-Modified"];
            // Large files on servers that accept byte ranges are split over several connections.
            if(offset==0&&Connections()>1&&response.StatusCode==HttpStatusCode.OK&&response.ContentLength>=SplitMin&&!String.IsNullOrEmpty(j.Validator)
                &&String.Equals((response.Headers["Accept-Ranges"]??"").Trim(),"bytes",StringComparison.OrdinalIgnoreCase)){
                Log(j.Id,"Splitting over up to "+Connections()+" connections");
                Segmented(r,request,response);
                return;
            }
            Interlocked.Exchange(ref r.Bytes,offset);
            using(var stream=response.GetResponseStream())
            using(var output=new FileStream(partial,offset==0?FileMode.Create:FileMode.Open,FileAccess.Write,FileShare.Read,256*1024)){
                if(offset==0)output.Flush(true);
                try{BeginInvoke(new Action(Save));}catch(InvalidOperationException){}
                output.Position=offset;
                var buffer=new byte[256*1024];
                int count;
                bool first=true;
                while(!r.Pause&&(count=stream.Read(buffer,0,buffer.Length))>0){
                    output.Write(buffer,0,count);Interlocked.Add(ref r.Bytes,count);
                    // The first bytes go to disk at once: they tell the extension Chrome's copy can be dropped.
                    if(first){output.Flush(true);first=false;}
                }
                output.Flush(true);
            }
        }
        if(r.Pause)throw new OperationCanceledException();
        long total=Interlocked.Read(ref r.Total),received=Interlocked.Read(ref r.Bytes);
        if(total>=0&&total!=received)throw new IOException("Incomplete response. Resume to continue.");
        File.Move(partial,j.Path);
        Interlocked.Exchange(ref r.Total,received);
    }
    static string DifferentFile(long got,long want){
        bool close=SizeOf(got)==SizeOf(want);
        return "The new link is for a different file ("+(close?got.ToString("N0")+" bytes":SizeOf(got))+", expected "+(close?want.ToString("N0")+" bytes":SizeOf(want))+"). Use a link to the same file.";
    }
    static string Arg(string value){
        return "\""+Regex.Replace(Regex.Replace(value,@"(\\*)""","$1$1\\\""),@"(\\+)$","$1$1")+"\"";
    }
    static string VideoTool(string name){return Path.Combine(Root,"tools",name);}
    static void AddVideoRuntime(List<string> args){
        var deno=VideoTool("deno.exe");
        if(File.Exists(deno)){args.Add("--js-runtimes");args.Add("deno:"+deno);}
    }
    static bool IsYouTubeUrl(string url){
        Uri uri;
        if(!Uri.TryCreate(url,UriKind.Absolute,out uri))return false;
        var host=uri.Host;
        return host=="youtu.be"||host=="youtube.com"||host.EndsWith(".youtube.com",StringComparison.Ordinal)||host.EndsWith(".youtube-nocookie.com",StringComparison.Ordinal);
    }
    // Browser context for yt-dlp. YouTube works best with yt-dlp's own clients, so Chrome cookies are not passed there.
    static string OriginValue(string value){
        return !String.IsNullOrEmpty(value)&&value.Length<300&&Regex.IsMatch(value,@"^https?://[^/\s]+$",RegexOptions.IgnoreCase)?value:null;
    }
    static string AddBrowserContext(List<string> args,string url,string page,string cookies,string agent,string referer=null,string origin=null){
        if(IsYouTubeUrl(url))return null;
        string file=null;
        if(!String.IsNullOrEmpty(cookies)&&cookies.Contains("\t")){
            var folder=Path.Combine(Data,"cookies");
            Directory.CreateDirectory(folder);
            file=Path.Combine(folder,Guid.NewGuid().ToString("N")+".txt");
            File.WriteAllText(file,cookies.StartsWith("#")?cookies:"# Netscape HTTP Cookie File\n"+cookies);
            args.Add("--cookies");args.Add(file);
        }
        // The Referer Chrome actually sent beats the page address: players often send only the site origin.
        if(HttpUrl(referer)){args.Add("--referer");args.Add(referer);}
        else if(HttpUrl(page)&&page!=url){args.Add("--referer");args.Add(page);}
        origin=OriginValue(origin);
        if(origin!=null){args.Add("--add-header");args.Add("Origin:"+origin);}
        if(!String.IsNullOrEmpty(agent)){args.Add("--user-agent");args.Add(agent);}
        return file;
    }
    static void DeleteQuietly(string file){try{if(file!=null&&File.Exists(file))File.Delete(file);}catch(Exception){}}
    static string InfoCachePath(string url){
        using(var sha=System.Security.Cryptography.SHA256.Create()){
            var hash=BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(url??""))).Replace("-","").ToLowerInvariant();
            return Path.Combine(Data,"info",hash.Substring(0,32)+".bin");
        }
    }
    static void SaveVideoInfo(string url,string rawJson){
        if(String.IsNullOrEmpty(url)||String.IsNullOrEmpty(rawJson))return;
        try {
            string folder=Path.Combine(Data,"info");
            Directory.CreateDirectory(folder);
            foreach(var old in Directory.GetFiles(folder)){
                try {if((DateTime.UtcNow-File.GetLastWriteTimeUtc(old)).TotalMinutes>10)File.Delete(old);} catch(Exception){}
            }
            var enc=System.Security.Cryptography.ProtectedData.Protect(Encoding.UTF8.GetBytes(rawJson),null,System.Security.Cryptography.DataProtectionScope.CurrentUser);
            string target=InfoCachePath(url),temp=target+".tmp";
            File.WriteAllBytes(temp,enc);
            Replace(temp,target);
        } catch(Exception){}
    }
    static string UnpackVideoInfo(string url){
        try {
            string bin=InfoCachePath(url);
            if(!File.Exists(bin)||(DateTime.UtcNow-File.GetLastWriteTimeUtc(bin)).TotalMinutes>5)return null;
            var raw=System.Security.Cryptography.ProtectedData.Unprotect(File.ReadAllBytes(bin),null,System.Security.Cryptography.DataProtectionScope.CurrentUser);
            string temp=Path.Combine(Data,"info",Guid.NewGuid().ToString("N")+".json");
            File.WriteAllBytes(temp,raw);
            return temp;
        } catch(Exception){return null;}
    }
    static long FormatBytes(Dictionary<string,object> f){
        long n=ProgressNumber(Value(f,"filesize"),0);
        return n>0?n:ProgressNumber(Value(f,"filesize_approx"),0);
    }
    static object VideoFormats(string url,string page,string cookies,string agent,string referer=null,string origin=null){
        var tool=VideoTool("yt-dlp.exe");
        if(!File.Exists(tool))throw new IOException("Parcel is still downloading its video helpers. Try again in a minute.");
        var args=new List<string>{"--ignore-config","--no-playlist","--force-ipv4","--no-check-formats","--socket-timeout","10","--retries","1","--skip-download","--dump-single-json","--no-warnings"};
        AddVideoRuntime(args);
        string cookieFile=AddBrowserContext(args,url,page,cookies,agent,referer,origin);
        args.Add("--");args.Add(url);
        var start=new ProcessStartInfo(tool,String.Join(" ",args.Select(Arg))){UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,RedirectStandardOutput=true,
            StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8};
        start.EnvironmentVariables["PYTHONIOENCODING"]="utf-8";
        try {
        using(var process=Process.Start(start)){
            var output=process.StandardOutput.ReadToEndAsync();
            var error=process.StandardError.ReadToEndAsync();
            if(!process.WaitForExit(35000)){
                process.Kill();
                Log("VIDEO FORMATS","Timed out");
                throw new IOException("Could not load resolutions in time.");
            }
            if(process.ExitCode!=0){
                var details=error.Result.Trim();
                Log("VIDEO FORMATS",details);
                var last=details.Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries).LastOrDefault(l=>l.StartsWith("ERROR",StringComparison.Ordinal))
                    ??details.Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
                throw new IOException(Friendly(Redact(last??"Could not read video resolutions.")));
            }
            string rawJson=output.Result;
            SaveVideoInfo(url,rawJson);
            var parser=new JavaScriptSerializer{MaxJsonLength=64*1024*1024};
            var result=parser.Deserialize<Dictionary<string,object>>(rawJson);
            int duration=(int)Math.Min(86400,ProgressNumber(Value(result,"duration"),0));
            var sizes=new Dictionary<string,long>();
            object formats;
            if(!result.TryGetValue("formats",out formats)||formats==null){
                int single=ReadHeight(Value(result,"height"));
                long sz=FormatBytes(result);
                if(single>0&&sz>0)sizes[single.ToString()]=sz;
                return new {ok=true,heights=single>0?new[]{single}:new int[0],sizes,duration};
            }
            var available=((System.Collections.IEnumerable)formats).Cast<object>().OfType<Dictionary<string,object>>().ToArray();
            bool canMerge=File.Exists(VideoTool("ffmpeg.exe"));
            long bestAudio=0;
            foreach(var af in available.Where(f=>Value(f,"vcodec")=="none"&&Value(f,"acodec")!="none"&&Value(f,"has_drm")!="True")){
                long ab=FormatBytes(af);
                if(ab>bestAudio)bestAudio=ab;
            }
            // Any non-DRM format with a picture counts. FFmpeg merges separate audio and converts the container to MP4.
            var videoFormats=available.Where(f=>Value(f,"vcodec")!="none"&&Value(f,"has_drm")!="True"&&(canMerge||Value(f,"acodec")!="none")).ToArray();
            var heights=videoFormats.Select(f=>ReadHeight(Value(f,"height"))).Where(h=>h>0).Distinct().OrderByDescending(h=>h).ToArray();
            foreach(var h in heights){
                var candidates=videoFormats.Where(f=>ReadHeight(Value(f,"height"))==h).ToArray();
                var pick=candidates.Where(f=>Regex.IsMatch(Value(f,"vcodec"),@"^(avc1|h264)",RegexOptions.IgnoreCase)&&FormatBytes(f)>0)
                    .OrderByDescending(FormatBytes).FirstOrDefault()
                    ??candidates.Where(f=>FormatBytes(f)>0).OrderByDescending(FormatBytes).FirstOrDefault();
                if(pick!=null){
                    long vb=FormatBytes(pick);
                    if(Value(pick,"acodec")=="none"&&bestAudio>0)vb+=bestAudio;
                    sizes[h.ToString()]=vb;
                }
            }
            Log("VIDEO FORMATS","Available: "+String.Join(", ",heights));
            return new {ok=true,heights,sizes,duration};
        }
        } finally {DeleteQuietly(cookieFile);}
    }
    static string FormatSort(int height){
        return (height>0?"res:"+height:"res")+",vcodec:h264,acodec:aac,ext:mp4:m4a";
    }
    // A stream address from the page can expire or be refused later (signed CDN links, resumed jobs).
    // Then yt-dlp looks for the video again on the page that played it, with the same sign-in.
    void VideoWithRefresh(Run r){
        var j=r.Job;
        try {Video(r);}
        catch(IOException e){
            // Only when the stream's length is known: yt-dlp must find a video of that length on the page,
            // otherwise a page with several videos could give a different one.
            if(r.Pause||j.Duration<=0||!LinkRefused(e.Message)||!HttpUrl(j.Page)||j.Page==j.Url||IsYouTubeUrl(j.Url))throw;
            Log(j.Id,"Stream address refused or expired, finding the "+j.Duration+" s video again on "+j.Page);
            DeletePartials(j);
            try {Video(r,j.Page);}
            catch(IOException again){Log(j.Id,"Refresh failed: "+again.Message);throw e;}
        }
    }
    static bool LinkRefused(string m){return Regex.IsMatch(m??"",@"HTTP Error (403|404|410)|\((403|404|410)\)|Forbidden|Gone|expired",RegexOptions.IgnoreCase);}
    // Picks exactly the chosen height when the source has it, otherwise the nearest one below (via -S), falling back to audio-only when a page has no video stream.
    static string FormatChoice(int height,bool merge,bool audio=false){
        if(audio)return "ba/b";
        string any=merge?"bv*+ba/b/ba":"b/bv*/ba";
        if(height<=0)return any;
        string h="[height="+height+"]";
        return (merge?"bv*"+h+"+ba/b"+h:"b"+h+"/bv*"+h)+"/"+any;
    }
    static readonly Regex AriaProgress=new Regex(@"\[#[0-9a-f]+\s+([\d.]+)(KiB|MiB|GiB|B)/([\d.]+)(KiB|MiB|GiB|B)\(\d+%\)[^\]]*DL:([\d.]+)(KiB|MiB|GiB|B)(?:\s+ETA:(?:(\d+)h)?(?:(\d+)m)?(?:(\d+)s)?)?\]",RegexOptions.IgnoreCase);
    static long UnitBytes(string num,string unit){
        double v;
        if(!Double.TryParse(num,System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out v))return 0;
        switch(unit.ToUpperInvariant()){
            case "KIB":return (long)(v*1024);
            case "MIB":return (long)(v*1048576);
            case "GIB":return (long)(v*1073741824);
            default:return (long)v;
        }
    }
    void Video(Run r,string source=null) {
        string target=source??r.Job.Url;
        bool hasCache=source==null&&File.Exists(InfoCachePath(target));
        try {VideoRun(r,source,hasCache);}
        catch(IOException){
            if(!hasCache||r.Pause)throw;
            DeleteQuietly(InfoCachePath(target));
            Log(r.Job.Id,"Cached video info expired or failed; retrying live extraction");
            DeletePartials(r.Job);
            VideoRun(r,source,false);
        }
    }
    void VideoRun(Run r,string source,bool useCachedInfo) {
        var j=r.Job;
        source=source??j.Url;
        string tool=Path.Combine(Root,"tools","yt-dlp.exe");
        WaitForHelpers(r);
        string ff=Path.Combine(Root,"tools","ffmpeg.exe");
        bool merge=File.Exists(ff);
        Log(j.Id,j.Audio?("Requested MP3 audio"+(j.Bitrate>0?" ("+j.Bitrate+" kbps)":"")):j.Height>0?"Requested resolution "+j.Height+"p":"Requested best available");
        string stem=j.Path.Substring(0,j.Path.Length-Path.GetExtension(j.Path).Length);
        string output=stem.Replace("%","%%")+".%(ext)s";
        var args=new List<string>{"--ignore-config","--newline","--no-playlist","--no-overwrites","--force-ipv4","--socket-timeout","20","--retries","5","--fragment-retries","10",
            "--concurrent-fragments","12","--progress","--progress-template",
            "download:PARCEL|%(progress.downloaded_bytes)s|%(progress.total_bytes,progress.total_bytes_estimate)s|%(progress.speed)s|%(progress.eta)s",
            "--print","after_move:PARCELDONE|%(filepath)s|%(title)s",
            "-f",FormatChoice(j.Height,merge,j.Audio),"-o",output};
        if(j.Audio){
            if(merge){
                args.Add("-x");args.Add("--audio-format");args.Add("mp3");
                args.Add("--audio-quality");args.Add(j.Bitrate>0?j.Bitrate+"K":"0");
                args.Add("--ffmpeg-location");args.Add(ff);
            }
        } else {
            args.Add("-S");args.Add(FormatSort(j.Height));
            if(merge){args.Add("--merge-output-format");args.Add("mp4");args.Add("--remux-video");args.Add("mkv>mp4/webm>mp4/flv>mp4/mov>mp4/ts>mp4");args.Add("--ffmpeg-location");args.Add(ff);}
        }
        string deno=Path.Combine(Root,"tools","deno.exe");
        string aria=Path.Combine(Root,"tools","aria2c.exe");
        bool useAria=File.Exists(aria)&&!IsYouTubeUrl(source)&&!IsYouTubeUrl(j.Page);
        if(useAria){
            args.Add("--downloader");args.Add("http,https:aria2c");
            args.Add("--downloader-args");args.Add("aria2c:-x 16 -s 16 -k 1M --min-split-size=1M --file-allocation=none --summary-interval=1 --console-log-level=warn");
        }
        AddVideoRuntime(args);
        bool stream=source==j.Url;
        if(!stream){
            args.Add("--match-filter");args.Add("duration>="+(j.Duration-3)+" & duration<="+(j.Duration+3));
            args.Add("--max-downloads");args.Add("1");
        }
        string cookieFile=AddBrowserContext(args,source,j.Page,Unprotect(j.Cookies),j.Agent,stream?j.Referer:null,stream?j.Origin:null);
        string infoFile=useCachedInfo&&stream?UnpackVideoInfo(source):null;
        if(infoFile!=null){args.Add("--load-info-json");args.Add(infoFile);}
        else {args.Add("--");args.Add(source);}
        Log(j.Id,"Helpers: yt-dlp present; FFmpeg="+merge+"; Deno="+File.Exists(deno)+"; Aria2="+useAria+"; CachedInfo="+(infoFile!=null)+"; Cookies="+(cookieFile!=null));
        var info=new ProcessStartInfo(tool,String.Join(" ",args.Select(Arg))){UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,RedirectStandardOutput=true,
            StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8};
        info.EnvironmentVariables["PYTHONIOENCODING"]="utf-8";
        info.EnvironmentVariables["PATH"]=Path.Combine(Root,"tools")+";"+Environment.GetEnvironmentVariable("PATH");
        string finalPath=null,title=null,lastError=null,last=null;
        DataReceivedEventHandler read=(sender,e)=>{
            var line=e.Data;
            if(String.IsNullOrWhiteSpace(line))return;
            if(line.StartsWith("PARCEL|",StringComparison.Ordinal)){
                var fields=line.Split('|');
                if(fields.Length!=5)return;
                Interlocked.Exchange(ref r.Bytes,ProgressNumber(fields[1],0));
                Interlocked.Exchange(ref r.Total,ProgressNumber(fields[2],0));
                Interlocked.Exchange(ref r.Speed,ProgressNumber(fields[3],0));
                Interlocked.Exchange(ref r.Eta,ProgressNumber(fields[4],-1));
                return;
            }
            var ap=AriaProgress.Match(line);
            if(ap.Success){
                Interlocked.Exchange(ref r.Bytes,UnitBytes(ap.Groups[1].Value,ap.Groups[2].Value));
                Interlocked.Exchange(ref r.Total,UnitBytes(ap.Groups[3].Value,ap.Groups[4].Value));
                Interlocked.Exchange(ref r.Speed,UnitBytes(ap.Groups[5].Value,ap.Groups[6].Value));
                int eh=0,em=0,es=0;
                bool hasEta=ap.Groups[7].Success||ap.Groups[8].Success||ap.Groups[9].Success;
                if(ap.Groups[7].Success)Int32.TryParse(ap.Groups[7].Value,out eh);
                if(ap.Groups[8].Success)Int32.TryParse(ap.Groups[8].Value,out em);
                if(ap.Groups[9].Success)Int32.TryParse(ap.Groups[9].Value,out es);
                Interlocked.Exchange(ref r.Eta,hasEta?eh*3600L+em*60L+es:-1);
                return;
            }
            if(line.StartsWith("PARCELDONE|",StringComparison.Ordinal)){
                var fields=line.Split(new[]{'|'},3);
                finalPath=fields[1].Trim();
                title=fields.Length>2?fields[2].Trim():null;
                return;
            }
            if(line.StartsWith("[Merger]",StringComparison.Ordinal)||line.StartsWith("[VideoRemuxer]",StringComparison.Ordinal)){
                Interlocked.Exchange(ref r.Speed,0);
                Interlocked.Exchange(ref r.Eta,-1);
            }
            if(line.StartsWith("ERROR",StringComparison.Ordinal))lastError=line;
            last=line;
            Log(j.Id,line);
        };
        try {
            using(var process=Process.Start(info)){
                r.Proc=process;
                process.ErrorDataReceived+=read;process.OutputDataReceived+=read;
                process.BeginErrorReadLine();process.BeginOutputReadLine();
                while(!process.WaitForExit(350))if(r.Pause){KillTree(process);process.WaitForExit(5000);throw new OperationCanceledException();}
                process.WaitForExit();
                if(r.Pause)throw new OperationCanceledException();
                r.Proc=null;
                Log(j.Id,"yt-dlp exit code "+process.ExitCode);
                if(String.IsNullOrEmpty(finalPath)||!File.Exists(finalPath))finalPath=File.Exists(j.Path)?j.Path:null;
                // yt-dlp exits with 101 once --max-downloads (refreshed link) is reached; the file is complete.
                if((process.ExitCode!=0&&!(process.ExitCode==101&&!stream))||finalPath==null)throw new IOException(lastError??last??"Video download failed.");
            }
        } finally {r.Proc=null;DeleteQuietly(cookieFile);DeleteQuietly(infoFile);}
        Invoke(new Action(()=>{
            string target=finalPath;
            if(j.AutoName&&!String.IsNullOrWhiteSpace(title)&&title!="NA"){
                var wanted=Clean(title)+Path.GetExtension(finalPath);
                if(!String.Equals(Path.GetFileName(finalPath),wanted,StringComparison.OrdinalIgnoreCase)){
                    var renamed=UniquePath(Path.GetDirectoryName(finalPath),wanted);
                    try {File.Move(finalPath,renamed);target=renamed;}catch(Exception e){Log(j.Id,"Rename skipped: "+e.Message);}
                }
            }
            j.Path=target;j.Name=Path.GetFileName(target);
        }));
        Interlocked.Exchange(ref r.Bytes,new FileInfo(j.Path).Length);
        Interlocked.Exchange(ref r.Total,Interlocked.Read(ref r.Bytes));
    }
    static long ProgressNumber(string field,long fallback){
        double value;
        return Double.TryParse(field,System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out value)
            &&value>=0&&value<long.MaxValue?(long)value:fallback;
    }
    void ShowUpdateToast(bool success){
        pendingToast=success?"Parcel updated to "+CurrentVersion().ToString(3)+".":"The update did not finish. Open the log in Settings.";
    }
    void Notify(Job j){
        if(Visible&&Form.ActiveForm==this)ShowToast("Download complete · "+j.Name,j.Path);
        else if(!prefs.Quiet){notificationPath=j.Path;tray.ShowBalloonTip(4000,"Download complete",j.Name,ToolTipIcon.None);}
    }
    void OpenLocation(string path){
        if(File.Exists(path)||Directory.Exists(path)) Process.Start("explorer.exe","/select,"+Arg(path));
        else ShowToast("File not found. It was moved or deleted.");
    }
    void OpenJob(Job job){
        if(job.Status!="Complete")return;
        if(File.Exists(job.Path)||Directory.Exists(job.Path))Process.Start(new ProcessStartInfo(job.Path){UseShellExecute=true});
        else ShowToast("File not found. It was moved or deleted.");
    }
    void ClipboardJobs(Job[] group,bool cut){
        if(group.Length==0||group.Any(j=>j.Status!="Complete"||!(File.Exists(j.Path)||Directory.Exists(j.Path))))return;
        var files=new System.Collections.Specialized.StringCollection();files.AddRange(group.Select(j=>j.Path).ToArray());
        var data=new DataObject();data.SetFileDropList(files);
        data.SetData("Preferred DropEffect",new MemoryStream(BitConverter.GetBytes(cut?2:1)));
        Clipboard.SetDataObject(data,true);
    }
    // Delete: no question. Finished files go to the Recycle Bin, unfinished data is removed, and the rows leave the list.
    void DeleteJobs(Job[] group){
        if(group.Length==0)return;
        int failed=0;
        foreach(var j in group){
            Run r;
            if(active.TryGetValue(j.Id,out r)){r.Cancel=true;r.Pause=true;KillTree(r.Proc);continue;}
            try {
                if(j.Status=="Complete"&&File.Exists(j.Path))
                    Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(j.Path,Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                else if(j.Status=="Complete"&&Directory.Exists(j.Path))
                    Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(j.Path,Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                else DeletePartials(j);
                pathCache.Remove(j.Id);
                jobs.Remove(j);
            } catch(Exception e){failed++;Log(j.Id,"Delete failed: "+e.Message);}
        }
        Save();Draw();
        ShowToast(failed>0?failed+" file(s) could not be deleted. They may be open in another app."
            :group.Length==1?"Moved to the Recycle Bin":group.Length+" downloads moved to the Recycle Bin");
    }
    // Remove: only takes the rows off the list. Files on disk are kept.
    void RemoveJobs(Job[] group){
        if(group.Length==0)return;
        foreach(var j in group){
            Run r;
            if(active.TryGetValue(j.Id,out r)){r.Cancel=true;r.Pause=true;KillTree(r.Proc);}
            else jobs.Remove(j);
        }
        Save();Draw();
    }
    // Drop requests from the extension (see op "drop"): cancel and remove a job Chrome took back.
    void DropTick(){
        var folder=Path.Combine(Data,"drop");
        if(!Directory.Exists(folder))return;
        bool changed=false;
        foreach(var file in Directory.GetFiles(folder)){
            var id=Path.GetFileName(file);
            DeleteQuietly(file);
            var j=jobs.FirstOrDefault(x=>x.Id==id);
            if(j==null||j.Status=="Complete")continue;
            Run r;
            Log(id,"Chrome kept this download; removing Parcel's copy");
            j.Captured=false; // its temp file is removed exactly below, never by name prefix
            if(active.TryGetValue(id,out r)){r.Cancel=true;r.Pause=true;r.ExactCleanup=true;KillTree(r.Proc);}
            else {DeleteQuietly(j.Path+".part");DeleteQuietly(MapPath(j));jobs.Remove(j);changed=true;}
        }
        if(changed){Save();Draw();}
    }
    void PauseJob(Job j){
        Run r;
        if(active.TryGetValue(j.Id,out r)){r.Pause=true;KillTree(r.Proc);}
        else if(j.Status=="Queued"){j.Status="Paused";Save();Draw();}
    }
    // Queue positions stay 1..n so new files go to the end and the order survives restarts.
    void Renumber(){int i=1;foreach(var j in jobs.Where(x=>x.QueuePos>0).OrderBy(x=>x.QueuePos).ToList())j.QueuePos=i++;}
    void ResumeJob(Job j){if(j.Status=="Paused"||j.Status=="Failed"){j.Status="Queued";j.Error=null;Save();Draw();}}
    // What follows "<stem>." in yt-dlp's temporary files: "mp4.part", "mp4.ytdl", "mp4.part-Frag3", "f137.mp4(.part)".
    // A different job's file such as "video.backup.mp4.part" (stem "video") does not match.
    static bool IsPartialOf(string rest){
        return Regex.IsMatch(rest,@"^(f[\w-]*\d[\w-]*\.\w+(\.part(-Frag\d+)?)?|\w+\.(part(-Frag\d+)?|ytdl))$",RegexOptions.IgnoreCase);
    }
    static void DeletePartials(Job j){
        if(!String.IsNullOrEmpty(j.Kind)){DeletePeerPartials(j);return;}
        DeleteQuietly(MapPath(j));
        try {
            var folder=Path.GetDirectoryName(j.Path);
            var stem=Path.GetFileNameWithoutExtension(j.Path);
            if(!Directory.Exists(folder))return;
            foreach(var f in Directory.GetFiles(folder,stem+"*")){
                var name=Path.GetFileName(f);
                if(name.StartsWith(stem+".",StringComparison.OrdinalIgnoreCase)&&IsPartialOf(name.Substring(stem.Length+1)))
                    DeleteQuietly(f);
            }
        } catch(Exception){}
    }
    // Accepts one URL per line, optionally followed by a tab and a file name (pasted from a spreadsheet).
    int AddText(string raw,bool strict){
        if(String.IsNullOrWhiteSpace(raw))return 0;
        var lines=raw.Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries).Select(l=>l.Split('\t')).Where(p=>p[0].Trim().Length>0).ToArray();
        if(strict&&lines.Any(p=>!Addable(p[0].Trim())))throw new ArgumentException("Each row must start with a link.");
        int added=0;
        foreach(var p in lines.Where(p=>Addable(p[0].Trim()))){
            var url=Unwrap(p[0].Trim());
            bool named=p.Length>1&&p[1].Trim().Length>0;
            Enqueue(url,"",named?p[1]:"",DefaultFolder(),IsYouTubeUrl(url),null,0,named);
            added++;
        }
        if(added>0){Save();Draw();}
        return added;
    }
    static readonly string[] BrowserKeys={@"Software\Google\Chrome\NativeMessagingHosts\",@"Software\Microsoft\Edge\NativeMessagingHosts\",@"Software\BraveSoftware\Brave-Browser\NativeMessagingHosts\"};
    // Finds unpacked Parcel extensions loaded from this folder in Chrome, Edge and Brave profiles.
    static List<string> DetectExtensionIds(){
        var ids=new List<string>();
        string local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string wanted=Path.GetFullPath(Path.Combine(Root,"extension")).TrimEnd('\\');
        var parser=new JavaScriptSerializer{MaxJsonLength=Int32.MaxValue};
        foreach(var userData in new[]{@"Google\Chrome\User Data",@"Microsoft\Edge\User Data",@"BraveSoftware\Brave-Browser\User Data"}){
            var root=Path.Combine(local,userData);
            if(!Directory.Exists(root))continue;
            foreach(var profile in Directory.GetDirectories(root)){
                foreach(var file in new[]{"Secure Preferences","Preferences"}){
                    try {
                        var path=Path.Combine(profile,file);
                        if(!File.Exists(path))continue;
                        string text;
                        using(var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
                        using(var reader=new StreamReader(stream))text=reader.ReadToEnd();
                        if(text.IndexOf("\"extensions\"",StringComparison.Ordinal)<0)continue;
                        var tree=parser.Deserialize<Dictionary<string,object>>(text);
                        object ext,settings;
                        if(!tree.TryGetValue("extensions",out ext)||!(ext is Dictionary<string,object>))continue;
                        if(!((Dictionary<string,object>)ext).TryGetValue("settings",out settings)||!(settings is Dictionary<string,object>))continue;
                        foreach(var pair in (Dictionary<string,object>)settings){
                            var entry=pair.Value as Dictionary<string,object>;
                            if(entry==null||!Regex.IsMatch(pair.Key,"^[a-p]{32}$"))continue;
                            var location=Value(entry,"path");
                            if(location.Length==0)continue;
                            try {location=Path.GetFullPath(location).TrimEnd('\\');}catch(Exception){continue;}
                            if(String.Equals(location,wanted,StringComparison.OrdinalIgnoreCase)&&!ids.Contains(pair.Key))ids.Add(pair.Key);
                        }
                    } catch(Exception e){Log("CONNECT",Path.GetFileName(profile)+": "+e.Message);}
                }
            }
        }
        return ids;
    }


    // ---- One file over several connections (like IDM) ----
    // The first connection starts at byte 0 and keeps going. Each extra connection takes the second half of the
    // biggest piece still being downloaded, so pieces never overlap and a slow piece gets help near the end.
    // Every request asks for "from here to the end", so a piece can always grow back if a helper is refused.
    const long SplitMin=8L*1048576;   // smaller files keep one connection
    const long PieceMin=1L*1048576;   // a split leaves at least this much on each side
    const int StallSeconds=10;        // a connection without data this long is reopened
    static string MapPath(Job j){return Path.Combine(Data,"parts",j.Id+".map");}
    sealed class Piece {public long Start,End,Pos;public bool Owned;}
    sealed class NoRangeException : IOException {public NoRangeException(string m):base(m){}}
    // The link itself is dead or points elsewhere: retrying it cannot help, so the download stops at once.
    sealed class DeadLinkException : IOException {public DeadLinkException(string m):base(m){}}
    static readonly int[] DeadStatus={401,403,404,410,451};
    sealed class Split {
        public readonly object Sync=new object();
        public readonly List<Piece> Pieces=new List<Piece>();
        public readonly List<HttpWebRequest> Open=new List<HttpWebRequest>();
        // When each open connection last received data; a connection silent for StallSeconds is dropped and reopened.
        public readonly Dictionary<HttpWebRequest,DateTime> Seen=new Dictionary<HttpWebRequest,DateTime>();
        public long Total;
        public bool NoMoreSplits,Stop;
        public int Failures,MaxFailures=8;
        // Connections receiving data right now, and how many were running when the server first refused one more.
        public int Working,Refused;
        // Worker threads alive, and how many Auto wants; a worker beyond Target leaves at its next stop.
        public int Live,Target=int.MaxValue;
        public Exception LastError;
        public DateTime Saved=DateTime.UtcNow;
    }
    static void WriteMap(string map,Split s){
        var text=new StringBuilder();
        lock(s.Sync){
            text.Append(s.Total).Append('\n');
            foreach(var p in s.Pieces)text.Append(p.Start).Append(' ').Append(p.End).Append(' ').Append(p.Pos).Append('\n');
            s.Saved=DateTime.UtcNow;
        }
        try {
            File.WriteAllText(map+".tmp",text.ToString());
            if(File.Exists(map))File.Replace(map+".tmp",map,null);else File.Move(map+".tmp",map);
        } catch(Exception){}
    }
    static bool ReadMap(string map,Split s){
        try {
            var lines=File.ReadAllLines(map).Where(l=>l.Trim().Length>0).ToArray();
            s.Total=Int64.Parse(lines[0].Trim());
            foreach(var line in lines.Skip(1)){
                var f=line.Trim().Split(' ');
                var p=new Piece{Start=Int64.Parse(f[0]),End=Int64.Parse(f[1]),Pos=Int64.Parse(f[2])};
                if(p.Start<0||p.Pos<p.Start||p.Pos>p.End||p.End>s.Total)return false;
                s.Pieces.Add(p);
            }
            // The pieces must cover the file exactly once.
            long at=0;
            foreach(var p in s.Pieces.OrderBy(x=>x.Start)){if(p.Start!=at)return false;at=p.End;}
            return at==s.Total&&s.Total>0;
        } catch(Exception){return false;}
    }
    // Gives a free piece to a connection: one left by a failed connection first, otherwise half of the biggest one.
    static Piece Claim(Split s){
        lock(s.Sync){
            if(s.Stop)return null;
            var free=s.Pieces.FirstOrDefault(p=>!p.Owned&&p.Pos<p.End);
            if(free!=null){free.Owned=true;return free;}
            if(s.NoMoreSplits)return null;
            var big=s.Pieces.Where(p=>p.Owned&&p.End-p.Pos>=2*PieceMin).OrderByDescending(p=>p.End-p.Pos).FirstOrDefault();
            if(big==null)return null;
            long mid=big.Pos+(big.End-big.Pos)/2;
            var piece=new Piece{Start=mid,End=big.End,Pos=mid,Owned=true};
            big.End=mid;
            s.Pieces.Add(piece);
            return piece;
        }
    }
    void Segmented(Run r,HttpWebRequest firstRequest,HttpWebResponse firstResponse){
        var j=r.Job;
        string partial=j.Path+".part",map=MapPath(j);
        Directory.CreateDirectory(Path.GetDirectoryName(map));
        var s=new Split();
        if(firstResponse!=null){
            s.Total=firstResponse.ContentLength;
            s.Pieces.Add(new Piece{Start=0,End=s.Total,Pos=0,Owned=true});
            using(new FileStream(partial,FileMode.Create,FileAccess.Write,FileShare.ReadWrite)){}
            j.Split=true;
            try{BeginInvoke(new Action(Save));}catch(InvalidOperationException){}
        } else if(!ReadMap(map,s)){
            DeleteQuietly(map);DeleteQuietly(partial);j.Split=false;
            throw new IOException("The saved progress of this file was damaged and has been cleared. Resume to download it again from the start.");
        }
        WriteMap(map,s);
        Interlocked.Exchange(ref r.Total,s.Total);
        Interlocked.Exchange(ref r.Bytes,s.Pieces.Sum(p=>p.Pos-p.Start));
        string host="";
        try {host=new Uri(j.Url).Host.ToLowerInvariant();} catch(Exception){}
        int limit,best;
        bool auto=AutoConnections();
        int cap=prefs.HostConnections!=null&&prefs.HostConnections.TryGetValue(host,out limit)?Math.Max(1,Math.Min(Connections(),limit)):Connections();
        // Auto starts from the number that gave the best speed on this server last time, otherwise from 8.
        int want=auto?Math.Min(cap,prefs.HostBest!=null&&prefs.HostBest.TryGetValue(host,out best)?Math.Max(AutoStart,best):AutoStart):cap;
        s.MaxFailures=Math.Max(8,want*2);
        s.Target=want;
        if(cap<Connections())Log(j.Id,host+" accepted only "+cap+" connections last time");
        if(auto)Log(j.Id,"Auto connections: starting with "+want);
        var threads=new List<Thread>();
        var firstBytes=new ManualResetEvent(firstResponse==null);
        Action<Piece,HttpWebRequest,HttpWebResponse> work=(start,req,ready)=>{
            var gone=new bool[1];
            try{Worker(r,s,partial,map,start,req,ready,firstBytes,gone);}finally{lock(s.Sync)if(!gone[0])s.Live--;}
        };
        Action<Thread> launch=t=>{lock(s.Sync)s.Live++;threads.Add(t);t.Start();};
        if(firstResponse!=null){
            var first=s.Pieces[0];
            launch(new Thread(()=>work(first,firstRequest,firstResponse)){IsBackground=true});
        } else launch(new Thread(()=>work(null,null,null)){IsBackground=true});
        // Extra connections join once the first bytes are on disk (Chrome waits for them before letting go).
        for(int i=1;i<want;i++){
            while(!firstBytes.WaitOne(200)){if(r.Pause||!threads[0].IsAlive)break;}
            if(r.Pause||s.Stop)break;
            if(i>1)Thread.Sleep(25);
            launch(new Thread(()=>work(null,null,null)){IsBackground=true});
        }
        var tune=new AutoTune{Grow=auto,LastBytes=Interlocked.Read(ref r.Bytes)};
        tune.Clock.Start();
        // Pause must not wait for a slow read: close every open connection. A connection that stops receiving
        // is closed too; its piece goes back to the pool and is reopened from where it stopped.
        while(threads.Any(t=>t.IsAlive)){
            bool halt;lock(s.Sync)halt=s.Stop;
            if(r.Pause||halt){lock(s.Sync){s.Stop=true;foreach(var q in s.Open)try{q.Abort();}catch(Exception){}}}
            else {
                if(auto)Tune(r,s,tune,cap,()=>launch(new Thread(()=>work(null,null,null)){IsBackground=true}));
                List<HttpWebRequest> stalled;
                lock(s.Sync){
                    stalled=s.Seen.Where(kv=>(DateTime.UtcNow-kv.Value).TotalSeconds>=StallSeconds).Select(kv=>kv.Key).ToList();
                    foreach(var q in stalled)s.Seen.Remove(q);
                }
                foreach(var q in stalled){Log(j.Id,"Connection stalled for "+StallSeconds+" s; reopening");try{q.Abort();}catch(Exception){}}
                if((DateTime.UtcNow-s.Saved).TotalSeconds>=1.5)WriteMap(map,s);
            }
            Thread.Sleep(150);
        }
        RememberHost(host,auto?Math.Max(want,tune.Best):want,s.Refused);
        if(auto&&tune.Best>0)RememberBest(host,tune.Best);
        WriteMap(map,s);
        if(r.Pause)throw new OperationCanceledException();
        long done;
        bool complete;
        lock(s.Sync){done=s.Pieces.Sum(p=>p.Pos-p.Start);complete=s.Pieces.All(p=>p.Pos>=p.End);}
        Interlocked.Exchange(ref r.Bytes,done);
        if(!complete||done!=s.Total){
            var e=s.LastError;
            if(e is NoRangeException&&done==0)throw new IOException("The server did not confirm the original file can be resumed. Add the new URL as a separate download.");
            throw new IOException(e==null?"Incomplete response. Resume to continue.":e.Message);
        }
        // The map stays until the rename succeeds, so Resume can retry the rename without downloading again.
        File.Move(partial,j.Path);
        DeleteQuietly(map);j.Split=false;
        Interlocked.Exchange(ref r.Total,done);
    }
    // A server that refused extra connections gets that many next time. After a download without refusals the
    // number doubles again, so a busy moment does not lower it for good.
    // ---- Auto connections ----
    // Starts at 8 connections and checks every ~2.5s. When adding connections gives a big jump (>=35%, typical of
    // per-connection throttled servers like Google Takeout), it doubles (8 -> 16 -> 32 -> 64) to reach full speed fast.
    const int AutoStart=8;
    sealed class AutoTune {
        public bool Grow,Checking;
        public readonly Stopwatch Clock=new Stopwatch();
        public long LastBytes;
        public double LastSample;
        public readonly List<double> Speeds=new List<double>();
        public int BaseCount,Best,Pending;
        public double BaseSpeed,LastGain=1.0;
        public double CheckAfter;
    }
    void Tune(Run r,Split s,AutoTune t,int cap,Action launch){
        if(t.Pending>0){
            bool stop;lock(s.Sync)stop=s.Stop||s.NoMoreSplits;
            if(stop)t.Pending=0;
            else {
                int burst=Math.Min(4,t.Pending);
                for(int k=0;k<burst;k++){t.Pending--;launch();}
            }
            if(t.Pending==0){t.Speeds.Clear();t.CheckAfter=t.Clock.Elapsed.TotalSeconds+2.5;}
        }
        double now=t.Clock.Elapsed.TotalSeconds;
        if(now-t.LastSample<0.8)return;
        long bytes=Interlocked.Read(ref r.Bytes);
        double speed=(bytes-t.LastBytes)/(now-t.LastSample);
        t.LastBytes=bytes;t.LastSample=now;
        if(!t.Grow)return;
        int live;bool closed;
        lock(s.Sync){live=s.Live;closed=s.NoMoreSplits||s.Stop;}
        if(closed){t.Grow=false;if(t.Best==0)t.Best=live;Log(r.Job.Id,"Auto connections: server takes no more, staying at "+live);return;}
        t.Speeds.Add(speed);
        if(t.Speeds.Count>5)t.Speeds.RemoveAt(0);
        if(t.Speeds.Count<3)return;
        double avg=t.Speeds.Skip(t.Speeds.Count-3).Average();
        if(avg<=0)return;
        if(!t.Checking){
            // Wait up to 2 extra samples if speed is still swinging wildly (>45%), then proceed anyway so TCP jitter never stalls growth.
            if(t.Speeds.Count<5&&t.Speeds.Skip(t.Speeds.Count-3).Max(x=>Math.Abs(x-avg)/avg)>0.45)return;
            int wantAdd=t.LastGain>=0.35?live:8;
            int step=Math.Min(Math.Max(4,wantAdd),cap-live);
            if(step<=0){t.Grow=false;t.Best=live;Log(r.Job.Id,"Auto connections: reached the limit of "+live);return;}
            t.BaseCount=live;t.BaseSpeed=avg;t.Checking=true;t.CheckAfter=now+2.5;t.Speeds.Clear();
            lock(s.Sync)s.Target=live+step;
            t.Pending=step;
            Log(r.Job.Id,"Auto connections: "+live+" at "+SizeOf((long)avg)+"/s, trying "+(live+step));
            return;
        }
        if(now<t.CheckAfter||t.Pending>0)return;
        double gain=(avg-t.BaseSpeed)/t.BaseSpeed;
        t.LastGain=gain;t.Checking=false;t.Speeds.Clear();
        string result=SizeOf((long)avg)+"/s with "+live+" ("+(gain>=0?"+":"")+(gain*100).ToString("0")+"%)";
        if(gain>=0.10){t.Best=live;Log(r.Job.Id,"Auto connections: "+result+", keeping them");return;}
        t.Grow=false;
        if(gain<0.03){
            // No real gain: close the connections added last; their pieces go back to the others.
            t.Best=t.BaseCount;
            List<HttpWebRequest> extra;
            lock(s.Sync){s.Target=t.BaseCount;extra=s.Open.Skip(Math.Max(0,s.Open.Count-(live-t.BaseCount))).ToList();}
            foreach(var q in extra)try{q.Abort();}catch(Exception){}
            Log(r.Job.Id,"Auto connections: "+result+", going back to "+t.BaseCount);
        } else {t.Best=live;Log(r.Job.Id,"Auto connections: "+result+", staying at "+live);}
    }
    void RememberBest(string host,int count){
        if(host.Length==0)return;
        try {Invoke(new Action(()=>{
            if(prefs.HostBest==null)prefs.HostBest=new Dictionary<string,int>();
            prefs.HostBest[host]=count;
            SavePrefs();
        }));} catch(Exception){}
    }
    void RememberHost(string host,int used,int refused){
        if(host.Length==0)return;
        try {Invoke(new Action(()=>{
            if(prefs.HostConnections==null)prefs.HostConnections=new Dictionary<string,int>();
            int known;
            bool had=prefs.HostConnections.TryGetValue(host,out known);
            if(refused>0)prefs.HostConnections[host]=refused;
            else if(had){if(used*2>=Connections())prefs.HostConnections.Remove(host);else prefs.HostConnections[host]=used*2;}
            else return;
            SavePrefs();
        }));} catch(Exception){}
    }
    void Worker(Run r,Split s,string partial,string map,Piece piece,HttpWebRequest request,HttpWebResponse response,ManualResetEvent firstBytes,bool[] gone){
        var j=r.Job;
        var buffer=new byte[256*1024];
        bool startedFree=piece==null,firstTry=true;
        while(!r.Pause){
            if(piece==null){
                // Auto lowered the number of connections: this one leaves instead of taking more work.
                lock(s.Sync)if(s.Live>s.Target){s.Live--;gone[0]=true;return;}
                piece=Claim(s);
            }
            if(piece==null)return;
            if(request!=null)lock(s.Sync){s.Open.Add(request);s.Seen[request]=DateTime.UtcNow;}
            Stream stream=null;
            bool working=false;
            long before;
            lock(s.Sync)before=piece.Pos;
            try {
                if(response==null){
                    request=NewRequest(j,r.Cookies);
                    request.AddRange(before);
                    if(!j.Relinked)request.Headers["If-Range"]=j.Validator;
                    lock(s.Sync){if(s.Stop)return;s.Open.Add(request);s.Seen[request]=DateTime.UtcNow;}
                    response=(HttpWebResponse)request.GetResponse();
                    var match=Regex.Match(response.Headers["Content-Range"]??"",@"^bytes (\d+)-(\d+)/(\d+)$");
                    if(j.Relinked&&response.StatusCode==HttpStatusCode.PartialContent&&match.Success&&Int64.Parse(match.Groups[3].Value)!=s.Total)
                        throw new DeadLinkException(DifferentFile(Int64.Parse(match.Groups[3].Value),s.Total));
                    if(response.StatusCode!=HttpStatusCode.PartialContent||!match.Success||Int64.Parse(match.Groups[1].Value)!=before||Int64.Parse(match.Groups[3].Value)!=s.Total)
                        throw new NoRangeException("The server refused an extra connection (HTTP "+(int)response.StatusCode+").");
                }
                stream=response.GetResponseStream();
                lock(s.Sync){s.Working++;working=true;}
                using(var output=new FileStream(partial,FileMode.Open,FileAccess.Write,FileShare.ReadWrite,256*1024)){
                    while(!r.Pause){
                        int count=stream.Read(buffer,0,buffer.Length);
                        long at;int take;
                        lock(s.Sync){at=piece.Pos;take=(int)Math.Max(0,Math.Min(count,piece.End-piece.Pos));}
                        if(count<=0){bool over;lock(s.Sync){over=piece.Pos>=piece.End;if(over)piece.Owned=false;}if(over)break;throw new IOException("The connection closed early. Resume to continue.");}
                        if(take>0){
                            if(output.Position!=at)output.Position=at;
                            output.Write(buffer,0,take);
                            lock(s.Sync){piece.Pos+=take;if(s.Seen.ContainsKey(request))s.Seen[request]=DateTime.UtcNow;}
                            Interlocked.Add(ref r.Bytes,take);
                            if(!firstBytes.WaitOne(0)){if(s.Total>output.Length)try{output.SetLength(s.Total);}catch(Exception){}output.Flush(true);firstBytes.Set();}
                        }
                        // Splits only ever shrink End, so reaching it means this piece is done. Release it in the same
                        // step, so a refused neighbour is never merged into a piece nobody reads any more.
                        bool finished;lock(s.Sync){finished=piece.Pos>=piece.End;if(finished)piece.Owned=false;}
                        if(finished)break;
                    }
                }
                if(r.Pause)return;
            } catch(Exception e){
                if(r.Pause)return;
                var web=e as WebException;
                var answer=web!=null?web.Response as HttpWebResponse:null;
                int code=answer!=null?(int)answer.StatusCode:0;
                bool blocked=answer!=null&&answer.Headers["cf-mitigated"]!=null;
                lock(s.Sync){
                    // Closed on purpose because Auto lowered the number of connections: not a failure.
                    if(s.Live>s.Target&&!(e is DeadLinkException)&&!blocked){piece.Owned=false;s.Live--;gone[0]=true;return;}
                    // Expired or refused link, and no other connection still gets data: stop instead of retrying.
                    if(e is DeadLinkException||blocked||(Array.IndexOf(DeadStatus,code)>=0&&s.Working==0)){
                        piece.Owned=false;s.Stop=true;
                        s.LastError=e is DeadLinkException?e:new IOException(blocked
                            ?"The site's bot check (Cloudflare) blocked the download. Open the page in Chrome, pass the check, then download again."
                            :"The link has expired or was refused (HTTP "+code+"). Right-click the file, choose Change link and paste a fresh link; the download continues where it stopped.");
                        Log(j.Id,"Link refused at "+before+" (HTTP "+code+(blocked?", Cloudflare check":"")+"); stopping");
                        return;
                    }
                }
                bool refused=e is NoRangeException||(piece.Pos==before&&e is WebException&&((WebException)e).Response!=null);
                lock(s.Sync){
                    piece.Owned=false;
                    s.Failures++;
                    s.LastError=e;
                    if(refused){
                        // The server does not want another connection: give the bytes back to the piece in front.
                        s.NoMoreSplits=true;
                        // Only a refusal while connections are being added says how many the server takes. A connection
                        // reopened later can be refused while the server still counts the one just closed.
                        if(startedFree&&firstTry){int ok=Math.Max(1,s.Working);s.Refused=s.Refused==0?ok:Math.Min(s.Refused,ok);}
                        var front=s.Pieces.FirstOrDefault(p=>p.End==piece.Start&&p.Owned);
                        if(front!=null&&piece.Pos==piece.Start){front.End=piece.End;s.Pieces.Remove(piece);}
                    }
                    if(s.Failures>s.MaxFailures)s.Stop=true;
                }
                Log(j.Id,"Connection "+(refused?"refused":"failed")+" at "+before+": "+Redact(e.Message));
                if(refused&&startedFree)return;
                Thread.Sleep(1000);
            } finally {
                // Abort first: closing an unfinished response would read the rest of the file to the end.
                lock(s.Sync){if(working)s.Working--;if(request!=null){s.Open.Remove(request);s.Seen.Remove(request);}}
                if(request!=null)try{request.Abort();}catch(Exception){}
                if(stream!=null)try{stream.Close();}catch(Exception){}
                if(response!=null)try{response.Close();}catch(Exception){}
            }
            request=null;response=null;piece=null;firstTry=false;
        }
    }
}
