using System;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Forms;

// One small UTF-8 preference is shared by both programs and the Node card renderer.
internal static class LensLanguage {
    static readonly string[] Codes={"zh-CN","zh-TW","en","ja","ko"};
    static DateTime loadedAt;
    static string PathName {
        get{
            var home=Environment.GetEnvironmentVariable("CODEX_HOME");
            if(String.IsNullOrWhiteSpace(home))home=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".codex");
            return Path.Combine(home,"tools","codex-token-widget","language.txt");
        }
    }
    internal static string Choice {get;private set;}
    internal static string Locale {get;private set;}
    static LensLanguage(){Refresh();}
    internal static bool Supported(string code){return code=="auto"||Array.IndexOf(Codes,code)>=0;}
    internal static string Resolve(string name){
        string tag=(name??"").Replace('_','-').ToLowerInvariant();
        switch(tag.Split('-')[0]){
            case "zh":
                if(tag.Contains("-hant")||tag.Contains("-tw")||tag.Contains("-hk")||tag.Contains("-mo"))return "zh-TW";
                return "zh-CN";
            case "ja":return "ja";
            case "ko":return "ko";
            default:return "en";
        }
    }
    internal static string T(string key){return NativeText.Get(key,Locale);}
    public static bool Refresh(){
        string choice="auto";
        try{
            var f=new FileInfo(PathName);
            if(f.Exists&&f.Length<=64){
                var value=File.ReadAllText(f.FullName,Encoding.UTF8).Trim();
                if(Supported(value))choice=value;
            }else if(!f.Exists&&File.Exists(Path.Combine(f.DirectoryName,"install-state.json")))choice="zh-CN";
            loadedAt=f.LastWriteTimeUtc;
        }catch(Exception){if(Choice!=null)return false;}
        string locale=choice=="auto"?Resolve(CultureInfo.CurrentCulture.Name):choice;
        if(Choice==choice&&Locale==locale)return false;
        Choice=choice; Locale=locale;return true;
    }
    public static void Save(string code){
        if(!Supported(code))throw new InvalidDataException(T("语言设置未保存，请重试。"));
        string path=Path.GetFullPath(PathName);
        if(!Path.IsPathRooted(PathName)||path.StartsWith(@"\\",StringComparison.Ordinal))throw new IOException(T("语言设置未保存，请重试。"));
        for(var p=path;!String.IsNullOrEmpty(p);p=Path.GetDirectoryName(p)){
            if((Directory.Exists(p)||File.Exists(p))&&(File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)
                throw new IOException(T("语言设置未保存，请重试。"));
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            File.WriteAllText(temp,code,new UTF8Encoding(false));
            if(File.Exists(path))File.Replace(temp,path,null);else File.Move(temp,path);
        }finally{if(File.Exists(temp))File.Delete(temp);}
        Refresh();
    }
    public static void Watch(Form owner,Action changed){
        var timer=new Timer {Interval=1200};
        timer.Tick+=delegate{
            DateTime next;
            try{next=File.GetLastWriteTimeUtc(PathName);}catch(IOException){return;}catch(UnauthorizedAccessException){return;}
            if(next==loadedAt)return;
            if(Refresh()&&!owner.IsDisposed)changed();
        };
        owner.Disposed+=delegate{timer.Dispose();};
        timer.Start();
    }
    // Captions are translated and may change while the dashboard is open.
    static string Marker(){
        var name=Path.GetFullPath(PathName).ToUpperInvariant();
        using(var sha=SHA256.Create())
            return "CodexTokenLens.Manager."+BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(name)),0,16);
    }
    delegate bool InspectWindow(IntPtr window,IntPtr data);
    [DllImport("user32.dll")]static extern bool EnumWindows(InspectWindow visit,IntPtr data);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern IntPtr GetProp(IntPtr window,string key);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern bool SetProp(IntPtr window,string key,IntPtr value);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern IntPtr RemoveProp(IntPtr window,string key);
    public static void RegisterManager(Form form){
        var key=Marker();
        IntPtr handle=IntPtr.Zero;
        Action attach=()=>{handle=form.Handle;SetProp(handle,key,new IntPtr(1));};
        form.HandleCreated+=delegate{attach();};
        form.HandleDestroyed+=delegate{RemoveProp(handle,key);};
        if(form.IsHandleCreated)attach();
    }
    public static IntPtr FindManager(){
        IntPtr found=IntPtr.Zero;
        string key=Marker();
        EnumWindows((w,data)=>{
            if(GetProp(w,key)==IntPtr.Zero)return true;
            found=w;return false;
        },IntPtr.Zero);
        return found;
    }
}
