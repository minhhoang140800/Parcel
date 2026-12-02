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

[assembly: System.Reflection.AssemblyVersion("1.3.0.0")]
[assembly: System.Reflection.AssemblyProduct("Parcel")]
[assembly: System.Reflection.AssemblyFileVersion("1.3.0.0")]

sealed class Job {
    public string Id {get;set;}
    public string Url {get;set;}
    public string Page {get;set;}
    public string Name {get;set;}
    public string Path {get;set;}
    public string Status {get;set;}
    public string Validator {get;set;}
    public bool Video {get;set;}
    public int Height {get;set;}
    public double ElapsedSeconds {get;set;}
    public long Bytes {get;set;}
    public long Total {get;set;}
    public string Error {get;set;}
    // Netscape cookie text from Chrome, protected with Windows DPAPI for the current user. Cleared when the job completes.
    public string Cookies {get;set;}
    public string Agent {get;set;}
    // Rename the finished video to the title reported by yt-dlp.
    public bool AutoName {get;set;}
}

sealed class Run {
    public Job Job;
    public volatile bool Pause, Cancel;
    public long Bytes, Total, Speed, Eta=-1, LastBytes, Rate;
    public readonly Stopwatch Clock=new Stopwatch();
    public Process Proc;
}

sealed class Prefs {
    public string Folder {get;set;}
    public int Parallel {get;set;}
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
    static readonly Color Peach = ColorTranslator.FromHtml("#FBE3D4");
    static readonly Color Coral = ColorTranslator.FromHtml("#F39278");
    static readonly Color Cream = ColorTranslator.FromHtml("#FFFCF9");
    readonly List<Job> jobs = new List<Job>();
    readonly Label toast = new Label();
    readonly NotifyIcon tray = new NotifyIcon();
    readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
    readonly Dictionary<string,Run> active=new Dictionary<string,Run>();
    Prefs prefs=new Prefs();
    bool exiting;
    string notificationPath, toastPath;
    DateTime toastUntil;
    int ticks;
    bool IsActive(Job j){return j!=null&&active.ContainsKey(j.Id);}
    int Parallel(){return Math.Max(1,Math.Min(5,prefs.Parallel<=0?3:prefs.Parallel));}
    string DefaultFolder(){
        return !String.IsNullOrWhiteSpace(prefs.Folder)?prefs.Folder:Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Downloads");
    }
    void LoadPrefs(){
        try {string path=Path.Combine(Data,"settings.json");if(File.Exists(path))prefs=Json.Deserialize<Prefs>(File.ReadAllText(path))??new Prefs();}
        catch(Exception e){Log("SETTINGS",e.Message);}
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
        bool first;
        using (var one = new Mutex(true, Instance, out first)) {
            if (!first) {
                if (!args.Contains("--tray")) File.WriteAllText(Path.Combine(Data,"show"), "");
                return;
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.ThreadException+=(sender,e)=>{Log("UI",e.Exception.ToString());MessageBox.Show(e.Exception.Message,"Parcel");};
            AppDomain.CurrentDomain.UnhandledException+=(sender,e)=>Log("CRASH",Convert.ToString(e.ExceptionObject));
            Log("START","Parcel "+typeof(Parcel).Assembly.GetName().Version.ToString(3));
            ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072;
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
            if(op=="download") {
                if(!HttpUrl(Value(d,"url"))) throw new InvalidDataException("Invalid URL");
                EnsureRunning();
                // Cookies never reach the disk in plain text.
                d["cookies"]=Protect(Value(d,"cookies"));
                string id=Guid.NewGuid().ToString("N");
                string temp=Path.Combine(Inbox,id+".tmp");
                File.WriteAllText(temp,Json.Serialize(d));
                File.Move(temp,Path.ChangeExtension(temp,".json"));
            } else if(op=="formats") {
                EnsureRunning();
                string url=Value(d,"url");
                if(!HttpUrl(url))throw new InvalidDataException("Invalid video URL.");
                Reply(output,new {ok=true,heights=VideoHeights(url,Value(d,"page"),Value(d,"cookies"),Value(d,"agent"))});
                return;
            } else if(op=="show") {
                EnsureRunning();
                File.WriteAllText(Path.Combine(Data,"show"), "");
            } else if(op=="update") { EnsureRunning(); File.WriteAllText(Path.Combine(Data,"update"), ""); }
            else if(op=="ping") EnsureRunning();
            else throw new InvalidDataException("Unknown command");
            Log("CHROME",op);
            Reply(output,new {ok=true});
        } catch(Exception e) { Log("CHROME ERROR",e.Message); try { Reply(output,new {ok=false,error=e.Message}); } catch {} }
    }
    static void EnsureRunning(){
        try {using(var open=Mutex.OpenExisting(Instance)){}}
        catch(WaitHandleCannotBeOpenedException){throw new InvalidOperationException("Start Parcel on Windows first.");}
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
        Text="Parcel"; BackColor=Cream; ForeColor=Teal; Font=new Font("Segoe UI",10);
        Size=new Size(800,540); MinimumSize=new Size(545,360); StartPosition=FormStartPosition.CenterScreen;
        Icon=System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        LoadPrefs();
        BuildSurface();
        toast.Dock=DockStyle.Bottom; toast.Height=42; toast.Visible=false; toast.BackColor=Peach; toast.Padding=new Padding(14,9,0,0); toast.Cursor=Cursors.Hand;
        toast.Click+=(sender,e)=>OpenLocation(toastPath);
        Controls.Add(toast);
        toast.BringToFront();
        tray.Icon=Icon; tray.Text="Parcel"; tray.Visible=true;
        tray.DoubleClick+=(s,e)=>ShowWindow();
        tray.BalloonTipClicked+=(s,e)=>OpenLocation(notificationPath);
        var menu=new ContextMenuStrip(); menu.Items.Add("Open Parcel",null,(s,e)=>ShowWindow());
        menu.Items.Add("Pause all",null,(s,e)=>PauseAll());
        menu.Items.Add("Resume all",null,(s,e)=>ResumeAll());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit",null,(s,e)=>{exiting=true;Close();}); tray.ContextMenuStrip=menu;
        FormClosing+=(s,e)=>{if(!exiting&&e.CloseReason==CloseReason.UserClosing){e.Cancel=true;Hide();return;}foreach(var r in active.Values){r.Pause=true;KillTree(r.Proc);}Save();tray.Dispose();};
        Resize+=(s,e)=>{if(WindowState==FormWindowState.Minimized)Hide();};
        if(hidden){WindowState=FormWindowState.Minimized;ShowInTaskbar=false;Shown+=(s,e)=>BeginInvoke(new Action(Hide));}
        LoadJobs(); Draw(); timer.Interval=500; timer.Tick+=(s,e)=>Tick(); timer.Start();
    }
    static Button Button(string text,Action action,Color fill) {
        var b=new Button{Text=text,AutoSize=true,Height=34,FlatStyle=FlatStyle.Flat,BackColor=fill,ForeColor=Teal};
        b.FlatAppearance.BorderSize=0; b.Click+=(s,e)=>action(); return b;
    }
    void ShowWindow(){ShowInTaskbar=true;WindowState=FormWindowState.Normal;Show();Activate();}
    void LoadJobs() {
        try {
            string path=Path.Combine(Data,"jobs.json");
            if(File.Exists(path)) jobs.AddRange(Json.Deserialize<List<Job>>(File.ReadAllText(path)));
            foreach(var j in jobs.Where(j=>j.Status=="Downloading")) j.Status="Paused";
        } catch(Exception e){MessageBox.Show("Could not read download history. "+e.Message,"Parcel");}
    }
    void Save(){
        string path=Path.Combine(Data,"jobs.json"), temp=path+".tmp";
        File.WriteAllText(temp,Json.Serialize(jobs));
        if(File.Exists(path))File.Replace(temp,path,null);else File.Move(temp,path);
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
    string Status(Job j){
        var parts=new List<string>();
        if(j.Status=="Downloading"){
            if(j.Bytes==0&&j.Total<=0)parts.Add(j.Video?"Finding video":"Connecting");
            if(j.Bytes>0||j.Total>0){
                if(j.Bytes>0)parts.Add(SizeOf(j.Bytes)+(j.Total>0?" / "+SizeOf(j.Total):""));
                else parts.Add(SizeOf(j.Total));
                if(j.Total>0)parts.Add(Math.Min(100,j.Bytes*100.0/j.Total).ToString("0")+"%");
            }
            Run r;
            if(active.TryGetValue(j.Id,out r)){
                long rate=j.Video?Interlocked.Read(ref r.Speed):r.Rate;
                if(rate>0)parts.Add(SizeOf(rate)+"/s");
                long eta=j.Video?Interlocked.Read(ref r.Eta):(rate>0&&j.Total>j.Bytes?(j.Total-j.Bytes)/rate:-1);
                if(eta>=0)parts.Add(Duration(eta)+" left");
            }
        } else {
            parts.Add(j.Status=="Queued"&&updateBlocked!=0?"Waiting for update":j.Status);
            if(j.Bytes>0)parts.Add(SizeOf(j.Bytes)+(j.Status!="Complete"?" received":""));
        }
        if(j.Status!="Downloading"&&j.ElapsedSeconds>0)parts.Add(Duration(j.ElapsedSeconds)+" elapsed");
        if(j.Status=="Failed"&&!String.IsNullOrEmpty(j.Error))parts.Add(j.Error);
        return String.Join("  ·  ",parts);
    }
    void Tick(){
        var updateSignal=Path.Combine(Data,"update");
        if(File.Exists(updateSignal)){File.Delete(updateSignal);ShowWindow();CheckUpdate();}
        if(redrawPending&&!fileMenu.Visible&&!moving)Draw();
        if(File.Exists(Path.Combine(Data,"show"))) {File.Delete(Path.Combine(Data,"show"));ShowWindow();}
        bool changed=false;
        foreach(var file in Directory.GetFiles(Inbox,"*.json").OrderBy(File.GetCreationTimeUtc)){
            try {
                var msg=Json.Deserialize<Dictionary<string,object>>(File.ReadAllText(file));
                string id=Path.GetFileNameWithoutExtension(file);
                if(!jobs.Any(j=>j.Id==id)) {
                    var job=Enqueue(Value(msg,"url"),Value(msg,"page"),Value(msg,"name"),Value(msg,"folder"),Value(msg,"video")=="True",id,ReadHeight(Value(msg,"height")),false);
                    job.Cookies=Value(msg,"cookies");
                    job.Agent=Value(msg,"agent");
                    if(job.Agent.Length>400)job.Agent=null;
                    Save(); changed=true;
                }
                File.Delete(file);
            } catch(Exception e) {
                Log("QUEUE ERROR",e.ToString());
                string failed=file+".error";
                File.WriteAllText(failed,e.Message);
                File.Delete(file);
                if(Visible)MessageBox.Show(e.Message,"Parcel");
            }
        }
        if(changed)Draw();
        if(toast.Visible && DateTime.UtcNow>=toastUntil)toast.Visible=false;
        while(updateBlocked==0&&active.Count<Parallel()) {
            var job=jobs.FirstOrDefault(j=>j.Status=="Queued");
            if(job==null)break;
            Begin(job);
        }
        if(active.Count>0&&++ticks%2==0) {
            foreach(var r in active.Values.ToArray()){
                long bytes=Interlocked.Read(ref r.Bytes);
                r.Job.Bytes=bytes;
                r.Job.Total=Interlocked.Read(ref r.Total);
                r.Rate=Math.Max(0,bytes-r.LastBytes);
                r.Job.ElapsedSeconds=r.Clock.Elapsed.TotalSeconds;
                r.LastBytes=bytes;
                UpdateProgress(r.Job);
            }
        }
    }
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
        if(name.Length>135)name=name.Substring(0,135).TrimEnd('.');
        if(String.IsNullOrWhiteSpace(name))name="Download";
        if(Regex.IsMatch(name,@"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])([.]|$)",RegexOptions.IgnoreCase))name="_"+name;
        return name;
    }
    static int ReadHeight(string value){
        int height;
        return Int32.TryParse(value,out height)&&height>0&&height<=8640?height:0;
    }
    static readonly Regex MediaFile=new Regex(@"\.(m3u8|mpd|mp4|m4v|webm|mov|mkv|flv)$",RegexOptions.IgnoreCase);
    string UniquePath(string folder,string name){
        var path=Path.Combine(folder,name);
        int n=2;
        while(File.Exists(path)||File.Exists(path+".part")||jobs.Any(j=>String.Equals(j.Path,path,StringComparison.OrdinalIgnoreCase)))
            path=Path.Combine(folder,Path.GetFileNameWithoutExtension(name)+" ("+(n++)+")"+Path.GetExtension(name));
        return path;
    }
    Job Enqueue(string url,string page,string name,string folder,bool video,string id,int height,bool named){
        if(!HttpUrl(url))throw new ArgumentException("Enter an HTTP or HTTPS URL.");
        if(String.IsNullOrWhiteSpace(folder))folder=DefaultFolder();
        if(!Regex.IsMatch(folder,@"^[A-Za-z]:\\")||folder.StartsWith(@"\\",StringComparison.Ordinal))throw new ArgumentException("Choose an absolute local folder, such as C:\\Downloads.");
        var uri=new Uri(url);
        if(String.IsNullOrWhiteSpace(name))name=Uri.UnescapeDataString(uri.Segments.Last().Trim('/'));
        name=Clean(name);
        if(video&&!name.EndsWith(".mp4",StringComparison.OrdinalIgnoreCase))name+=".mp4";
        // A page title used as the name has no extension. Borrow the one from the link.
        var linkExt=Path.GetExtension(uri.AbsolutePath);
        if(!video&&!Regex.IsMatch(name,@"\.[A-Za-z0-9]{1,5}$")&&Regex.IsMatch(linkExt,@"^\.[A-Za-z0-9]{1,5}$"))name+=linkExt.ToLowerInvariant();
        var path=UniquePath(folder,name);
        var job=new Job{Id=id??Guid.NewGuid().ToString("N"),Url=url,Page=page,Name=Path.GetFileName(path),Path=path,Video=video,Height=height,Status="Queued",
            AutoName=video&&!named&&!MediaFile.IsMatch(uri.AbsolutePath)};
        jobs.Add(job);
        return job;
    }
    void Begin(Job j){
        var r=new Run{Job=j,Bytes=j.Bytes,Total=j.Total,LastBytes=j.Bytes};
        active[j.Id]=r;
        j.ElapsedSeconds=0;r.Clock.Restart();
        j.Status="Downloading"; j.Error=null; Log(j.Id,"Starting "+(j.Video?"video":"file")+" "+j.Url); Save(); Draw();
        new Thread(()=> {
            string error=null; bool finished=false;
            try {
                Directory.CreateDirectory(Path.GetDirectoryName(j.Path));
                if(j.Video)Video(r);
                else {
                    try {Transfer(r);}
                    catch(HtmlPageException){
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
            catch(Exception e){error=r.Pause?null:Friendly(Redact(e.Message));Log(j.Id,e.ToString());}
            try {BeginInvoke(new Action(()=> {
                j.Bytes=Interlocked.Read(ref r.Bytes);j.Total=Interlocked.Read(ref r.Total);
                j.Status=finished?"Complete":r.Pause?"Paused":"Failed";j.Error=error;active.Remove(j.Id);
                if(finished)j.Cookies=null;
                r.Clock.Stop();j.ElapsedSeconds=r.Clock.Elapsed.TotalSeconds;
                if(r.Cancel&&!finished){jobs.Remove(j);DeletePartials(j);Log(j.Id,"Canceled");Save();Draw();return;}
                Log(j.Id,j.Status+" · "+j.Bytes+" bytes");
                Save();Draw();if(finished)Notify(j);
            }));} catch(InvalidOperationException){}
        }){IsBackground=true}.Start();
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
    void Transfer(Run r) {
        var j=r.Job;
        string partial=j.Path+".part";
        long offset=File.Exists(partial)?new FileInfo(partial).Length:0;
        if(offset>0&&String.IsNullOrEmpty(j.Validator))throw new IOException("The server did not provide a resume validator. Add the URL again to restart.");
        var request=(HttpWebRequest)WebRequest.Create(j.Url);
        request.Timeout=20000;request.ReadWriteTimeout=30000;
        request.AutomaticDecompression=DecompressionMethods.None;
        if(HttpUrl(j.Page))request.Referer=j.Page;
        request.UserAgent=String.IsNullOrEmpty(j.Agent)?BrowserAgent:j.Agent;
        request.CookieContainer=CookieJar(Unprotect(j.Cookies))??new CookieContainer();
        if(offset>0){request.AddRange(offset);request.Headers["If-Range"]=j.Validator;}
        using(var response=(HttpWebResponse)request.GetResponse()){
            Log(j.Id,"HTTP "+(int)response.StatusCode+" · offset "+offset+" · length "+response.ContentLength);
            if(offset==0&&(response.ContentType??"").StartsWith("text/html",StringComparison.OrdinalIgnoreCase))throw new HtmlPageException();
            if(response.StatusCode==HttpStatusCode.PartialContent) {
                var match=Regex.Match(response.Headers["Content-Range"]??"",@"^bytes (\d+)-(\d+)/(\d+)$");
                if(!match.Success||Int64.Parse(match.Groups[1].Value)!=offset||offset==0)throw new IOException("The server returned an unexpected byte range.");
                Interlocked.Exchange(ref r.Total,Int64.Parse(match.Groups[3].Value));
            } else {
                if(offset>0)throw new IOException("The server did not confirm the original file can be resumed. Add the new URL as a separate download.");
                Interlocked.Exchange(ref r.Total,response.ContentLength);
            }
            var etag=response.Headers["ETag"];
            if(offset>0) {
                var remote=j.Validator.StartsWith("\"")?etag:response.Headers["Last-Modified"];
                if(remote!=null && !String.Equals(remote,j.Validator,StringComparison.Ordinal))
                    throw new IOException("The remote file has changed. Add it as a new download.");
            }
            if(offset==0)j.Validator=!String.IsNullOrEmpty(etag)&&!etag.StartsWith("W/")?etag:response.Headers["Last-Modified"];
            Interlocked.Exchange(ref r.Bytes,offset);
            using(var stream=response.GetResponseStream())
            using(var output=new FileStream(partial,offset==0?FileMode.Create:FileMode.Open,FileAccess.Write,FileShare.Read,256*1024)){
                if(offset==0)output.Flush(true);
                Invoke(new Action(Save));
                output.Position=offset;
                var buffer=new byte[256*1024];
                int count;
                while(!r.Pause&&(count=stream.Read(buffer,0,buffer.Length))>0){output.Write(buffer,0,count);Interlocked.Add(ref r.Bytes,count);}
                output.Flush(true);
            }
        }
        if(r.Pause)throw new OperationCanceledException();
        long total=Interlocked.Read(ref r.Total),received=Interlocked.Read(ref r.Bytes);
        if(total>=0&&total!=received)throw new IOException("Incomplete response. Resume to continue.");
        File.Move(partial,j.Path);
        Interlocked.Exchange(ref r.Total,received);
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
    static string AddBrowserContext(List<string> args,string url,string page,string cookies,string agent){
        if(IsYouTubeUrl(url))return null;
        string file=null;
        if(!String.IsNullOrEmpty(cookies)&&cookies.Contains("\t")){
            var folder=Path.Combine(Data,"cookies");
            Directory.CreateDirectory(folder);
            file=Path.Combine(folder,Guid.NewGuid().ToString("N")+".txt");
            File.WriteAllText(file,cookies.StartsWith("#")?cookies:"# Netscape HTTP Cookie File\n"+cookies);
            args.Add("--cookies");args.Add(file);
        }
        if(HttpUrl(page)&&page!=url){args.Add("--referer");args.Add(page);}
        if(!String.IsNullOrEmpty(agent)){args.Add("--user-agent");args.Add(agent);}
        return file;
    }
    static void DeleteQuietly(string file){try{if(file!=null&&File.Exists(file))File.Delete(file);}catch(Exception){}}
    static int[] VideoHeights(string url,string page,string cookies,string agent){
        var tool=VideoTool("yt-dlp.exe");
        if(!File.Exists(tool))throw new IOException("yt-dlp.exe is missing. Extract the complete Parcel release.");
        var args=new List<string>{"--ignore-config","--no-playlist","--socket-timeout","12","--retries","1","--skip-download","--dump-single-json","--no-warnings"};
        AddVideoRuntime(args);
        string cookieFile=AddBrowserContext(args,url,page,cookies,agent);
        args.Add("--");args.Add(url);
        var start=new ProcessStartInfo(tool,String.Join(" ",args.Select(Arg))){UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,RedirectStandardOutput=true};
        try {
        using(var process=Process.Start(start)){
            var output=process.StandardOutput.ReadToEndAsync();
            var error=process.StandardError.ReadToEndAsync();
            if(!process.WaitForExit(40000)){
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
            var parser=new JavaScriptSerializer{MaxJsonLength=64*1024*1024};
            var result=parser.Deserialize<Dictionary<string,object>>(output.Result);
            object formats;
            if(!result.TryGetValue("formats",out formats)||formats==null){
                int single=ReadHeight(Value(result,"height"));
                return single>0?new[]{single}:new int[0];
            }
            var available=((System.Collections.IEnumerable)formats).Cast<object>().OfType<Dictionary<string,object>>().ToArray();
            bool canMerge=File.Exists(VideoTool("ffmpeg.exe"));
            // Any non-DRM format with a picture counts. FFmpeg merges separate audio and converts the container to MP4.
            var heights=available.Where(f=>Value(f,"vcodec")!="none"&&Value(f,"has_drm")!="True"&&(canMerge||Value(f,"acodec")!="none"))
                .Select(f=>ReadHeight(Value(f,"height"))).Where(h=>h>0).Distinct().OrderByDescending(h=>h).ToArray();
            Log("VIDEO FORMATS","Available: "+String.Join(", ",heights));
            return heights;
        }
        } finally {DeleteQuietly(cookieFile);}
    }
    static string FormatSort(int height){
        return (height>0?"res:"+height:"res")+",vcodec:h264,acodec:aac,ext:mp4:m4a";
    }
    void Video(Run r) {
        var j=r.Job;
        string tool=Path.Combine(Root,"tools","yt-dlp.exe");
        if(!File.Exists(tool))throw new IOException("yt-dlp.exe is missing. Extract the complete Parcel-Windows.zip, including the tools folder.");
        string ff=Path.Combine(Root,"tools","ffmpeg.exe");
        bool merge=File.Exists(ff);
        Log(j.Id,j.Height>0?"Requested resolution "+j.Height+"p":"Requested best available");
        string stem=j.Path.Substring(0,j.Path.Length-Path.GetExtension(j.Path).Length);
        string output=stem.Replace("%","%%")+".%(ext)s";
        var args=new List<string>{"--ignore-config","--newline","--no-playlist","--no-overwrites","--socket-timeout","20","--retries","5","--fragment-retries","10",
            "--concurrent-fragments","4","--progress","--progress-template",
            "download:PARCEL|%(progress.downloaded_bytes)s|%(progress.total_bytes,progress.total_bytes_estimate)s|%(progress.speed)s|%(progress.eta)s",
            "--print","after_move:PARCELDONE|%(filepath)s|%(title)s",
            "-f",merge?"bv*+ba/b":"b/bv*",
            "-S",FormatSort(j.Height),"-o",output};
        if(merge){args.Add("--merge-output-format");args.Add("mp4");args.Add("--remux-video");args.Add("mp4");args.Add("--ffmpeg-location");args.Add(ff);}
        string deno=Path.Combine(Root,"tools","deno.exe");
        AddVideoRuntime(args);
        string cookieFile=AddBrowserContext(args,j.Url,j.Page,Unprotect(j.Cookies),j.Agent);
        args.Add("--");args.Add(j.Url);
        Log(j.Id,"Helpers: yt-dlp present; FFmpeg="+merge+"; Deno="+File.Exists(deno)+"; Cookies="+(cookieFile!=null));
        var info=new ProcessStartInfo(tool,String.Join(" ",args.Select(Arg))){UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,RedirectStandardOutput=true,
            StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8};
        info.EnvironmentVariables["PYTHONIOENCODING"]="utf-8";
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
                if(process.ExitCode!=0||finalPath==null)throw new IOException(lastError??last??"Video download failed.");
            }
        } finally {r.Proc=null;DeleteQuietly(cookieFile);}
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
        toastPath=null;
        toast.Text=success?"Parcel updated  ·  Reload the extension in chrome://extensions":"Update failed  ·  Open the log in Settings";
        toastUntil=DateTime.UtcNow.AddSeconds(12);toast.Visible=true;
    }
    void Notify(Job j){
        if(Visible&&Form.ActiveForm==this){
            toastPath=j.Path; toast.Text="Download complete  ·  "+j.Name+"   |   Open file location";
            toastUntil=DateTime.UtcNow.AddSeconds(7);toast.Visible=true;
        } else {
            notificationPath=j.Path;tray.ShowBalloonTip(4000,"Download complete",j.Name,ToolTipIcon.None);
        }
    }
    void OpenLocation(string path){
        if(File.Exists(path)) Process.Start("explorer.exe","/select,"+Arg(path));
    }
    void OpenJob(Job job){if(job.Status=="Complete"&&File.Exists(job.Path))Process.Start(new ProcessStartInfo(job.Path){UseShellExecute=true});}
    void KeysFor(object sender,KeyEventArgs e){
        if(e.KeyCode==Keys.Escape){checkedJobs.Clear();UpdateSelection();e.Handled=true;}
        if(e.Control&&e.KeyCode==Keys.A){foreach(var id in displayed.Keys)checkedJobs.Add(id);UpdateSelection();e.Handled=true;}
        if(e.Control&&(e.KeyCode==Keys.C||e.KeyCode==Keys.X)){ClipboardJobs(Picked().ToArray(),e.KeyCode==Keys.X);e.Handled=true;}
        if(e.KeyCode==Keys.Delete){DeleteJobs(Picked().ToArray());e.Handled=true;}
        if(e.Control&&e.KeyCode==Keys.V){PasteLinks();e.Handled=true;}
        if(e.Control&&e.KeyCode==Keys.N){Add();e.Handled=true;}
        if(e.Control&&e.KeyCode==Keys.F){if(settingsOpen)Settings();searchBox.Visible=true;searchBox.Focus();e.Handled=true;}
        if(e.KeyCode==Keys.Enter){var chosen=Picked().ToArray();if(chosen.Length==1)OpenJob(chosen[0]);e.Handled=true;}
    }
    void ClipboardJobs(Job[] group,bool cut){
        if(group.Length==0||group.Any(j=>j.Status!="Complete"||!File.Exists(j.Path)))return;
        var files=new System.Collections.Specialized.StringCollection();files.AddRange(group.Select(j=>j.Path).ToArray());
        var data=new DataObject();data.SetFileDropList(files);
        data.SetData("Preferred DropEffect",new MemoryStream(BitConverter.GetBytes(cut?2:1)));
        Clipboard.SetDataObject(data,true);
    }
    void DeleteJobs(Job[] group){
        if(group.Length==0)return;
        if(group.Any(IsActive)){CancelJobs(group);return;}
        var decision=DialogResult.No;
        if(group.All(j=>j.Status=="Complete"&&File.Exists(j.Path))) {
            decision=MessageBox.Show("Move the selected files to the Recycle Bin? Choose No to remove them from the list only.","Delete",MessageBoxButtons.YesNoCancel,MessageBoxIcon.Question);
            if(decision==DialogResult.Cancel)return;
        } else if(MessageBox.Show("Remove the selected downloads from the list? Files stay on disk.","Delete",MessageBoxButtons.OKCancel)!=DialogResult.OK)return;
        try {
            foreach(var j in group){
                if(decision==DialogResult.Yes) Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(j.Path,
                    Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                jobs.Remove(j);
            }
        } catch(Exception error){MessageBox.Show(error.Message,"Parcel");}
        Save();Draw();
    }
    void MenuFor(Job job,Control anchor){
        if(fileMenu.Visible)fileMenu.Close();
        while(fileMenu.Items.Count>0){var item=fileMenu.Items[0];fileMenu.Items.RemoveAt(0);item.Dispose();}
        var selected=Picked().ToArray();var group=selected.Contains(job)?selected:new[]{job};
        var menu=fileMenu;
        bool open=group.Length==1&&job.Status=="Complete"&&File.Exists(job.Path);
        bool files=group.All(j=>j.Status=="Complete"&&File.Exists(j.Path));
        menu.Items.Add("Open",null,(s,e)=>OpenJob(job)).Enabled=open;
        menu.Items.Add("Open file location",null,(s,e)=>OpenLocation(job.Path)).Enabled=open;
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Copy",null,(s,e)=>ClipboardJobs(group,false)).Enabled=files;
        menu.Items.Add("Cut",null,(s,e)=>ClipboardJobs(group,true)).Enabled=files;
        bool busy=group.Any(IsActive);
        menu.Items.Add(busy?"Cancel download":"Delete",null,(s,e)=>BeginInvoke(new Action(()=>DeleteJobs(group))));
        if(busy)menu.Items.Add("Pause",null,(s,e)=>{foreach(var j in group)PauseJob(j);});
        if(group.Any(j=>j.Status=="Paused"||j.Status=="Failed"))menu.Items.Add(job.Status=="Failed"?"Retry":"Resume",null,(s,e)=>{foreach(var j in group)ResumeJob(j);});
        if(group.Any(j=>j.Status=="Queued"))menu.Items.Add("Pause",null,(s,e)=>{foreach(var j in group)PauseJob(j);});
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Copy download address",null,(s,e)=>Clipboard.SetText(job.Url));
        if(HttpUrl(job.Page))menu.Items.Add("Open source page",null,(s,e)=>Process.Start(new ProcessStartInfo(job.Page){UseShellExecute=true}));
        if((job.Status=="Paused"||job.Status=="Failed")&&!job.Video)menu.Items.Add("Refresh download address",null,(s,e)=>{
            if(HttpUrl(job.Page))Process.Start(new ProcessStartInfo(job.Page){UseShellExecute=true});
            string url=Prompt("Refresh download address","Paste the new URL for the same file.",job.Url);
            if(HttpUrl(url)&&url!=job.Url){job.Url=url;job.Status="Queued";Save();Draw();}
        });
        if(job.Status=="Queued") {
            var ordered=jobs.Where(x=>x.Status=="Queued").ToList();int i=ordered.IndexOf(job);
            menu.Items.Add("Move up",null,(s,e)=>Move(job,ordered[i-1])).Enabled=i>0;
            menu.Items.Add("Move down",null,(s,e)=>Move(job,ordered[i+1])).Enabled=i+1<ordered.Count;
        }
        if(!String.IsNullOrEmpty(job.Error))menu.Items.Add("View error",null,(s,e)=>BeginInvoke(new Action(()=>MessageBox.Show(job.Error,"Parcel"))));
        menu.Items.Add("View log",null,(s,e)=>OpenLog());
        menu.Show(anchor,new Point(anchor.Width-menu.PreferredSize.Width,anchor.Height));
    }
    void Move(Job a,Job b){int i=jobs.IndexOf(a),k=jobs.IndexOf(b);jobs[i]=b;jobs[k]=a;Save();Draw();}
    void PauseJob(Job j){
        Run r;
        if(active.TryGetValue(j.Id,out r)){r.Pause=true;KillTree(r.Proc);}
        else if(j.Status=="Queued"){j.Status="Paused";Save();Draw();}
    }
    void ResumeJob(Job j){if(j.Status=="Paused"||j.Status=="Failed"){j.Status="Queued";j.Error=null;Save();Draw();}}
    void CancelJobs(Job[] group){
        if(MessageBox.Show("Stop the selected downloads and remove them from the list? Unfinished data is deleted.","Cancel download",MessageBoxButtons.OKCancel)!=DialogResult.OK)return;
        foreach(var j in group){
            Run r;
            if(active.TryGetValue(j.Id,out r)){r.Cancel=true;r.Pause=true;KillTree(r.Proc);}
            else if(j.Status!="Complete"){jobs.Remove(j);DeletePartials(j);}
            else jobs.Remove(j);
        }
        Save();Draw();
    }
    static void DeletePartials(Job j){
        try {
            var folder=Path.GetDirectoryName(j.Path);
            var stem=Path.GetFileNameWithoutExtension(j.Path);
            if(!Directory.Exists(folder))return;
            foreach(var f in Directory.GetFiles(folder,stem+"*")){
                var name=Path.GetFileName(f);
                if(name.StartsWith(stem+".",StringComparison.OrdinalIgnoreCase)&&Regex.IsMatch(name,@"(\.part|\.ytdl|\.part-Frag\d+|\.f[\w-]+\.\w+(\.part)?)$",RegexOptions.IgnoreCase))
                    DeleteQuietly(f);
            }
        } catch(Exception){}
    }
    bool checkingUpdate, applyingUpdate;
    void CheckUpdate(){
        if(checkingUpdate||applyingUpdate)return;
        if(!settingsOpen)Settings();
        checkingUpdate=true;
        ShowUpdate("Checking GitHub…",null);
        new Thread(()=>{
            string tag=null,error=null;
            try {
                var info=new ProcessStartInfo("gh.exe","release view --repo minhhoang140800/Parcel --json tagName --jq .tagName"){
                    UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
                info.EnvironmentVariables["GH_PROMPT_DISABLED"]="1";
                using(var proc=Process.Start(info)){
                    var output=proc.StandardOutput.ReadToEndAsync();
                    var errors=proc.StandardError.ReadToEndAsync();
                    if(!proc.WaitForExit(25000)){proc.Kill();throw new IOException("GitHub check timed out. Try again.");}
                    if(proc.ExitCode!=0){Log("UPDATE",errors.Result);throw new IOException("Could not check GitHub. Verify gh auth status.");}
                    tag=output.Result.Trim();
                }
            }catch(System.ComponentModel.Win32Exception){error="GitHub CLI is missing. Install it and run gh auth login.";}
            catch(Exception e){error=e.Message;}
            try {BeginInvoke(new Action(()=>{
                checkingUpdate=false;
                Version version;
                if(error!=null){ShowUpdate(error,null);return;}
                if(!Regex.IsMatch(tag??"",@"^v\d+\.\d+\.\d+$")||!Version.TryParse(tag.Substring(1)+".0",out version)){
                    ShowUpdate("GitHub returned an invalid version.",null);return;
                }
                if(version<=typeof(Parcel).Assembly.GetName().Version){ShowUpdate("Parcel is up to date.",null);return;}
                ShowUpdate("Parcel "+tag+" is available.",tag);
            }));}catch(InvalidOperationException){}
        }){IsBackground=true}.Start();
    }
    void ApplyUpdate(string tag){
        if(applyingUpdate)return;
        if(active.Count>0){ShowUpdate("Pause the current downloads before updating.",tag);return;}
        var script=Path.Combine(Root,"Update.ps1");
        if(!File.Exists(script)){ShowUpdate("Update.ps1 is missing.",null);return;}
        applyingUpdate=true;
        updateBlocked=1;
        ShowUpdate("Downloading and verifying "+tag+"…",null);
        int pid=Process.GetCurrentProcess().Id;
        new Thread(()=>{
            string failure=null;
            bool approved=false;
            try {
                string powershell=Path.Combine(Environment.SystemDirectory,@"WindowsPowerShell\v1.0\powershell.exe");
                var args="-NoProfile -NonInteractive -ExecutionPolicy RemoteSigned -File "+Arg(script)+" -StageFirst -WaitForProcess "+pid+" -ReleaseTag "+Arg(tag);
                var start=new ProcessStartInfo(powershell,args){
                    UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};
                using(var updater=Process.Start(start)){
                    var errors=updater.StandardError.ReadToEndAsync();
                    var marker=updater.StandardOutput.ReadLineAsync();
                    if(!marker.Wait(240000)){
                        updater.Kill();throw new IOException("Update preparation timed out.");
                    }
                    if(marker.Result!="PARCEL_UPDATE_READY"){
                        if(!updater.WaitForExit(5000))updater.Kill();
                        var error=errors.Result.Trim();
                        if(error.Length>0)Log("UPDATE",error);
                        throw new IOException("Could not prepare the update. Open the log for details.");
                    }
                    Invoke(new Action(()=>{
                        Save();
                        updater.StandardInput.WriteLine("APPLY");
                        updater.StandardInput.Flush();
                        approved=true;
                        exiting=true;
                        Close();
                    }));
                }
            }catch(Exception e){failure=e.Message;Log("UPDATE",e.ToString());}
            if(approved)return;
            try{BeginInvoke(new Action(()=>{
                applyingUpdate=false;updateBlocked=0;
                ShowUpdate(failure??"Update stopped before installation.",tag);
            }));}catch(InvalidOperationException){}
        }){IsBackground=true}.Start();
    }
    // Accepts one URL per line, optionally followed by a tab and a file name (pasted from a spreadsheet).
    int AddText(string raw,bool strict){
        if(String.IsNullOrWhiteSpace(raw))return 0;
        var lines=raw.Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries).Select(l=>l.Split('\t')).Where(p=>p[0].Trim().Length>0).ToArray();
        if(strict&&lines.Any(p=>!HttpUrl(p[0].Trim())))throw new ArgumentException("Each row must start with an HTTP or HTTPS URL.");
        int added=0;
        foreach(var p in lines.Where(p=>HttpUrl(p[0].Trim()))){
            var url=p[0].Trim();
            bool named=p.Length>1&&p[1].Trim().Length>0;
            Enqueue(url,"",named?p[1]:"","",IsYouTubeUrl(url),null,0,named);
            added++;
        }
        if(added>0){Save();Draw();}
        return added;
    }
    static string ClipboardUrls(){
        try {
            if(!Clipboard.ContainsText())return "";
            var text=Clipboard.GetText();
            return String.Join(Environment.NewLine,text.Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries).Where(l=>HttpUrl(l.Split('\t')[0].Trim())));
        } catch(Exception){return "";}
    }
    void Add(){
        string raw=Prompt("Add downloads","Paste links, one per line. Add a tab and a file name to rename. Web pages with a video are sent to the video downloader.",ClipboardUrls(),true);
        if(String.IsNullOrWhiteSpace(raw))return;
        try {AddText(raw,true);}catch(Exception e){MessageBox.Show(e.Message,"Parcel");}
    }
    void PasteLinks(){
        int n=AddText(ClipboardUrls(),false);
        ShowToast(n>0?"Added "+n+(n==1?" download":" downloads"):"The clipboard has no HTTP or HTTPS links.");
    }
    void ShowToast(string text){toastPath=null;toast.Text=text;toastUntil=DateTime.UtcNow.AddSeconds(4);toast.Visible=true;}
    static string Prompt(string title,string help,string value,bool multiline=false){
        using(var f=new Form{Text=title,StartPosition=FormStartPosition.CenterParent,ClientSize=new Size(480,multiline?232:140),BackColor=Cream,Font=new Font("Segoe UI",10),FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false,ShowInTaskbar=false}){
            var label=new Label{Text=help,Left=14,Top=12,Width=452,Height=40};
            var input=new TextBox{Text=value,Left=14,Top=56,Width=452,Multiline=multiline,Height=multiline?120:26,ScrollBars=multiline?ScrollBars.Vertical:ScrollBars.None,WordWrap=false,AcceptsReturn=multiline};
            var ok=new Button{Text="OK",DialogResult=DialogResult.OK,Left=296,Top=f.ClientSize.Height-42,Width=82,Height=30};
            var cancel=new Button{Text="Cancel",DialogResult=DialogResult.Cancel,Left=384,Top=f.ClientSize.Height-42,Width=82,Height=30};
            f.Controls.AddRange(new Control[]{label,input,ok,cancel});f.AcceptButton=multiline?null:ok;f.CancelButton=cancel;
            f.Shown+=(s,e)=>{input.Focus();input.SelectAll();};
            return f.ShowDialog()==DialogResult.OK?input.Text:null;
        }
    }
    void PopulateSettings(FlowLayoutPanel flow){
            string startup=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup),"Parcel.lnk");
            var check=new CheckBox{Text="Start with Windows",AutoSize=true,Checked=File.Exists(startup)};
            check.CheckedChanged+=(s,e)=> {
                try {
                    if(check.Checked){
                        Type type=Type.GetTypeFromProgID("WScript.Shell");
                        object shell=Activator.CreateInstance(type);
                        var flags=System.Reflection.BindingFlags.InvokeMethod;
                        object link=type.InvokeMember("CreateShortcut",flags,null,shell,new object[]{startup});
                        var lt=link.GetType();
                        lt.InvokeMember("TargetPath",System.Reflection.BindingFlags.SetProperty,null,link,new object[]{Application.ExecutablePath});
                        lt.InvokeMember("Arguments",System.Reflection.BindingFlags.SetProperty,null,link,new object[]{"--tray"});
                        lt.InvokeMember("Save",flags,null,link,null);
                    } else if(File.Exists(startup))File.Delete(startup);
                } catch(Exception err){MessageBox.Show(err.Message,"Parcel");}
            };
            flow.Controls.Add(check);
            flow.Controls.Add(new Label{Text="Download folder",AutoSize=true,Margin=new Padding(3,12,3,2),Font=new Font(Font,FontStyle.Bold)});
            var folderButton=ActionButton(ShortPath(DefaultFolder()),()=>{},Peach);
            folderButton.Width=TextRenderer.MeasureText(folderButton.Text,Font).Width+26;
            var folderTip=new ToolTip();FormClosed+=(s,e)=>folderTip.Dispose();
            folderTip.SetToolTip(folderButton,DefaultFolder()+"  ·  Click to change");
            folderButton.Click+=(s,e)=>{
                using(var pick=new FolderBrowserDialog{Description="Default folder for new downloads. A folder set in the Chrome extension popup takes priority.",SelectedPath=DefaultFolder()}){
                    if(pick.ShowDialog(this)!=DialogResult.OK)return;
                    prefs.Folder=pick.SelectedPath;SavePrefs();
                    folderButton.Text=ShortPath(pick.SelectedPath);
                    folderButton.Width=TextRenderer.MeasureText(folderButton.Text,Font).Width+26;
                    folderTip.SetToolTip(folderButton,pick.SelectedPath+"  ·  Click to change");
                }
            };
            flow.Controls.Add(folderButton);
            var parallel=new FlowLayoutPanel{AutoSize=true,WrapContents=false,Margin=new Padding(0,10,0,4)};
            parallel.Controls.Add(new Label{Text="Downloads at the same time",AutoSize=true,Margin=new Padding(3,6,8,0)});
            var count=new NumericUpDown{Minimum=1,Maximum=5,Value=Parallel(),Width=52};
            count.ValueChanged+=(s,e)=>{prefs.Parallel=(int)count.Value;SavePrefs();};
            parallel.Controls.Add(count);
            flow.Controls.Add(parallel);
            flow.Controls.Add(new Label{Text="Browser",AutoSize=true,Margin=new Padding(3,12,3,2),Font=new Font(Font,FontStyle.Bold)});
            var browserActions=new FlowLayoutPanel{AutoSize=true,WrapContents=false,Margin=Padding.Empty};
            browserActions.Controls.Add(ActionButton("Connect to Chrome",Connect,Coral));
            browserActions.Controls.Add(ActionButton("Disconnect",()=>{
                foreach(var browser in BrowserKeys)Registry.CurrentUser.DeleteSubKeyTree(browser+Host,false);
                string manifest=Path.Combine(Data,"host.json");if(File.Exists(manifest))File.Delete(manifest);
                MessageBox.Show("Chrome disconnected.","Parcel");
            },Peach));
            flow.Controls.Add(browserActions);
            flow.Controls.Add(new Label{Text="App",AutoSize=true,Margin=new Padding(3,12,3,2),Font=new Font(Font,FontStyle.Bold)});
            var appActions=new FlowLayoutPanel{AutoSize=true,WrapContents=false,Margin=Padding.Empty};
            appActions.Controls.Add(ActionButton("Update",CheckUpdate,Coral));
            appActions.Controls.Add(ActionButton("Open log",OpenLog,Peach));
            flow.Controls.Add(appActions);
            flow.Controls.Add(updateActions);
    }
    static string ShortPath(string path){
        if(path.Length<=40)return path;
        var parts=path.Split('\\');
        if(parts.Length<4)return path.Substring(0,20)+"…"+path.Substring(path.Length-24);
        string tail=parts[parts.Length-2]+"\\"+parts[parts.Length-1];
        if(tail.Length>34)tail="…"+tail.Substring(tail.Length-33);
        return parts[0]+"\\…\\"+tail;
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
    void Connect(){
        var found=DetectExtensionIds();
        string help=found.Count>0?"Found the Parcel extension in your browser. Press OK, or add more IDs separated by spaces."
            :"Load the extension folder in chrome://extensions (Developer mode, Load unpacked), then paste its ID here.";
        string raw=Prompt("Connect to Chrome",help,String.Join(" ",found));
        if(raw==null)return;
        var ids=raw.Split(new[]{' ',',',';','\t','\r','\n'},StringSplitOptions.RemoveEmptyEntries).Select(x=>x.Trim()).Distinct().ToArray();
        if(ids.Length==0||ids.Any(id=>!Regex.IsMatch(id,"^[a-p]{32}$"))){MessageBox.Show("Invalid extension ID.","Parcel");return;}
        string manifest=Path.Combine(Data,"host.json");
        File.WriteAllText(manifest,Json.Serialize(new {name=Host,description="Parcel",path=Application.ExecutablePath,type="stdio",allowed_origins=ids.Select(id=>"chrome-extension://"+id+"/").ToArray()}));
        foreach(var browser in BrowserKeys)using(var key=Registry.CurrentUser.CreateSubKey(browser+Host))key.SetValue("",manifest);
        MessageBox.Show("Browser connected. Reload the extension in chrome://extensions. Its popup shows Connected when the link works.","Parcel");
    }
}
