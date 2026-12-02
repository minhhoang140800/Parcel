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
        public string[] Files; // entries to take from a ZIP, or null for a direct EXE
    }
    // Same pinned versions and checksums as the release workflow.
    static readonly Helper[] Helpers = {
        new Helper{Name="yt-dlp",Url="https://github.com/yt-dlp/yt-dlp/releases/download/2026.11.23/yt-dlp.exe",
            Sha256="622ed48023cac1daa52a3bf3a6ac38f03514de214b5f0fa069389fd0f6d17e5c"},
        new Helper{Name="Deno",Url="https://github.com/denoland/deno/releases/download/v2.9.8/deno-x86_64-pc-windows-msvc.zip",
            Sha256="cba84b26e0df5ae7f74fc66b86a95b866872a86292ebd84fa1e959927edd93bf",Files=new[]{"deno.exe"}},
        new Helper{Name="FFmpeg",Url="https://github.com/GyanD/codexffmpeg/releases/download/9.1/ffmpeg-9.1-essentials_build.zip",
            Sha256="b9bbbb3acece000cbeec994f856649354e52c773807841e78908374b24d658fd",Files=new[]{"ffmpeg.exe","LICENSE"}},
    };
    static string HelperFile(Helper h){return h.Files==null?"yt-dlp.exe":h.Files[0];}
    static bool HelpersReady(){return Helpers.All(h=>File.Exists(VideoTool(HelperFile(h))));}

    volatile bool helperBusy;
    volatile string helperStatus;
    string helperError;

    void EnsureHelpers(){
        if(helperBusy||HelpersReady())return;
        helperBusy=true;helperError=null;
        new Thread(()=>{
            try {
                Directory.CreateDirectory(Path.Combine(Root,"tools"));
                foreach(var h in Helpers.Where(x=>!File.Exists(VideoTool(HelperFile(x)))))FetchHelper(h);
                Log("HELPERS","Video helpers ready");
            } catch(Exception e){helperError=e.Message;Log("HELPERS",e.ToString());}
            helperBusy=false;helperStatus=null;
            try{BeginInvoke(new Action(()=>{
                if(helperError!=null)ShowToast("Could not download the video helpers. Check the internet connection, then restart Parcel.");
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
            if(h.Files==null){Replace(temp,VideoTool("yt-dlp.exe"));return;}
            helperStatus="Unpacking "+h.Name;
            using(var zip=ZipFile.OpenRead(temp)){
                foreach(var want in h.Files){
                    var entry=zip.Entries.FirstOrDefault(e=>String.Equals(e.Name,want,StringComparison.OrdinalIgnoreCase));
                    if(entry==null)continue;
                    string target=VideoTool(want=="LICENSE"?h.Name.ToLowerInvariant()+"-LICENSE.txt":want);
                    string part=target+".part";
                    entry.ExtractToFile(part,true);
                    Replace(part,target);
                }
            }
            if(!File.Exists(VideoTool(h.Files[0])))throw new IOException(h.Name+" package did not contain "+h.Files[0]+".");
        } finally {DeleteQuietly(temp);}
    }
    static void Replace(string source,string target){if(File.Exists(target))File.Delete(target);File.Move(source,target);}
    // Video jobs that start while the helpers are still downloading wait here instead of failing.
    void WaitForHelpers(Run r){
        if(!HelpersReady()&&!helperBusy)try{Invoke(new Action(EnsureHelpers));}catch(InvalidOperationException){}
        while(helperBusy&&!r.Pause)Thread.Sleep(500);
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
            List<string> found=new List<string>();
            try {found=DetectExtensionIds();} catch(Exception e){Log("CONNECT",e.Message);}
            try {RegisterHost(KnownIds().Concat(found));Log("CONNECT","Browser link registered");}
            catch(Exception e){Log("CONNECT",e.Message);}
            extensionLoaded=found.Count>0;
            try{BeginInvoke(new Action(()=>{UpdateGuide();EnsureHelpers();}));}catch(InvalidOperationException){}
        }){IsBackground=true}.Start();
    }
    // Checks again every few seconds while the setup guide is visible.
    int guideTicks;
    void CheckGuide(){
        if(extensionLoaded||++guideTicks%10!=0)return;
        new Thread(()=>{
            List<string> found;
            try {found=DetectExtensionIds();} catch(Exception){return;}
            if(found.Count==0)return;
            try {RegisterHost(KnownIds().Concat(found));} catch(Exception){}
            extensionLoaded=true;
            try{BeginInvoke(new Action(UpdateGuide));}catch(InvalidOperationException){}
        }){IsBackground=true}.Start();
    }
    // yt-dlp's own updater uses public GitHub releases and needs no sign-in.
    void UpdateVideoHelper(string note){
        ShowUpdate(note+" Updating yt-dlp…",null);
        new Thread(()=>{
            string message;
            try {
                var tool=VideoTool("yt-dlp.exe");
                if(!File.Exists(tool))throw new IOException("yt-dlp is not installed yet.");
                var info=new ProcessStartInfo(tool,"--ignore-config -U"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
                using(var p=Process.Start(info)){
                    var output=p.StandardOutput.ReadToEndAsync();var errors=p.StandardError.ReadToEndAsync();
                    if(!p.WaitForExit(120000)){KillTree(p);throw new IOException("yt-dlp update timed out.");}
                    var lines=(output.Result+"\n"+errors.Result).Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries);
                    Log("UPDATE",String.Join(" | ",lines));
                    var last=lines.LastOrDefault(l=>l.IndexOf("yt-dlp",StringComparison.OrdinalIgnoreCase)>=0)??lines.LastOrDefault()??"";
                    message=p.ExitCode==0?"yt-dlp: "+last.Trim():"yt-dlp update failed. Open the log for details.";
                }
            } catch(Exception e){message=e.Message;}
            try{BeginInvoke(new Action(()=>ShowUpdate(note+" "+message,null)));}catch(InvalidOperationException){}
        }){IsBackground=true}.Start();
    }
}
