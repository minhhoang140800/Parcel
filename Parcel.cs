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

[assembly: System.Reflection.AssemblyVersion("1.2.4.0")]
[assembly: System.Reflection.AssemblyProduct("Parcel")]
[assembly: System.Reflection.AssemblyFileVersion("1.2.4.0")]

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
}

sealed partial class Parcel : Form {
    const string Host = "com.parcel.downloads";
    static readonly string Root = AppDomain.CurrentDomain.BaseDirectory;
    static readonly string Data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Parcel");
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
    Job running;
    volatile bool pause;
    bool exiting;
    string notificationPath, toastPath;
    DateTime toastUntil;
    long lastBytes;
    long lastRate;
    int ticks;

    [STAThread]
    static void Main(string[] args) {
        Directory.CreateDirectory(Data);
        Directory.CreateDirectory(Inbox);
        if (args.Length > 0 && args[0].StartsWith("chrome-extension://", StringComparison.Ordinal)) {
            Native(args[0]); return;
        }
        bool first;
        using (var one = new Mutex(true, @"Local\Parcel.Downloads", out first)) {
            if (!first) {
                if (!args.Contains("--tray")) File.WriteAllText(Path.Combine(Data,"show"), "");
                return;
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.ThreadException+=(sender,e)=>{Log("UI",e.Exception.ToString());MessageBox.Show(e.Exception.Message,"Parcel");};
            AppDomain.CurrentDomain.UnhandledException+=(sender,e)=>Log("CRASH",Convert.ToString(e.ExceptionObject));
            Log("START","Parcel 1.2.4");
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
            if(length<1 || length>256*1024) return;
            var bytes=reader.ReadBytes(length);
            if(bytes.Length!=length)return;
            var d=Json.Deserialize<Dictionary<string,object>>(Encoding.UTF8.GetString(bytes));
            string op=Value(d,"op");
            if(op=="download") {
                if(!HttpUrl(Value(d,"url"))) throw new InvalidDataException("Invalid URL");
                EnsureRunning();
                string id=Guid.NewGuid().ToString("N");
                string temp=Path.Combine(Inbox,id+".tmp");
                File.WriteAllBytes(temp,bytes);
                File.Move(temp,Path.ChangeExtension(temp,".json"));
            } else if(op=="formats") {
                EnsureRunning();
                string url=Value(d,"url");
                if(!HttpUrl(url))throw new InvalidDataException("Invalid video URL.");
                Reply(output,new {ok=true,heights=VideoHeights(url)});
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
        try {using(var open=Mutex.OpenExisting(@"Local\Parcel.Downloads")){}}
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
        BuildSurface();
        toast.Dock=DockStyle.Bottom; toast.Height=42; toast.Visible=false; toast.BackColor=Peach; toast.Padding=new Padding(14,9,0,0); toast.Cursor=Cursors.Hand;
        toast.Click+=(sender,e)=>OpenLocation(toastPath);
        Controls.Add(toast);
        toast.BringToFront();
        tray.Icon=Icon; tray.Text="Parcel"; tray.Visible=true;
        tray.DoubleClick+=(s,e)=>ShowWindow();
        tray.BalloonTipClicked+=(s,e)=>OpenLocation(notificationPath);
        var menu=new ContextMenuStrip(); menu.Items.Add("Open Parcel",null,(s,e)=>ShowWindow());
        menu.Items.Add("Exit",null,(s,e)=>{exiting=true;Close();}); tray.ContextMenuStrip=menu;
        FormClosing+=(s,e)=>{if(!exiting&&e.CloseReason==CloseReason.UserClosing){e.Cancel=true;Hide();return;}pause=true;Save();tray.Dispose();};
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
    readonly Stopwatch transferClock=new Stopwatch();
    long videoSpeed, videoEta=-1;
    long updateBlocked;
    static string Duration(double seconds){
        var span=TimeSpan.FromSeconds(Math.Min(35999999,Math.Max(0,seconds)));
        return span.TotalHours>=1?((int)span.TotalHours)+":"+span.Minutes.ToString("00")+":"+span.Seconds.ToString("00"):span.Minutes+":"+span.Seconds.ToString("00");
    }
    string Status(Job j){
        var parts=new List<string>();
        if(j.Status=="Downloading"){
            parts.Add(j.Bytes==0&&j.Total<=0?"Preparing":"Downloading");
            if(j.Bytes>0||j.Total>0){
                if(j.Video)parts.Add("Track");
                if(j.Bytes>0)parts.Add(SizeOf(j.Bytes)+(j.Total>0?" / "+SizeOf(j.Total):""));
                else parts.Add(SizeOf(j.Total));
                if(j.Total>0)parts.Add(Math.Min(100,j.Bytes*100.0/j.Total).ToString("0")+"%");
            }
            long rate=j.Video?Interlocked.Read(ref videoSpeed):lastRate;
            if(rate>0)parts.Add(SizeOf(rate)+"/s");
            long eta=j.Video?Interlocked.Read(ref videoEta):(rate>0&&j.Total>j.Bytes?(j.Total-j.Bytes)/rate:-1);
            if(eta>=0)parts.Add(Duration(eta)+" left");
        } else {
            parts.Add(j.Status);
            if(j.Bytes>0)parts.Add(SizeOf(j.Bytes)+(j.Status!="Complete"?" received":""));
        }
        if(j.ElapsedSeconds>0||j.Status=="Downloading")parts.Add(Duration(j.ElapsedSeconds)+" elapsed");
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
                    Enqueue(Value(msg,"url"),Value(msg,"page"),Value(msg,"name"),Value(msg,"folder"),Value(msg,"video")=="True",id,ReadHeight(Value(msg,"height")));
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
        if(running==null) {
            var job=jobs.FirstOrDefault(j=>j.Status=="Queued");
            if(job!=null&&updateBlocked==0) Begin(job);
        } else if(++ticks%2==0) {
            long bytes=Interlocked.Read(ref runningBytes);
            running.Bytes=bytes;
            running.Total=Interlocked.Read(ref runningTotal);
            lastRate=Math.Max(0,bytes-lastBytes);
            running.ElapsedSeconds=transferClock.Elapsed.TotalSeconds;
            lastBytes=bytes;
            UpdateProgress(running);
        }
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
    void Enqueue(string url,string page,string name,string folder,bool video,string id=null,int height=0){
        if(!HttpUrl(url))throw new ArgumentException("Enter an HTTP or HTTPS URL.");
        if(String.IsNullOrWhiteSpace(folder))folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Downloads");
        if(!Regex.IsMatch(folder,@"^[A-Za-z]:\\")||folder.StartsWith(@"\\",StringComparison.Ordinal))throw new ArgumentException("Choose an absolute local folder, such as C:\\Downloads.");
        if(String.IsNullOrWhiteSpace(name))name=Uri.UnescapeDataString(new Uri(url).Segments.Last().Trim('/'));
        name=Clean(name);
        if(video&&!name.EndsWith(".mp4",StringComparison.OrdinalIgnoreCase))name+=".mp4";
        var path=Path.Combine(folder,name);
        int n=2;
        while(File.Exists(path)||File.Exists(path+".part")||jobs.Any(j=>String.Equals(j.Path,path,StringComparison.OrdinalIgnoreCase)))
            path=Path.Combine(folder,Path.GetFileNameWithoutExtension(name)+" ("+(n++)+")"+Path.GetExtension(name));
        jobs.Add(new Job{Id=id??Guid.NewGuid().ToString("N"),Url=url,Page=page,Name=Path.GetFileName(path),Path=path,Video=video,Height=height,Status="Queued"});
    }
    long runningBytes,runningTotal;
    void Begin(Job j){
        running=j; pause=false; runningBytes=j.Bytes; runningTotal=j.Total; lastBytes=j.Bytes; lastRate=0; ticks=0;
        j.ElapsedSeconds=0;videoSpeed=0;videoEta=-1;transferClock.Restart();
        j.Status="Downloading"; j.Error=null; Log(j.Id,"Starting "+(j.Video?"video":"file")+" "+j.Url); Save(); Draw();
        new Thread(()=> {
            string error=null; bool finished=false;
            try {Directory.CreateDirectory(Path.GetDirectoryName(j.Path)); if(j.Video)Video(j); else Transfer(j); finished=true;}
            catch(Exception e){error=Redact(e.Message);Log(j.Id,e.ToString());}
            try {BeginInvoke(new Action(()=> {
                j.Bytes=Interlocked.Read(ref runningBytes);j.Total=Interlocked.Read(ref runningTotal);
                j.Status=finished?"Complete":pause?"Paused":"Failed";j.Error=error;running=null;
                transferClock.Stop();j.ElapsedSeconds=transferClock.Elapsed.TotalSeconds;
                Log(j.Id,j.Status+" · "+j.Bytes+" bytes");
                Save();Draw();if(finished)Notify(j);
            }));} catch(InvalidOperationException){}
        }){IsBackground=true}.Start();
    }
    void Transfer(Job j) {
        string partial=j.Path+".part";
        long offset=File.Exists(partial)?new FileInfo(partial).Length:0;
        if(offset>0&&String.IsNullOrEmpty(j.Validator))throw new IOException("The server did not provide a resume validator. Add the URL again to restart.");
        var request=(HttpWebRequest)WebRequest.Create(j.Url);
        request.Timeout=20000;request.ReadWriteTimeout=15000;
        if(HttpUrl(j.Page))request.Referer=new Uri(j.Page).GetLeftPart(UriPartial.Path);
        request.UserAgent="Parcel/1.0";
        if(offset>0){request.AddRange(offset);request.Headers["If-Range"]=j.Validator;}
        using(var response=(HttpWebResponse)request.GetResponse()){
            Log(j.Id,"HTTP "+(int)response.StatusCode+" · offset "+offset+" · length "+response.ContentLength);
            if(response.StatusCode==HttpStatusCode.PartialContent) {
                var match=Regex.Match(response.Headers["Content-Range"]??"",@"^bytes (\d+)-(\d+)/(\d+)$");
                if(!match.Success||Int64.Parse(match.Groups[1].Value)!=offset||offset==0)throw new IOException("The server returned an unexpected byte range.");
                Interlocked.Exchange(ref runningTotal,Int64.Parse(match.Groups[3].Value));
            } else {
                if(offset>0)throw new IOException("The server did not confirm the original file can be resumed. Add the new URL as a separate download.");
                Interlocked.Exchange(ref runningTotal,response.ContentLength);
            }
            var etag=response.Headers["ETag"];
            if(offset>0) {
                var remote=j.Validator.StartsWith("\"")?etag:response.Headers["Last-Modified"];
                if(remote!=null && !String.Equals(remote,j.Validator,StringComparison.Ordinal))
                    throw new IOException("The remote file has changed. Add it as a new download.");
            }
            if(offset==0)j.Validator=!String.IsNullOrEmpty(etag)&&!etag.StartsWith("W/")?etag:response.Headers["Last-Modified"];
            Interlocked.Exchange(ref runningBytes,offset);
            using(var stream=response.GetResponseStream())
            using(var output=new FileStream(partial,offset==0?FileMode.Create:FileMode.Open,FileAccess.Write,FileShare.Read,256*1024)){
                if(offset==0)output.Flush(true);
                Invoke(new Action(Save));
                output.Position=offset;
                var buffer=new byte[256*1024];
                int count;
                while(!pause&&(count=stream.Read(buffer,0,buffer.Length))>0){output.Write(buffer,0,count);Interlocked.Add(ref runningBytes,count);}
                output.Flush(true);
            }
        }
        if(pause)throw new OperationCanceledException();
        if(runningTotal>=0&&runningTotal!=runningBytes)throw new IOException("Incomplete response. Resume to continue.");
        File.Move(partial,j.Path);
        Interlocked.Exchange(ref runningTotal,runningBytes);
    }
    static string Arg(string value){
        return "\""+Regex.Replace(Regex.Replace(value,@"(\\*)""","$1$1\\\""),@"(\\+)$","$1$1")+"\"";
    }
    static string VideoTool(string name){return Path.Combine(Root,"tools",name);}
    static void AddVideoRuntime(List<string> args){
        var deno=VideoTool("deno.exe");
        if(File.Exists(deno)){args.Add("--js-runtimes");args.Add("deno:"+deno);}
    }
    static int[] VideoHeights(string url){
        var tool=VideoTool("yt-dlp.exe");
        if(!File.Exists(tool))throw new IOException("yt-dlp.exe is missing. Extract the complete Parcel release.");
        var args=new List<string>{"--ignore-config","--no-playlist","--socket-timeout","12","--retries","0","--skip-download","--dump-single-json"};
        AddVideoRuntime(args);
        args.Add("--");args.Add(url);
        var start=new ProcessStartInfo(tool,String.Join(" ",args.Select(Arg))){UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,RedirectStandardOutput=true};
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
                var last=details.Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
                throw new IOException(Redact(last??"Could not read video resolutions."));
            }
            var parser=new JavaScriptSerializer{MaxJsonLength=16*1024*1024};
            var result=parser.Deserialize<Dictionary<string,object>>(output.Result);
            object formats;
            if(!result.TryGetValue("formats",out formats))return new int[0];
            var available=((System.Collections.IEnumerable)formats).Cast<object>().OfType<Dictionary<string,object>>().ToArray();
            bool canMerge=File.Exists(VideoTool("ffmpeg.exe"))&&available.Any(f=>Value(f,"ext")=="m4a"&&Value(f,"acodec")!="none");
            var heights=available.Where(f=>Value(f,"ext")=="mp4"&&Value(f,"vcodec")!="none"&&Value(f,"has_drm")!="True"&&(canMerge||Value(f,"acodec")!="none"))
                .Select(f=>ReadHeight(Value(f,"height"))).Where(h=>h>0).Distinct().OrderByDescending(h=>h).ToArray();
            Log("VIDEO FORMATS","Available: "+String.Join(", ",heights));
            return heights;
        }
    }
    void Video(Job j) {
        string tool=Path.Combine(Root,"tools","yt-dlp.exe");
        if(!File.Exists(tool))throw new IOException("yt-dlp.exe is missing. Extract the complete Parcel-Windows.zip, including the tools folder.");
        string ff=Path.Combine(Root,"tools","ffmpeg.exe");
        string limit=j.Height>0?"[height="+j.Height+"]":"";
        string format=File.Exists(ff)?"bv[ext=mp4]"+limit+"+ba[ext=m4a]/b[ext=mp4]"+limit:"b[ext=mp4]"+limit;
        Log(j.Id,j.Height>0?"Requested resolution "+j.Height+"p":"Requested best available");
        string output=j.Path.Substring(0,j.Path.Length-4).Replace("%","%%")+".%(ext)s";
        var args=new List<string>{"--ignore-config","--newline","--no-playlist","--no-overwrites","--socket-timeout","20","--merge-output-format","mp4","--progress","--progress-template",
            "download:PARCEL|%(progress.downloaded_bytes)s|%(progress.total_bytes,progress.total_bytes_estimate)s|%(progress.speed)s|%(progress.eta)s","-f",format,"-o",output};
        if(File.Exists(ff)){args.Add("--ffmpeg-location");args.Add(ff);}
        string deno=Path.Combine(Root,"tools","deno.exe");
        AddVideoRuntime(args);
        args.Add("--");args.Add(j.Url);
        Log(j.Id,"Helpers: yt-dlp present; FFmpeg="+File.Exists(ff)+"; Deno="+File.Exists(deno));
        var info=new ProcessStartInfo(tool,String.Join(" ",args.Select(Arg))){UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,RedirectStandardOutput=true};
        using(var process=Process.Start(info)){
            string last=null;
            process.ErrorDataReceived+=(s,e)=>{if(!String.IsNullOrWhiteSpace(e.Data)){last=e.Data;Log(j.Id,e.Data);}};process.BeginErrorReadLine();
            process.OutputDataReceived+=(sender,e)=>{
                var line=e.Data;
                if(String.IsNullOrWhiteSpace(line))return;
                if(line.StartsWith("PARCEL|",StringComparison.Ordinal)){
                    var fields=line.Split('|');
                    if(fields.Length!=5)return;
                    Interlocked.Exchange(ref runningBytes,ProgressNumber(fields[1],0));
                    Interlocked.Exchange(ref runningTotal,ProgressNumber(fields[2],0));
                    Interlocked.Exchange(ref videoSpeed,ProgressNumber(fields[3],0));
                    Interlocked.Exchange(ref videoEta,ProgressNumber(fields[4],-1));
                    return;
                }
                if(line.StartsWith("[Merger]",StringComparison.Ordinal)){
                    Interlocked.Exchange(ref videoSpeed,0);
                    Interlocked.Exchange(ref videoEta,-1);
                }
                Log(j.Id,line);
            };
            process.BeginOutputReadLine();
            while(!process.WaitForExit(350))if(pause){process.Kill();process.WaitForExit();throw new OperationCanceledException();}
            process.WaitForExit();
            Log(j.Id,"yt-dlp exit code "+process.ExitCode);
            if(process.ExitCode!=0||!File.Exists(j.Path))throw new IOException(last??"Video download failed.");
        }
        Interlocked.Exchange(ref runningBytes,new FileInfo(j.Path).Length);
        Interlocked.Exchange(ref runningTotal,runningBytes);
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
        if(group.Length==0||group.Contains(running))return;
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
        menu.Items.Add("Delete",null,(s,e)=>BeginInvoke(new Action(()=>DeleteJobs(group)))).Enabled=!group.Contains(running);
        if(job==running)menu.Items.Add("Pause",null,(s,e)=>pause=true);
        if(job.Status=="Paused"||job.Status=="Failed")menu.Items.Add("Resume",null,(s,e)=>{job.Status="Queued";Save();Draw();});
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
        if(running!=null){ShowUpdate("Pause the current download before updating.",tag);return;}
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
    static bool IsYouTube(string url){
        var host=new Uri(url).Host;
        return host=="youtu.be"||host=="youtube.com"||host.EndsWith(".youtube.com",StringComparison.Ordinal);
    }
    void Add(){
        string raw=Prompt("Add downloads","Paste a URL or tab-separated URL and filename (one per line).","",true);
        if(String.IsNullOrWhiteSpace(raw))return;
        try {
            var lines=raw.Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries).Select(l=>l.Split('\t')).ToArray();
            if(lines.Any(p=>!HttpUrl(p[0].Trim())))throw new ArgumentException("Each row must start with an HTTP or HTTPS URL.");
            foreach(var p in lines)Enqueue(p[0].Trim(),"",p.Length>1?p[1]:"","",IsYouTube(p[0].Trim()));
            Save();Draw();
        }catch(Exception e){MessageBox.Show(e.Message,"Parcel");}
    }
    static string Prompt(string title,string help,string value,bool multiline=false){
        using(var f=new Form{Text=title,StartPosition=FormStartPosition.CenterParent,ClientSize=new Size(465,multiline?195:123),BackColor=Cream,Font=new Font("Segoe UI",10),FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false}){
            var label=new Label{Text=help,Left=13,Top=12,Width=440,Height=28};
            var input=new TextBox{Text=value,Left=13,Top=43,Width=438,Multiline=multiline,Height=multiline?100:26};
            var ok=new Button{Text="OK",DialogResult=DialogResult.OK,Left=370,Top=f.ClientSize.Height-39,Width=80};
            f.Controls.AddRange(new Control[]{label,input,ok});f.AcceptButton=ok;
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
            flow.Controls.Add(Button("Connect to Chrome",Connect,Coral));
            flow.Controls.Add(Button("Disconnect Chrome",()=>{
                Registry.CurrentUser.DeleteSubKeyTree(@"Software\Google\Chrome\NativeMessagingHosts\"+Host,false);
                string manifest=Path.Combine(Data,"host.json");if(File.Exists(manifest))File.Delete(manifest);
                MessageBox.Show("Chrome disconnected.","Parcel");
            },Peach));
            flow.Controls.Add(ActionButton("Open log",OpenLog,Peach));
            flow.Controls.Add(ActionButton("Update",CheckUpdate,Coral));
            flow.Controls.Add(updateActions);
    }
    void Connect(){
        string id=Prompt("Connect to Chrome","Enter the Parcel extension ID from chrome://extensions.","");
        if(id==null)return;id=id.Trim();
        if(!Regex.IsMatch(id,"^[a-p]{32}$")){MessageBox.Show("Invalid extension ID.","Parcel");return;}
        string manifest=Path.Combine(Data,"host.json");
        File.WriteAllText(manifest,Json.Serialize(new {name=Host,description="Parcel",path=Application.ExecutablePath,type="stdio",allowed_origins=new[]{"chrome-extension://"+id+"/"}}));
        using(var key=Registry.CurrentUser.CreateSubKey(@"Software\Google\Chrome\NativeMessagingHosts\"+Host))key.SetValue("",manifest);
        MessageBox.Show("Chrome connected. Reload the extension and click Test connection.","Parcel");
    }
}
