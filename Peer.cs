using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

// BitTorrent, magnet and FTP go through aria2; eD2k goes through Kelpie. Both helpers are fetched the first time
// such a link is downloaded, so people who never use them do not download them.
sealed partial class Parcel {
    static readonly Helper Aria2=new Helper{Name="aria2",Url="https://github.com/aria2/aria2/releases/download/release-1.37.0/aria2-1.37.0-win-64bit-build1.zip",
        Sha256="67d015301eef0b612191212d564c5bb0a14b5b9c4796b76454276a4d28d9b288",Files=new[]{"aria2c.exe","COPYING"}};
    static readonly Helper[] MuleHelpers={
        new Helper{Name="Kelpie",Url="https://github.com/XiaoYouChR/Kelpie/releases/download/v0.2.0/kelpie-windows-amd64.exe",
            Sha256="107749a8306bc96ab2310f8af096e1561bc727f744885893c1d6877ba9120d6d",Exe="kelpie.exe"},
        new Helper{Name="eD2k server list",Url="https://raw.githubusercontent.com/XiaoYouChR/Kelpie/c3c475a917036900d6c6b4c5597f6b896e9ec2d6/bench/lists/server.met",
            Sha256="632eaf2ceadb734b509e2420b4c555aefd7a98b86acef87dc589978ed8549428",Exe="server.met"},
        new Helper{Name="Kad node list",Url="https://raw.githubusercontent.com/XiaoYouChR/Kelpie/c3c475a917036900d6c6b4c5597f6b896e9ec2d6/bench/lists/nodes.dat",
            Sha256="6cafae94afb061bc94bb8d3523c37b185dd4cc06272ebffd43b8b4614f74ef4a",Exe="nodes.dat"},
    };
    // Public trackers that help a magnet link find its first peers; DHT finds the rest.
    const string Trackers="udp://tracker.opentrackr.org:1337/announce,udp://open.demonii.com:1337/announce,udp://open.stealth.si:80/announce,"
        +"udp://tracker.torrent.eu.org:451/announce,udp://exodus.desync.com:6969/announce,udp://explodie.org:6969/announce";
    static readonly object ToolGate=new object();

