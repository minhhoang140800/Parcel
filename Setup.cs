using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

// First run on a new PC: fetch the video helpers, unblock downloaded files and connect the browser without manual steps.
sealed partial class Parcel {
    // Fixed by the "key" in extension/manifest.json, so the ID is the same on every PC and folder.
    const string ExtensionId = "npifhmnbgikofepebjognkedpbgijfbi";

    sealed class Helper {
        public string Name, Url, Sha256;
        public string Exe; // file name for a direct download (not a ZIP); yt-dlp.exe when empty
        public string[] Files; // entries to take from a ZIP, or null for a direct EXE
        public bool ExtractTree; // unpack full yt-dlp_win.zip (yt-dlp.exe + _internal) to skip PyInstaller unpack delay
    }
    // Aria2 must be initialized above Helpers (Setup.cs compiles before Peer.cs).
    static readonly Helper Aria2 = new Helper{Name="aria2",Url="https://github.com/aria2/aria2/releases/download/release-1.37.0/aria2-1.37.0-win-64bit-build1.zip",
        Sha256="67d015301eef0b612191212d564c5bb0a14b5b9c4796b76454276a4d28d9b288",Files=new[]{"aria2c.exe","COPYING"}};
    // Same pinned versions and checksums as the release workflow.
    static readonly Helper[] Helpers = {
        new Helper{Name="yt-dlp",Url="https://github.com/yt-dlp/yt-dlp/releases/download/2026.11.23/yt-dlp_win.zip",
            Sha256="824860984b96ca01de09f98f7bfd74ed7bbdce72a3340b51af8b9dc5ee037a5f",ExtractTree=true},
        new Helper{Name="Deno",Url="https://github.com/denoland/deno/releases/download/v2.9.8/deno-x86_64-pc-windows-msvc.zip",
            Sha256="cba84b26e0df5ae7f74fc66b86a95b866872a86292ebd84fa1e959927edd93bf",Files=new[]{"deno.exe"}},
        new Helper{Name="FFmpeg",Url="https://github.com/GyanD/codexffmpeg/releases/download/9.1/ffmpeg-9.1-essentials_build.zip",
            Sha256="b9bbbb3acece000cbeec994f856649354e52c773807841e78908374b24d658fd",Files=new[]{"ffmpeg.exe","LICENSE"}},
        Aria2,
    };
    static string HelperFile(Helper h){return h.ExtractTree?"yt-dlp.exe":h.Files==null?h.Exe??"yt-dlp.exe":h.Files[0];}
    static bool HelperReady(Helper h){
        if(h==null)return true;
        return h.ExtractTree?(File.Exists(VideoTool("yt-dlp.exe"))&&Directory.Exists(VideoTool("_internal"))):File.Exists(VideoTool(HelperFile(h)));
    }
    static bool HelpersReady(){return Helpers.All(HelperReady);}

    volatile bool helperBusy;
    volatile string helperStatus;
    string helperError;

