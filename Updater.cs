using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

// One-click updates from the public GitHub releases, like MusicPlus: check, download the small
// Parcel-Setup.zip, verify SHA-256 and version, swap files next to the running EXE and restart.
sealed partial class Parcel {
    const string Repo = "minhhoang140800/Parcel";
    sealed class ReleaseOffer { public string Tag, Url, Sha256; }
    bool checkingUpdate, applyingUpdate;
    string offeredTag;
    ReleaseOffer offeredInfo;
    DateTime nextAutoCheck = DateTime.UtcNow.AddSeconds(20);

    static Version CurrentVersion(){return typeof(Parcel).Assembly.GetName().Version;}
    static Version TagVersion(string tag){
        Version v;
        return tag!=null&&Regex.IsMatch(tag,@"^v\d+\.\d+\.\d+$")&&Version.TryParse(tag.Substring(1)+".0",out v)?v:null;
    }
    static bool TrustedUpdateUrl(string url){
        return !String.IsNullOrEmpty(url)
            &&(url.StartsWith("https://raw.githubusercontent.com/"+Repo+"/",StringComparison.OrdinalIgnoreCase)
            ||url.StartsWith("https://github.com/"+Repo+"/",StringComparison.OrdinalIgnoreCase));
    }
    static string Fetch(string url,int timeout){
        var request=(HttpWebRequest)WebRequest.Create(url);
        request.UserAgent="Parcel/"+CurrentVersion().ToString(3);
        request.Accept="application/vnd.github+json";
        request.Timeout=timeout;request.ReadWriteTimeout=timeout;
        request.Headers["Cache-Control"]="no-cache";
        using(var response=(HttpWebResponse)request.GetResponse())
        using(var reader=new StreamReader(response.GetResponseStream()))return reader.ReadToEnd();
    }
    static ReleaseOffer ParseManifest(string json){
        var d=Json.Deserialize<Dictionary<string,object>>(json);
        string tag=Value(d,"tag"),url=Value(d,"url"),sha=Value(d,"sha256").Trim().ToLowerInvariant();
        return TagVersion(tag)!=null&&Regex.IsMatch(sha,"^[0-9a-f]{64}$")&&TrustedUpdateUrl(url)
            ?new ReleaseOffer{Tag=tag,Url=url,Sha256=sha}:null;
    }
    // Instant channel: release/update.json pushed directly to main is live at once without waiting for CI.
    static ReleaseOffer ManifestOffer(){
        try {
            var meta=Json.Deserialize<Dictionary<string,object>>(Fetch("https://api.github.com/repos/"+Repo+"/contents/release/update.json",10000));
            var b64=Value(meta,"content").Replace("\r","").Replace("\n","");
            if(b64.Length>0){
                var offer=ParseManifest(System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(b64)));
                if(offer!=null)return offer;
            }
        } catch(Exception){}
        try {
            var offer=ParseManifest(Fetch("https://raw.githubusercontent.com/"+Repo+"/main/release/update.json?t="+DateTime.UtcNow.Ticks,10000));
            if(offer!=null)return offer;
        } catch(Exception){}
        return null;
    }
    static string RedirectReleaseTag(){
        try {
            var request=(HttpWebRequest)WebRequest.Create("https://github.com/"+Repo+"/releases/latest");
            request.AllowAutoRedirect=false;request.UserAgent="Parcel";request.Timeout=12000;
            using(var response=(HttpWebResponse)request.GetResponse()){
                var m=Regex.Match(response.Headers["Location"]??"",@"/releases/tag/(v\d+\.\d+\.\d+)$");
                if(m.Success&&TagVersion(m.Groups[1].Value)!=null)return m.Groups[1].Value;
            }
        } catch(Exception){}
        return null;
    }
    // Latest release offer: picks whichever is newer between the instant branch manifest and GitHub Releases.
    static ReleaseOffer LatestOffer(){
        var manifest=ManifestOffer();
        var relTag=RedirectReleaseTag();
        if(relTag==null&&manifest==null){
            try {
                var d=Json.Deserialize<Dictionary<string,object>>(Fetch("https://api.github.com/repos/"+Repo+"/releases/latest",15000));
                var tag=Value(d,"tag_name");
                if(TagVersion(tag)!=null)relTag=tag;
            } catch(Exception e){Log("UPDATE","API check failed: "+e.Message);}
        }
        if(manifest!=null&&(relTag==null||TagVersion(manifest.Tag)>=TagVersion(relTag)))return manifest;
        if(relTag!=null)return new ReleaseOffer{Tag=relTag};
        throw new IOException("Could not read the latest version from GitHub.");
    }

    // Manual: Settings > Update. Automatic: shortly after start, then every 12 hours (quiet unless a new version exists).
    void CheckUpdate(){CheckUpdate(false);}
    void CheckUpdate(bool quiet){
        if(checkingUpdate||applyingUpdate)return;
        checkingUpdate=true;
        if(!quiet)ShowUpdate("Checking for updates…",null);
        new Thread(()=>{
            ReleaseOffer offer=null;string error=null;
            try {offer=LatestOffer();} catch(Exception e){error=e.Message;Log("UPDATE",e.ToString());}
            try{BeginInvoke(new Action(()=>{
                checkingUpdate=false;
                var tag=offer!=null?offer.Tag:null;
                var version=TagVersion(tag);
                if(error!=null||version==null){if(!quiet)ShowUpdate("Could not check for updates. Check the internet connection and try again.",null);return;}
                if(version<=CurrentVersion()){
                    offeredTag=null;offeredInfo=null;UpdateGuide();
                    if(!quiet){ShowUpdate("Parcel "+CurrentVersion().ToString(3)+" is the latest version.",null);UpdateHelperQuietly(true);}
                    return;
                }
                offeredInfo=offer;offeredTag=tag;UpdateGuide();
                ShowUpdate("Parcel "+tag.Substring(1)+" is available.",tag);
            }));}catch(InvalidOperationException){}
        }){IsBackground=true}.Start();
    }

    static readonly string[] UpdateFiles={"Parcel.exe","Update.ps1","README.md","HUONG DAN.txt"};
    static bool AllowedUpdateFile(string relative){
        if(relative.Contains("..")||Path.IsPathRooted(relative))return false;
        return UpdateFiles.Contains(relative,StringComparer.OrdinalIgnoreCase)
            ||Regex.IsMatch(relative,@"^extension\\[A-Za-z0-9_.-]+\.(js|json|html|png)$",RegexOptions.IgnoreCase);
    }
    void ApplyUpdate(string tag){
        if(applyingUpdate)return;
        if(active.Count>0){ShowUpdate("Pause or finish the current downloads, then press Update again.",tag);return;}
        var direct=offeredInfo!=null&&offeredInfo.Tag==tag?offeredInfo:null;
        applyingUpdate=true;updateBlocked=1;
        ShowUpdate("Downloading Parcel "+tag.Substring(1)+"…",null);
        new Thread(()=>{
            string failure=null,stage=null;
            try {
                stage=Path.Combine(Path.GetTempPath(),"Parcel-update-"+Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(stage);
                string zip=Path.Combine(stage,"Parcel-Setup.zip");
                string baseUrl="https://github.com/"+Repo+"/releases/download/"+tag+"/";
                using(var client=new WebClient()){
                    client.Headers[HttpRequestHeader.UserAgent]="Parcel";
                    string expected=null;
                    if(direct!=null&&TrustedUpdateUrl(direct.Url)&&Regex.IsMatch(direct.Sha256??"","^[0-9a-f]{64}$")){
                        try {client.DownloadFile(direct.Url,zip);expected=direct.Sha256;}
                        catch(Exception e){Log("UPDATE","Direct package fallback: "+e.Message);DeleteQuietly(zip);}
                    }
                    if(expected==null){
                        client.DownloadFile(baseUrl+"Parcel-Setup.zip",zip);
                        expected=client.DownloadString(baseUrl+"Parcel-Setup.zip.sha256").Trim().Split(' ')[0].ToLowerInvariant();
                    }
                    string actual;
                    using(var sha=SHA256.Create())using(var f=File.OpenRead(zip))actual=BitConverter.ToString(sha.ComputeHash(f)).Replace("-","").ToLowerInvariant();
                    if(!Regex.IsMatch(expected,"^[0-9a-f]{64}$")||actual!=expected)throw new IOException("The downloaded update did not match its checksum.");
                }
                string payload=Path.Combine(stage,"payload");
                ZipFile.ExtractToDirectory(zip,payload);
                string top=Directory.Exists(Path.Combine(payload,"Parcel"))?Path.Combine(payload,"Parcel"):payload;
                string exe=Path.Combine(top,"Parcel.exe");
                if(!File.Exists(exe)||!File.Exists(Path.Combine(top,"extension","manifest.json")))throw new IOException("The update package is incomplete.");
                if(new Version(FileVersionInfo.GetVersionInfo(exe).FileVersion)!=TagVersion(tag))throw new IOException("The update package version does not match "+tag+".");
                Invoke(new Action(()=>ShowUpdate("Installing Parcel "+tag.Substring(1)+"…",null)));
                Install(top);
                Log("UPDATE","Installed "+tag);
                Invoke(new Action(()=>{
                    SaveNow();
                    Process.Start(new ProcessStartInfo(Path.Combine(Root,"Parcel.exe"),"--updated --wait-pid "+Process.GetCurrentProcess().Id){UseShellExecute=false});
                    exiting=true;Close();
                }));
                return;
            } catch(Exception e){failure=e.Message;Log("UPDATE",e.ToString());}
            finally {try{if(stage!=null&&Directory.Exists(stage))Directory.Delete(stage,true);}catch(Exception){}}
            try{BeginInvoke(new Action(()=>{applyingUpdate=false;updateBlocked=0;ShowUpdate("Update failed: "+failure,tag);}));}catch(InvalidOperationException){}
        }){IsBackground=true}.Start();
    }
    // A running EXE can be renamed but not overwritten, so the old one steps aside as Parcel.exe.old.
    static void Install(string source){
        var done=new List<string>();
        string backup=Path.Combine(Data,"update-backup");
        if(Directory.Exists(backup))Directory.Delete(backup,true);
        try {
            foreach(var file in Directory.GetFiles(source,"*",SearchOption.AllDirectories)){
                string relative=file.Substring(source.Length).TrimStart('\\');
                if(!AllowedUpdateFile(relative))continue;
                string target=Path.Combine(Root,relative);
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                if(File.Exists(target)){
                    string saved=Path.Combine(backup,relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(saved));
                    File.Copy(target,saved,true);
                    if(relative.Equals("Parcel.exe",StringComparison.OrdinalIgnoreCase)){
                        string old=target+".old";
                        if(File.Exists(old))File.Delete(old);
                        File.Move(target,old);
                    }
                }
                File.Copy(file,target,true);
                done.Add(relative);
            }
        } catch(Exception){
            foreach(var relative in done){
                string saved=Path.Combine(backup,relative),target=Path.Combine(Root,relative);
                try {
                    if(relative.Equals("Parcel.exe",StringComparison.OrdinalIgnoreCase)&&File.Exists(target+".old")){File.Delete(target);File.Move(target+".old",target);}
                    else if(File.Exists(saved))File.Copy(saved,target,true);
                } catch(Exception){}
            }
            throw;
        }
    }
    static void CleanOldFiles(){
        try {foreach(var f in Directory.GetFiles(Root,"*.old"))File.Delete(f);} catch(Exception){}
    }
    void AutoUpdateTick(){
        if(DateTime.UtcNow<nextAutoCheck)return;
        nextAutoCheck=DateTime.UtcNow.AddHours(12);
        CheckUpdate(true);
        UpdateHelperQuietly(false);
    }
    // yt-dlp breaks when sites change, so it refreshes itself in the background about once a week.
    void UpdateHelperQuietly(bool force){
        if(!force&&prefs.HelperChecked>DateTime.UtcNow.AddDays(-7).Ticks)return;
        var tool=VideoTool("yt-dlp.exe");
        if(!File.Exists(tool)||helperBusy||active.Values.Any(r=>r.Job.Video))return;
        prefs.HelperChecked=DateTime.UtcNow.Ticks;SavePrefs();
        new Thread(()=>{
            try {
                var info=new ProcessStartInfo(tool,"--ignore-config -U"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
                using(var p=Process.Start(info)){
                    var output=p.StandardOutput.ReadToEndAsync();var errors=p.StandardError.ReadToEndAsync();
                    if(!p.WaitForExit(120000)){KillTree(p);return;}
                    Log("HELPERS","yt-dlp -U: "+(output.Result+" "+errors.Result).Replace("\r"," ").Replace("\n"," | "));
                }
            } catch(Exception e){Log("HELPERS",e.Message);}
        }){IsBackground=true}.Start();
    }
}