    // ---- Links ----
    // Thunder, FlashGet and QQ links wrap an ordinary link in Base64.
    static string Unwrap(string url){
        url=(url??"").Trim();
        var m=Regex.Match(url,@"^(thunder|flashget|qqdl)://([A-Za-z0-9+/=_-]+)",RegexOptions.IgnoreCase);
        if(!m.Success)return url;
        string payload=m.Groups[2].Value.Replace('-','+').Replace('_','/').TrimEnd('=','/');
        payload+=new string('=',(4-payload.Length%4)%4);
        byte[] raw;
        try {raw=Convert.FromBase64String(payload);} catch(FormatException){throw new ArgumentException("This "+m.Groups[1].Value+" link cannot be read.");}
        string text;
        try {text=new UTF8Encoding(false,true).GetString(raw);} catch(ArgumentException){text=Encoding.GetEncoding(936).GetString(raw);}
        switch(m.Groups[1].Value.ToLowerInvariant()){
            case "thunder":
                if(!text.StartsWith("AA",StringComparison.Ordinal)||!text.EndsWith("ZZ",StringComparison.Ordinal))throw new ArgumentException("This Thunder link cannot be read.");
                text=text.Substring(2,text.Length-4);break;
            case "flashget":
                text=text.Replace("[FLASHGET]","").Replace("[/FLASHGET]","");break;
        }
        text=text.Trim();
        if(Regex.IsMatch(text,@"^(thunder|flashget|qqdl)://",RegexOptions.IgnoreCase))throw new ArgumentException("Links wrapped twice are not supported.");
        return text;
    }
    static string LocalTorrent(string url){
        Uri uri;
        if(Uri.TryCreate(url,UriKind.Absolute,out uri)&&uri.IsFile)url=uri.LocalPath;
        return Regex.IsMatch(url,@"^[A-Za-z]:\\.+\.torrent$",RegexOptions.IgnoreCase)&&File.Exists(url)?url:null;
    }
    // "bt", "ftp" or "ed2k" for links that are not plain web downloads; null otherwise.
    static string PeerKind(string url){
        if(String.IsNullOrEmpty(url))return null;
        if(Regex.IsMatch(url,@"^magnet:\?.*xt=urn:btih:",RegexOptions.IgnoreCase))return "bt";
        if(Regex.IsMatch(url,@"^ed2k://\|file\|[^|]+\|\d+\|[0-9A-Fa-f]{32}\|",RegexOptions.IgnoreCase))return "ed2k";
        if(Regex.IsMatch(url,@"^s?ftp://[^/\s]+",RegexOptions.IgnoreCase))return "ftp";
        Uri uri;
        if(HttpUrl(url)&&Uri.TryCreate(url,UriKind.Absolute,out uri)&&uri.AbsolutePath.EndsWith(".torrent",StringComparison.OrdinalIgnoreCase))return "bt";
        if(LocalTorrent(url)!=null)return "bt";
        return null;
    }
    static bool Addable(string url){
        try {url=Unwrap(url);} catch(ArgumentException){return false;}
        return HttpUrl(url)||PeerKind(url)!=null;
    }
    static string MagnetName(string url){
        var m=Regex.Match(url,@"[?&]dn=([^&]+)",RegexOptions.IgnoreCase);
        if(!m.Success)return null;
        try {return Uri.UnescapeDataString(m.Groups[1].Value.Replace('+',' '));} catch(Exception){return null;}
    }
    Job EnqueuePeer(string url,string kind,string name,string folder,string id){
        string auto;
        long size=0;
        if(kind=="ed2k"){
            var f=url.Split('|');
            try {auto=Uri.UnescapeDataString(f[2]);} catch(Exception){auto=f[2];}
            Int64.TryParse(f[3],out size);
        } else if(kind=="ftp"){
            auto=Uri.UnescapeDataString(new Uri(url).Segments.Last().Trim('/'));
        } else {
            var local=LocalTorrent(url);
            Uri uri;
            auto=MagnetName(url)??(local!=null?Path.GetFileNameWithoutExtension(local)
                :HttpUrl(url)&&Uri.TryCreate(url,UriKind.Absolute,out uri)?Path.GetFileNameWithoutExtension(Uri.UnescapeDataString(uri.Segments.Last())):null)??"Torrent";
        }
        name=Clean(String.IsNullOrWhiteSpace(name)?auto:name);
        // A torrent decides its own file or folder name inside the folder; the path is corrected once aria2 knows it.
        var path=kind=="bt"?Path.Combine(folder,name):UniquePath(folder,name);
        var job=new Job{Id=id??Guid.NewGuid().ToString("N"),Url=url,Name=Path.GetFileName(path),Path=path,Kind=kind,Total=size,Status="Queued"};
        jobs.Add(job);
        return job;
    }

    // ---- Helpers fetched on first use ----
    void EnsureTools(Run r,params Helper[] list){
        lock(ToolGate){
            foreach(var h in list.Where(x=>!File.Exists(VideoTool(HelperFile(x))))){
                if(r.Pause)throw new OperationCanceledException();
                r.Note="Downloading "+h.Name+" (one time)";
                Directory.CreateDirectory(Path.Combine(Root,"tools"));
                FetchHelper(h);
                Log(r.Job.Id,h.Name+" installed");
            }
            r.Note=null;
        }
    }
    static int FreePort(){
        var l=new TcpListener(IPAddress.Loopback,0);
        l.Start();
        try {return ((IPEndPoint)l.LocalEndpoint).Port;} finally {l.Stop();}
    }
    void Peer(Run r){
        if(r.Job.Kind=="ed2k")Ed2k(r);else Aria(r);
    }