    void EnsureHelpers(){
        if(helperBusy||HelpersReady())return;
        helperBusy=true;helperError=null;
        new Thread(()=>{
            try {
                Directory.CreateDirectory(Path.Combine(Root,"tools"));
                foreach(var h in Helpers.Where(x=>!HelperReady(x)))FetchHelper(h);
                Log("HELPERS","Video helpers ready");
            } catch(Exception e){helperError=e.Message;Log("HELPERS",e.ToString());}
            helperBusy=false;helperStatus=null;
            try{BeginInvoke(new Action(()=>{
                if(helperError!=null&&!File.Exists(VideoTool("yt-dlp.exe")))
                    ShowToast("Could not download the video helpers. Check the internet connection, then restart Parcel.");
                Draw();
            }));}catch(InvalidOperationException){}
        }){IsBackground=true}.Start();
    }
    void FetchHelper(Helper h){
        string temp=Path.Combine(Root,"tools",h.Name+".download");
        var request=(HttpWebRequest)WebRequest.Create(h.Url);
        request.UserAgent="Parcel";request.Timeout=30000;request.ReadWriteTimeout=60000;
        using(var response=(HttpWebResponse)request.GetResponse())
        using(var input=response.GetResponseStream())
        using(var output=new FileStream(temp,FileMode.Create,FileAccess.ReadWrite))
        using(var sha=SHA256.Create()){
            long total=response.ContentLength,done=0;
            var buffer=new byte[256*1024];int n;
            while((n=input.Read(buffer,0,buffer.Length))>0){
                output.Write(buffer,0,n);sha.TransformBlock(buffer,0,n,null,0);done+=n;
                helperStatus="Downloading "+h.Name+(total>0?"  "+(done*100/total)+"%":"  "+SizeOf(done));
            }
            sha.TransformFinalBlock(new byte[0],0,0);
            string hash=BitConverter.ToString(sha.Hash).Replace("-","").ToLowerInvariant();
            if(hash!=h.Sha256)throw new IOException(h.Name+" checksum did not match. The download was discarded.");
        }
        try {
            if(h.ExtractTree){
                helperStatus="Unpacking "+h.Name;
                string stage=Path.Combine(Root,"tools",h.Name+".stage");
                if(Directory.Exists(stage))Directory.Delete(stage,true);
                ZipFile.ExtractToDirectory(temp,stage);
                if(!File.Exists(Path.Combine(stage,"yt-dlp.exe"))||!Directory.Exists(Path.Combine(stage,"_internal")))
                    throw new IOException(h.Name+" package was incomplete.");
                for(int w=0;w<60&&active.Values.Any(r=>r.Job.Video);w++)Thread.Sleep(500);
                string internalDest=VideoTool("_internal"),internalOld=VideoTool("_internal.old");
                if(Directory.Exists(internalOld))try{Directory.Delete(internalOld,true);}catch(Exception){}
                if(Directory.Exists(internalDest))Directory.Move(internalDest,internalOld);
                Directory.Move(Path.Combine(stage,"_internal"),internalDest);
                Replace(Path.Combine(stage,"yt-dlp.exe"),VideoTool("yt-dlp.exe"));
                if(Directory.Exists(internalOld))try{Directory.Delete(internalOld,true);}catch(Exception){}
                if(Directory.Exists(stage))try{Directory.Delete(stage,true);}catch(Exception){}
                return;
            }
            if(h.Files==null){Replace(temp,VideoTool(HelperFile(h)));return;}
            helperStatus="Unpacking "+h.Name;
            using(var zip=ZipFile.OpenRead(temp)){
                foreach(var want in h.Files){
                    var entry=zip.Entries.FirstOrDefault(e=>String.Equals(e.Name,want,StringComparison.OrdinalIgnoreCase));
                    if(entry==null)continue;
                    string target=VideoTool(want=="LICENSE"||want=="COPYING"?h.Name.ToLowerInvariant()+"-LICENSE.txt":want);
                    string part=target+".part";
                    entry.ExtractToFile(part,true);
                    Replace(part,target);
                }
            }
            if(!File.Exists(VideoTool(h.Files[0])))throw new IOException(h.Name+" package did not contain "+h.Files[0]+".");
        } finally {DeleteQuietly(temp);}
    }
    static void Replace(string source,string target){if(File.Exists(target))File.Delete(target);File.Move(source,target);}
    // Video jobs that start while the helpers are still downloading wait here only when yt-dlp.exe is not present yet.
    void WaitForHelpers(Run r){
        if(!HelpersReady()&&!helperBusy)try{BeginInvoke(new Action(EnsureHelpers));}catch(InvalidOperationException){}
        while(helperBusy&&!File.Exists(VideoTool("yt-dlp.exe"))&&!r.Pause)Thread.Sleep(500);
        if(r.Pause)throw new OperationCanceledException();
        if(!File.Exists(VideoTool("yt-dlp.exe")))throw new IOException("The video helpers are not installed yet. Check the internet connection, then restart Parcel.");
    }

    // Files extracted from a ZIP downloaded in a browser carry the "from the internet" mark. Remove it from Parcel's own files.
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern bool DeleteFile(string path);
    static void UnblockFiles(){
        try {
            foreach(var file in Directory.GetFiles(Root,"*",SearchOption.AllDirectories))DeleteFile(file+":Zone.Identifier");
        } catch(Exception e){Log("UNBLOCK",e.Message);}
    }

    // Registers the native messaging host for Chrome, Edge and Brave. Runs at every start, so a moved folder keeps working.
    static void RegisterHost(IEnumerable<string> extra){
        var ids=new List<string>{ExtensionId};
        foreach(var id in extra)if(!ids.Contains(id))ids.Add(id);
        string manifest=Path.Combine(Data,"host.json");
        File.WriteAllText(manifest,Json.Serialize(new {name=Host,description="Parcel",path=Application.ExecutablePath,type="stdio",allowed_origins=ids.Select(id=>"chrome-extension://"+id+"/").ToArray()}));
        // A PARCEL_DATA test profile must not take over the browser link of the everyday install.
        if(!String.IsNullOrEmpty(Environment.GetEnvironmentVariable("PARCEL_DATA")))return;
        foreach(var browser in BrowserKeys)using(var key=Registry.CurrentUser.CreateSubKey(browser+Host))key.SetValue("",manifest);
    }
    static List<string> KnownIds(){
        var ids=new List<string>();
        try {
            string manifest=Path.Combine(Data,"host.json");
            if(File.Exists(manifest)){
                var d=Json.Deserialize<Dictionary<string,object>>(File.ReadAllText(manifest));
                object list;
                if(d.TryGetValue("allowed_origins",out list))
                    foreach(var o in (System.Collections.IEnumerable)list){
                        var m=System.Text.RegularExpressions.Regex.Match(Convert.ToString(o),"^chrome-extension://([a-p]{32})/$");
                        if(m.Success)ids.Add(m.Groups[1].Value);
                    }
            }
        } catch(Exception e){Log("CONNECT",e.Message);}
        return ids;
    }
    volatile bool extensionLoaded=true;
    void PrepareMachine(){
        new Thread(()=>{
            UnblockFiles();
            RepairStartup();
            List<string> found=new List<string>();
            try {found=DetectExtensionIds();} catch(Exception e){Log("CONNECT",e.Message);}
            try {RegisterHost(KnownIds().Concat(found));Log("CONNECT","Browser link registered");}
            catch(Exception e){Log("CONNECT",e.Message);}
            extensionLoaded=found.Count>0;
            try{BeginInvoke(new Action(()=>{UpdateGuide();EnsureHelpers();}));}catch(InvalidOperationException){}
        }){IsBackground=true}.Start();
    }
}