    // ---- aria2 (BitTorrent, magnet, FTP) ----
    sealed class AriaRpc {
        public int Port;public string Secret;
        public object Call(string method,params object[] args){
            var all=new List<object>{"token:"+Secret};all.AddRange(args);
            var body=Encoding.UTF8.GetBytes(Json.Serialize(new Dictionary<string,object>{{"jsonrpc","2.0"},{"id","parcel"},{"method",method},{"params",all}}));
            var request=(HttpWebRequest)WebRequest.Create("http://127.0.0.1:"+Port+"/jsonrpc");
            request.Method="POST";request.ContentType="application/json";request.Proxy=null;request.Timeout=5000;request.ReadWriteTimeout=5000;
            using(var s=request.GetRequestStream())s.Write(body,0,body.Length);
            string text;
            try {
                using(var response=request.GetResponse())using(var reader=new StreamReader(response.GetResponseStream()))text=reader.ReadToEnd();
            } catch(WebException e){
                if(e.Response==null)throw;
                using(var reader=new StreamReader(e.Response.GetResponseStream()))text=reader.ReadToEnd();
            }
            var d=Json.Deserialize<Dictionary<string,object>>(text);
            object error;
            if(d.TryGetValue("error",out error)&&error!=null)throw new IOException("aria2: "+Value((Dictionary<string,object>)error,"message"));
            return d["result"];
        }
    }
    static Dictionary<string,object> Dict(object o){return o as Dictionary<string,object>??new Dictionary<string,object>();}
    static long Num(Dictionary<string,object> d,string k){long n;return Int64.TryParse(Value(d,k),out n)?n:0;}
    // A .torrent behind a web link is fetched by Parcel with the browser's sign-in, then handed to aria2 as a file.
    string FetchTorrent(Job j){
        var local=LocalTorrent(j.Url);
        if(local!=null)return local;
        if(!HttpUrl(j.Url))return null;
        var folder=Path.Combine(Data,"torrents");
        Directory.CreateDirectory(folder);
        var file=Path.Combine(folder,j.Id+".torrent");
        if(File.Exists(file))return file;
        var request=NewRequest(j);
        using(var response=(HttpWebResponse)request.GetResponse())
        using(var input=response.GetResponseStream())
        using(var output=new MemoryStream()){
            input.CopyTo(output);
            var bytes=output.ToArray();
            if(bytes.Length==0||bytes[0]!='d')throw new IOException("The link did not return a .torrent file.");
            File.WriteAllBytes(file+".tmp",bytes);
            Replace(file+".tmp",file);
        }
        return file;
    }
    void Aria(Run r){
        int per=AutoConnections()?8:Math.Min(16,Connections());
        try {AriaRun(r,per);}
        catch(IOException e){
            // Many FTP servers allow one connection per address and refuse the rest: try again with one.
            if(r.Job.Kind!="ftp"||per==1||r.Pause||Interlocked.Read(ref r.Bytes)>0)throw;
            Log(r.Job.Id,"FTP refused "+per+" connections ("+e.Message+"); trying again with 1");
            AriaRun(r,1);
        }
    }
    void AriaRun(Run r,int per){
        var j=r.Job;
        EnsureTools(r,Aria2);
        string folder=Path.GetDirectoryName(j.Path);
        Directory.CreateDirectory(folder);
        var rpc=new AriaRpc{Port=FreePort(),Secret=Guid.NewGuid().ToString("N")};
        var state=Path.Combine(Data,"aria2");
        Directory.CreateDirectory(state);
        var args=new List<string>{"--enable-rpc=true","--rpc-listen-port="+rpc.Port,"--rpc-secret="+rpc.Secret,"--rpc-listen-all=false",
            "--dir="+folder,"--continue=true","--file-allocation=none","--console-log-level=warn","--summary-interval=0","--show-console-readout=false","--enable-color=false",
            "--stop-with-process="+Process.GetCurrentProcess().Id,"--auto-file-renaming=false","--allow-overwrite=false",
            "--max-connection-per-server="+per,"--split="+per,"--min-split-size=1M","--max-tries=5","--retry-wait=3","--connect-timeout=20","--timeout=30",
                    "--seed-time=0","--bt-save-metadata=true","--bt-load-saved-metadata=true","--bt-remove-unselected-file=true"};
        if(j.Kind=="bt"){
            args.Add("--enable-dht=true");args.Add("--dht-file-path="+Path.Combine(state,"dht.dat"));
            args.Add("--bt-tracker="+Trackers);args.Add("--follow-torrent=true");
        }
        if(j.Kind=="ftp")args.Add("--out="+Path.GetFileName(j.Path));
        string source=j.Url;
        if(j.Kind=="bt"&&!j.Url.StartsWith("magnet:",StringComparison.OrdinalIgnoreCase)){
            r.Note="Reading torrent";
            source=FetchTorrent(j);
            r.Note=null;
            args.Add("--torrent-file="+source);
        } else args.Add(source);
        var info=new ProcessStartInfo(VideoTool("aria2c.exe"),String.Join(" ",args.Select(Arg))){UseShellExecute=false,CreateNoWindow=true,
            RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8};
        string lastLine=null;
        DataReceivedEventHandler read=(sender,e)=>{if(!String.IsNullOrWhiteSpace(e.Data)){lastLine=e.Data.Trim();Log(j.Id,"aria2: "+Redact(lastLine));}};
        Log(j.Id,"Starting aria2 for "+j.Kind);
        using(var p=Process.Start(info)){
            r.Proc=p;
            p.OutputDataReceived+=read;p.ErrorDataReceived+=read;
            p.BeginOutputReadLine();p.BeginErrorReadLine();
            try {
                string gid=null;
                var started=DateTime.UtcNow;
                bool seen=false;
                r.Note=j.Kind=="bt"?"Finding peers":"Connecting";
                while(true){
                    if(r.Pause){try{rpc.Call("aria2.forceShutdown");}catch(Exception){} if(!p.WaitForExit(5000))KillTree(p);throw new OperationCanceledException();}
                    if(p.HasExited)throw new IOException(lastLine??"aria2 stopped unexpectedly (exit code "+p.ExitCode+").");
                    Thread.Sleep(700);
                    Dictionary<string,object> st;
                    try {
                        if(gid==null){
                            var list=rpc.Call("aria2.tellActive") as System.Collections.ArrayList;
                            if(list==null||list.Count==0){
                                list=rpc.Call("aria2.tellStopped",0,10) as System.Collections.ArrayList;
                                if(list==null||list.Count==0)continue;
                            }
                            gid=Value(Dict(list[0]),"gid");
                        }
                        st=Dict(rpc.Call("aria2.tellStatus",gid));
                        seen=true;
                    } catch(WebException){
                        if(!seen&&(DateTime.UtcNow-started).TotalSeconds<20)continue;
                        throw new IOException("Parcel lost contact with aria2.");
                    }
                    string status=Value(st,"status");
                    var followed=st.ContainsKey("followedBy")?st["followedBy"] as System.Collections.ArrayList:null;
                    // A magnet first downloads the torrent's description, then continues as a new download.
                    if(followed!=null&&followed.Count>0){gid=Convert.ToString(followed[0]);continue;}
                    var bt=Dict(st.ContainsKey("bittorrent")?st["bittorrent"]:null);
                    var btInfo=Dict(bt.ContainsKey("info")?bt["info"]:null);
                    bool metadata=Value(btInfo,"name").Length==0&&j.Kind=="bt"&&j.Url.StartsWith("magnet:",StringComparison.OrdinalIgnoreCase)&&status!="complete";
                    long total=Num(st,"totalLength"),done=Num(st,"completedLength");
                    Interlocked.Exchange(ref r.Speed,metadata?0:Num(st,"downloadSpeed"));
                    if(!metadata&&total>0){Interlocked.Exchange(ref r.Total,total);Interlocked.Exchange(ref r.Bytes,done);}
                    long seeders=Num(st,"numSeeders"),conns=Num(st,"connections");
                    if(metadata)r.Note="Getting torrent details"+(conns>0?" · "+conns+" peers":"");
                    else if(j.Kind=="bt")r.Note=conns+" peers"+(seeders>0?" · "+seeders+" seeds":"");
                    else r.Note=null;
                    if(!metadata)UpdatePeerPath(j,st,btInfo,folder);
                    if(status=="error")throw new IOException(Value(st,"errorMessage").Length>0?Value(st,"errorMessage"):"aria2 error "+Value(st,"errorCode"));
                    if(status=="removed")throw new IOException("aria2 removed the download.");
                    if(status=="complete"&&!metadata){
                        try{rpc.Call("aria2.shutdown");}catch(Exception){}
                        if(!p.WaitForExit(8000))KillTree(p);
                        string hash=Value(st,"infoHash");
                        if(hash.Length==40)DeleteQuietly(Path.Combine(folder,hash.ToLowerInvariant()+".torrent"));
                        Interlocked.Exchange(ref r.Total,total);Interlocked.Exchange(ref r.Bytes,total);
                        r.Note=null;
                        return;
                    }
                }
            } finally {r.Proc=null;if(!p.HasExited)KillTree(p);}
        }
    }
    // Shows the torrent's own name and points the row at its file or folder.
    void UpdatePeerPath(Job j,Dictionary<string,object> st,Dictionary<string,object> btInfo,string folder){
        string path=null;
        var files=st.ContainsKey("files")?st["files"] as System.Collections.ArrayList:null;
        var name=Value(btInfo,"name");
        if(name.Length>0)path=files!=null&&files.Count==1?Value(Dict(files[0]),"path").Replace('/','\\'):Path.Combine(folder,name);
        else if(files!=null&&files.Count==1&&j.Kind=="ftp")path=Value(Dict(files[0]),"path").Replace('/','\\');
        if(String.IsNullOrEmpty(path)||String.Equals(path,j.Path,StringComparison.OrdinalIgnoreCase))return;
        try {BeginInvoke(new Action(()=>{j.Path=path;j.Name=Path.GetFileName(path);Save();Draw();}));} catch(InvalidOperationException){}
    }

    // ---- Kelpie (eD2k) ----
    // One Kelpie process serves every eD2k download and closes when the last one stops.
    sealed class MuleRun {public long Bytes,Total,Rate;public int Peers,Active;public bool Ended;public string Error;public readonly ManualResetEvent Done=new ManualResetEvent(false);}
    static readonly object MuleGate=new object();
    static Process mule;
    static StreamWriter muleInput;
    static int muleNext=1;
    static readonly Dictionary<int,MuleRun> muleRuns=new Dictionary<int,MuleRun>();
    static string muleStart,muleNetwork;
    static readonly ManualResetEvent muleReady=new ManualResetEvent(false);
    static void MuleSend(object message){
        lock(MuleGate){if(muleInput==null)throw new IOException("Kelpie is not running.");muleInput.WriteLine(Json.Serialize(message));muleInput.Flush();}
    }
    static string Fwd(string path){return path.Replace('\\','/');}
    void StartMule(){
        lock(MuleGate){
            if(mule!=null&&!mule.HasExited)return;
            muleReady.Reset();muleStart=null;
            var info=new ProcessStartInfo(VideoTool("kelpie.exe")){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,
                RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8};
            var p=Process.Start(info);
            mule=p;
            muleInput=new StreamWriter(p.StandardInput.BaseStream,new UTF8Encoding(false)){AutoFlush=true};
            p.ErrorDataReceived+=(s,e)=>{if(!String.IsNullOrWhiteSpace(e.Data))Log("KELPIE",e.Data.Trim());};
            p.BeginErrorReadLine();
            new Thread(()=>MuleRead(p)){IsBackground=true}.Start();
            var data=Path.Combine(Data,"kelpie");
            Directory.CreateDirectory(data);
            muleInput.WriteLine(Json.Serialize(new Dictionary<string,object>{
                {"type","hello"},{"protocol",1},{"dataFolder",Fwd(data)},
                {"settings",new Dictionary<string,object>{{"port",0},{"enableKad",true},{"enableUpnp",true},
                    {"serverLists",new[]{Fwd(VideoTool("server.met"))}},{"nodeLists",new[]{Fwd(VideoTool("nodes.dat"))}},{"traceFile",""},{"proxy",""}}},
                {"rateLimits",new Dictionary<string,object>{{"download",0},{"upload",0}}}}));
            muleInput.Flush();
        }
        if(!muleReady.WaitOne(30000)){lock(MuleGate){try{mule.Kill();}catch(Exception){} mule=null;muleInput=null;}throw new IOException("Kelpie did not start in time.");}
        if(muleStart!=null){lock(MuleGate){mule=null;muleInput=null;}throw new IOException("Kelpie could not start: "+muleStart);}
        Log("KELPIE","Engine ready");
    }
    static void MuleRead(Process p){
        try {
            string line;
            while((line=p.StandardOutput.ReadLine())!=null){
                Dictionary<string,object> m;
                try {m=Json.Deserialize<Dictionary<string,object>>(line);} catch(Exception){continue;}
                string type=Value(m,"type");
                if(type=="ready"){muleReady.Set();continue;}
                if(type=="failed"){var err=Dict(m.ContainsKey("error")?m["error"]:null);muleStart=Value(err,"message");muleReady.Set();continue;}
                if(type=="network"){
                    // Logged only when the server link or HighID changes, not for every Kad node found.
                    var net="Server "+(Value(m,"isServerConnected")=="True"?"connected":"not connected")+", HighID "+Value(m,"isHighId");
                    if(net!=muleNetwork){muleNetwork=net;Log("KELPIE",net+", Kad nodes "+Value(m,"kadNodes"));}
                    continue;
                }
                int id;
                if(!Int32.TryParse(Value(m,"run"),out id))continue;
                MuleRun run;
                lock(MuleGate)if(!muleRuns.TryGetValue(id,out run))continue;
                if(type=="progress"){
                    run.Bytes=Num(m,"received");run.Total=Num(m,"size");run.Rate=Num(m,"downloadRate");
                    run.Peers=(int)Num(m,"peers");run.Active=(int)Num(m,"activePeers");
                } else if(type=="ended"){
                    var err=m.ContainsKey("error")?m["error"] as Dictionary<string,object>:null;
                    if(err!=null)run.Error=MuleError(Value(err,"code"),Value(err,"message"));
                    run.Ended=true;run.Done.Set();
                }
            }
        } catch(Exception e){Log("KELPIE",e.Message);}
        // The engine is gone: every open run ends with an error.
        lock(MuleGate){
            foreach(var run in muleRuns.Values)if(!run.Ended){run.Error=run.Error??"The eD2k engine stopped unexpectedly. Resume to try again.";run.Ended=true;run.Done.Set();}
            if(mule==p){mule=null;muleInput=null;}
        }
        muleReady.Set();
    }
    static string MuleError(string code,string message){
        switch(code){
            case "OUTPUT_EXISTS":return "A different file with this name is already in the folder.";
            case "DISK_FULL":return "The disk is full.";
            case "INVALID_LINK":return "This is not a valid eD2k file link.";
            case "TRANSFER_BUSY":return "This file is already downloading.";
            case "FILE_ERROR":return "The file cannot be written or does not match the link. "+message;
            default:return String.IsNullOrEmpty(message)?code:message;
        }
    }
    void Ed2k(Run r){
        var j=r.Job;
        EnsureTools(r,MuleHelpers);
        Directory.CreateDirectory(Path.GetDirectoryName(j.Path));
        r.Note="Starting eD2k";
        StartMule();
        var run=new MuleRun();
        int id;
        lock(MuleGate){id=muleNext++;muleRuns[id]=run;}
        try {
            MuleSend(new Dictionary<string,object>{{"type","run"},{"run",id},{"mode","download"},{"link",j.Url},{"file",Fwd(j.Path)}});
            Log(j.Id,"eD2k run "+id+" started");
            bool stopping=false;
            while(!run.Done.WaitOne(500)){
                if(r.Pause&&!stopping){stopping=true;try{MuleSend(new Dictionary<string,object>{{"type","stop"},{"run",id}});}catch(Exception){run.Done.Set();}}
                if(run.Total>0){Interlocked.Exchange(ref r.Total,run.Total);Interlocked.Exchange(ref r.Bytes,run.Bytes);}
                Interlocked.Exchange(ref r.Speed,run.Rate);
                r.Note=run.Active>0?run.Active+" of "+run.Peers+" sources sending":run.Peers>0?"Waiting in "+run.Peers+" source queues":"Finding sources";
            }
            if(r.Pause)throw new OperationCanceledException();
            if(run.Error!=null)throw new IOException(run.Error);
            long size=run.Total>0?run.Total:j.Total;
            if(!File.Exists(j.Path)||(size>0&&new FileInfo(j.Path).Length!=size))throw new IOException("The eD2k download ended before the file was complete. Resume to continue.");
            Interlocked.Exchange(ref r.Total,size);Interlocked.Exchange(ref r.Bytes,size);
            r.Note=null;
        } finally {
            bool idle;
            lock(MuleGate){muleRuns.Remove(id);idle=muleRuns.Count==0;}
            if(idle)StopMuleLater();
        }
    }
    // Closing stdin asks Kelpie to save its state and exit. A new eD2k download in the meantime keeps it open.
    static void StopMuleLater(){
        new Thread(()=>{
            Thread.Sleep(30000);
            Process p;
            lock(MuleGate){
                if(muleRuns.Count>0||mule==null)return;
                p=mule;
                try{muleInput.Close();}catch(Exception){}
                muleInput=null;mule=null;
            }
            if(!p.WaitForExit(15000))try{p.Kill();}catch(Exception){}
            Log("KELPIE","Engine closed");
        }){IsBackground=true}.Start();
    }
    static string Ed2kHash(string url){var f=url.Split('|');return f.Length>4?f[4].ToUpperInvariant():null;}
    // Unfinished peer downloads: the partly written file, aria2's control file and Kelpie's saved state.
    static void DeletePeerPartials(Job j){
        try {
            if(j.Kind=="ed2k"){
                DeleteQuietly(j.Path);
                var hash=Ed2kHash(j.Url);
                if(hash!=null)lock(MuleGate)if(muleInput!=null)try{MuleSend(new Dictionary<string,object>{{"type","remove"},{"hash",hash}});}catch(Exception){}
                return;
            }
            DeleteQuietly(j.Path+".aria2");
            if(File.Exists(j.Path))DeleteQuietly(j.Path);
            else if(Directory.Exists(j.Path))
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(j.Path,Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            DeleteQuietly(Path.Combine(Data,"torrents",j.Id+".torrent"));
        } catch(Exception e){Log(j.Id,"Cleanup: "+e.Message);}
    }
}
