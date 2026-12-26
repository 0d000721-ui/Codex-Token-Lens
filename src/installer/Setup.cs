using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace TokenLensSetup {
sealed class CardOptions {
    public bool Enabled=true, Compact=false, ShowTPS=true, ShowCache=true, ShowReason=true, ShowTime=true, ShowTiming=true;
    public string Scope="thread", Accent="blue";
    public int Blur=15, Radius=14;
    public void Validate(){
        if((Scope!="thread"&&Scope!="turn")||(Accent!="blue"&&Accent!="orange"&&Accent!="green")||
            Blur<0||Blur>30||Radius<0||Radius>28)throw new InvalidDataException(LensLanguage.T("用量卡选项无效。"));
    }
}
sealed class Settings {
    public int Version;
    public int Transparency = 80;
    public CardOptions Card=new CardOptions();
    public string SetupPath,SetupHash;
    public bool Override, CreatedDoc;
    public string DocSeparator = "", CssSeparator = "";
    public Dictionary<string,string> Files = new Dictionary<string,string>();
}

// Keep other tools' instructions byte-for-byte, including UTF-8 BOM and EOLs.
sealed class ManagedPart {
    readonly string start, end;
    public ManagedPart(string begin, string finish){start=begin;end=finish;}
    static bool MarkerLine(string text,int at,int length){
        int after=at+length;
        return (at==0||text[at-1]=='\n'||at==1&&text[0]=='\uFEFF')&&
            (after==text.Length||text[after]=='\n'||text[after]=='\r');
    }
    public string Edit(string text,string replacement,ref string separator) {
        int a=text.IndexOf(start,StringComparison.Ordinal), b=text.IndexOf(end,StringComparison.Ordinal);
        string nl=text.Contains("\r\n")?"\r\n":"\n";
        if(replacement!=null)replacement=replacement.Trim().Replace("\r\n","\n").Replace("\n",nl);
        if(a<0 && b<0) {
            if(replacement==null)return text;
            separator=text.Length==0 || text=="\uFEFF" || text.EndsWith("\n") ? "" : nl;
            return text+separator+replacement+nl;
        }
        if(a<0 || b<a || a!=text.LastIndexOf(start,StringComparison.Ordinal) || b!=text.LastIndexOf(end,StringComparison.Ordinal) ||
            !MarkerLine(text,a,start.Length)||!MarkerLine(text,b,end.Length))
            throw new InvalidDataException(LensLanguage.T("发现重复或不完整的用量卡标记，已停止。请检查 ")+start);
        b+=end.Length;
        if(replacement!=null){
            string old=text.Substring(a,b-a);
            if(old.Replace("\r\n","\n")==replacement.Replace("\r\n","\n"))return text;
            return text.Substring(0,a)+replacement+text.Substring(b);
        }
        if(text.Length>b && text[b]=='\r')b++;
        if(text.Length>b && text[b]=='\n')b++;
        bool canRemoveSeparator=b==text.Length||text[b]=='\r'||text[b]=='\n';
        if(canRemoveSeparator && (separator=="\n"||separator=="\r\n") && text.Substring(0,a).EndsWith(separator,StringComparison.Ordinal))
            a-=separator.Length;
        return text.Substring(0,a)+text.Substring(b);
    }
}

sealed class Changes {
    sealed class Change {
        public string Path;
        public byte[] Before,After;
    }
    readonly List<Change> entries=new List<Change>();
    public static void CheckPath(string path){
        for(string x=Path.GetFullPath(path);x!=null;x=Path.GetDirectoryName(x)){
            if((Directory.Exists(x)||File.Exists(x)) && (File.GetAttributes(x)&FileAttributes.ReparsePoint)!=0)
                throw new IOException(LensLanguage.T("为避免写到链接目标，已停止。请检查 ")+x);
        }
    }
    public static byte[] Read(string path){
        CheckPath(path);
        return File.Exists(path)?File.ReadAllBytes(path):null;
    }
    static bool Equal(byte[] a,byte[] b){return a==null?b==null:b!=null&&a.SequenceEqual(b);}
    public void Add(string path,byte[] before,byte[] after){
        if(!Equal(before,after))entries.Add(new Change{Path=path,Before=before,After=after});
    }
    static void Write(string path,byte[] expected,byte[] value){
        if(!Equal(Read(path),expected))throw new IOException(LensLanguage.T("文件正在被其他程序修改，请稍后重试。\n")+path);
        if(value==null){ File.Delete(path);return; }
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            File.WriteAllBytes(temp,value);
            if(expected==null)File.Move(temp,path);
            else File.Replace(temp,path,null);
        }finally{if(File.Exists(temp))File.Delete(temp);}
    }
    public void Commit(string backupRoot){
        if(entries.Count==0)return;
        string backup=Path.Combine(backupRoot,DateTime.Now.ToString("yyyyMMdd-HHmmss-fff")+"-"+Guid.NewGuid().ToString("N").Substring(0,6));
        foreach(var c in entries.Where(x=>x.Before!=null)){
            CheckPath(backup);
            Directory.CreateDirectory(backup);
            string file=Path.Combine(backup,Path.GetFileName(c.Path));
            if(File.Exists(file))file=Path.Combine(backup,"previous-"+Path.GetFileName(c.Path));
            File.WriteAllBytes(file,c.Before);
        }
        var done=new Stack<Change>();
        try{
            foreach(var c in entries){
                Write(c.Path,c.Before,c.After);
                done.Push(c);
                if(!Equal(Read(c.Path),c.After))throw new IOException(LensLanguage.T("校验失败 ")+c.Path);
            }
        }catch(Exception problem){
            var failed=new List<string>();
            while(done.Count>0){var c=done.Pop();try{Write(c.Path,c.After,c.Before);}catch{failed.Add(c.Path);}}
            if(failed.Count>0)throw new IOException(LensLanguage.T("部分文件未能自动恢复，请检查备份 ")+backup+"\n"+String.Join("\n",failed));
            throw new IOException(LensLanguage.T("操作未完成，已撤回本次更改。\n")+problem.Message);
        }
    }
}

sealed class Setup {
    const string Dashboard="Codex用量.exe";
    static readonly string[] Components={"usage.cjs","widget.html","panel.html",Dashboard};
    static readonly UTF8Encoding Utf8=new UTF8Encoding(false,true);
    static readonly ManagedPart Doc=new ManagedPart("<!-- codex-token-widget:start -->","<!-- codex-token-widget:end -->");
    static readonly ManagedPart Skin=new ManagedPart("/* BEGIN local Codex Token Lens glass v1 */","/* END local Codex Token Lens glass v1 */");
    static readonly JavaScriptSerializer Json=new JavaScriptSerializer();
    readonly string home,skinRoot,style,record,backups,boardDir;
    public CardOptions Card{get;private set;}
    public bool OpenSettings;
    public string InstanceName{
        get{
            const string normal=@"Local\CodexTokenLensSetup_1";
            return String.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TOKENLENS_TEST_DREAMSKIN"))
                ?normal:normal+"_test_"+Hash(Utf8.GetBytes(skinRoot)).Substring(0,16);
        }
    }
    public readonly string Folder;
    public int Percent{get;private set;}
    public bool Glass{get{return File.Exists(style);}}
    bool reload,kept,noNode;
    public string Notice{
        get{
            var parts=new List<string>();
            if(reload)parts.Add(LensLanguage.T("重新启动 DreamSkin 后应用新样式。"));
            if(kept)parts.Add(LensLanguage.T(" 已保留修改过的旧版看板。").Trim());
            if(noNode)parts.Add(LensLanguage.T(" 对话卡需使用 Codex 内置或系统 Node.js。").Trim());
            return String.Join(" ",parts);
        }
    }
    public bool? DesktopActivated{get;private set;}
    public static string DesktopFailure{get{return LensLanguage.T("未能打开 ChatGPT，请确认已安装桌面端后重试。");}}
    public bool IsInstalled(){
        return File.Exists(record)&&Components.All(name=>File.Exists(ComponentPath(name)));
    }
    public void LoadSettings(){
        if(!IsInstalled())throw new IOException(LensLanguage.T("用量卡尚未安装或文件不完整，请先运行安装程序。"));
        var state=ReadState(Changes.Read(record));
        Percent=state.Transparency;
        Card=state.Card??new CardOptions();
        GlassStyle(Percent,Card);
        noNode=!HasNode();
    }
    string ComponentPath(string name){return Path.Combine(name==Dashboard?boardDir:Folder,name);}
    public bool EnterDesktop(){
        DesktopActivated=WindowsUI.Activate("OpenAI.Codex_2p2nqsd0c76g0!App");
        return DesktopActivated.Value;
    }

    static string Root(string key,string fallback){
        string s=Environment.GetEnvironmentVariable(key);
        if(String.IsNullOrWhiteSpace(s))s=fallback;
        if(!Path.IsPathRooted(s)||s.StartsWith(@"\\")||s.Length<4||s[1]!=':'||s[2]!='\\'&&s[2]!='/')
            throw new IOException(key+LensLanguage.T(" 需要本机绝对路径。"));
        return Path.GetFullPath(s);
    }
    public Setup(){
        home=Root("CODEX_HOME",Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".codex"));
        skinRoot=Root("TOKENLENS_TEST_DREAMSKIN",Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CodexDreamSkin"));
        Folder=Path.Combine(home,"tools","codex-token-widget");
        backups=Path.Combine(home,"tools","codex-token-widget-backups");
        record=Path.Combine(Folder,"install-state.json");
        style=Path.Combine(skinRoot,"engine","assets","dream-skin.css");
        // The embedded browser fails with 0x800700AA when the EXE itself is under .codex.
        var local=String.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TOKENLENS_TEST_DREAMSKIN"))
            ?Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData):Path.GetDirectoryName(skinRoot);
        boardDir=Path.Combine(local,"CodexTokenLens","apps",Hash(Utf8.GetBytes(home.TrimEnd('\\').ToUpperInvariant())).Substring(0,16));
    }
    static string Decode(byte[] b){return b==null?"":Utf8.GetString(b);}
    static Settings ReadState(byte[] bytes){
        var state=Json.Deserialize<Settings>(Decode(bytes).TrimStart('\uFEFF'));
        if(state==null||state.Version!=1||state.Files==null)
            throw new InvalidDataException(LensLanguage.T("安装记录无法识别，已保留原文件。"));
        foreach(string name in Components){
            string hash;
            if(!state.Files.TryGetValue(name,out hash)||hash==null||hash.Length!=64||!hash.All(Uri.IsHexDigit))
                throw new InvalidDataException(LensLanguage.T("安装记录无法识别，已保留原文件。"));
            state.Files[name]=hash.ToUpperInvariant();
        }
        return state;
    }
    public static byte[] Resource(string name){
        using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("payload."+name))
        using(var buf=new MemoryStream()){
            if(stream==null)throw new InvalidDataException(LensLanguage.T("安装包缺少组件 ")+name);
            stream.CopyTo(buf);return buf.ToArray();
        }
    }
    static string Hash(byte[] b){using(var h=SHA256.Create())return BitConverter.ToString(h.ComputeHash(b)).Replace("-","");}
    sealed class GlassTheme {
        public string Id {get;set;}
        public string Image {get;set;}
        public string Ui {get;set;}
        public Dictionary<string,object> Colors {get;set;}
        string Color(string key){
            object value;
            if(Colors==null||!Colors.TryGetValue(key,out value))return null;
            string color=value as string;
            return color!=null&&color.Length==7&&color[0]=='#'&&color.Skip(1).All(Uri.IsHexDigit)?color:null;
        }
        public string Panel {get{return Ui=="full"?Color("panel"):null;}}
        static double Channel(string color,int start){
            double c=Convert.ToInt32(color.Substring(start,2),16)/255.0;
            return c<=0.04045?c/12.92:Math.Pow((c+0.055)/1.055,2.4);
        }
        public string Scheme {
            get{
                string color=Panel??Color("background");
                if(color==null||String.IsNullOrEmpty(Id)||Id.Length>128||
                   !Id.All(c=>Char.IsLetterOrDigit(c)||c=='-'||c=='_'))return null;
                double luminance=0.2126*Channel(color,1)+0.7152*Channel(color,3)+0.0722*Channel(color,5);
                return luminance>0.179?"light":"dark";
            }
        }
    }
    GlassTheme ReadTheme(){
        if(!Glass)return new GlassTheme();
        try{
            var path=Path.Combine(skinRoot,"active-theme","theme.json");
            return Json.Deserialize<GlassTheme>(Decode(Changes.Read(path)).TrimStart('\uFEFF'))??new GlassTheme();
        }catch(Exception){return new GlassTheme();}
    }
    string GlassStyle(int transparency,CardOptions options){
        if(transparency<0 || transparency>95)throw new ArgumentOutOfRangeException("transparency",LensLanguage.T("透明度范围为 0 至 95。"));
        options.Validate();
        string css=Decode(Resource("host.css"));
        var theme=ReadTheme();
        if(theme.Scheme!=null)css=css.Replace("@"+theme.Scheme+"-theme",theme.Id);
        return css.Replace("20%, transparent",(100-transparency).ToString(CultureInfo.InvariantCulture)+"%, transparent")
            .Replace("blur(15px)","blur("+options.Blur.ToString(CultureInfo.InvariantCulture)+"px)")
            .Replace("border-radius: 14px","border-radius: "+options.Radius.ToString(CultureInfo.InvariantCulture)+"px");
    }
    public string Preview(out string panelColor,out string scheme){
        var theme=ReadTheme();
        panelColor=theme.Panel;
        scheme=theme.Scheme;
        try{
            var dir=Path.Combine(skinRoot,"active-theme");
            var name=theme.Image;
            if(String.IsNullOrEmpty(name)||name!=Path.GetFileName(name)||name.IndexOfAny(Path.GetInvalidFileNameChars())>=0)return "";
            var ext=Path.GetExtension(name).ToLowerInvariant();
            if(ext!=".jpg"&&ext!=".jpeg"&&ext!=".png"&&ext!=".webp")return "";
            var file=Path.Combine(dir,name);
            if(!File.Exists(file)||new FileInfo(file).Length>10*1024*1024)return "";
            var mime=ext==".png"?"png":ext==".webp"?"webp":"jpeg";
            return "data:image/"+mime+";base64,"+Convert.ToBase64String(Changes.Read(file));
        }catch(Exception){return "";}
    }
    public void SaveAppearance(int transparency){Save(Card,transparency,true);}
    public void SaveCard(CardOptions value,int transparency){Save(value,transparency,false);}
    void Save(CardOptions value,int transparency,bool requireStyle){
        if(value==null)throw new InvalidDataException(LensLanguage.T("未收到用量卡设置。"));
        var patch=GlassStyle(transparency,value);
        var pending=new Changes();
        var old=Changes.Read(record);
        var state=ReadState(old);
        var css=Glass?Changes.Read(style):null;
        if(css==null&&requireStyle)throw new InvalidOperationException(LensLanguage.T("未检测到 DreamSkin 样式文件，无法应用透明度。"));
        var changed=false;
        if(css!=null){
            string result=Skin.Edit(Decode(css),patch,ref state.CssSeparator);
            changed=result!=Decode(css);
            if(changed)pending.Add(style,css,Utf8.GetBytes(result));
        }
        state.Transparency=transparency;
        state.Card=value;
        pending.Add(record,old,Utf8.GetBytes(Json.Serialize(state)));
        pending.Commit(backups);
        Percent=transparency;
        Card=value;
        reload=changed&&!ReloadSkin();
    }
    static bool HasNode(){
        if(File.Exists(Environment.GetEnvironmentVariable("CODEX_MCP_NODE_PATH")))return true;
        foreach(string p in (Environment.GetEnvironmentVariable("PATH")??"").Split(';')){
            try{if(Path.IsPathRooted(p)&&File.Exists(Path.Combine(p.Trim('"'),"node.exe")))return true;}catch(ArgumentException){}
        }
        return false;
    }
    // DreamSkin watches theme content. A trailing whitespace change triggers a reload.
    bool ReloadSkin(){
        string file=Path.Combine(skinRoot,"active-theme","theme.json");
        string log=Path.Combine(skinRoot,"injector.log");
        string errors=Path.Combine(skinRoot,"injector-error.log");
        try{
            if(!File.Exists(file)||!File.Exists(log))return false;
            long prior=new FileInfo(log).Length,errorCount=File.Exists(errors)?new FileInfo(errors).Length:0;
            var original=Changes.Read(file);
            if(original==null||original.Length>1048576)return false;
            string json=Decode(original);
            if(!json.TrimEnd().EndsWith("}"))return false;
            var temp=Utf8.GetBytes(json+"\n");
            using(var stream=new FileStream(file,FileMode.Open,FileAccess.ReadWrite,FileShare.Read)){
                if(stream.Length!=original.Length)return false;
                var now=new byte[original.Length];
                if(stream.Read(now,0,now.Length)!=now.Length||!now.SequenceEqual(original))return false;
                stream.WriteByte(10);stream.Flush();
            }
            try{
                for(int i=0;i<14;i++){Thread.Sleep(180);if(new FileInfo(log).Length>prior)break;}
            }finally{
                using(var stream=new FileStream(file,FileMode.Open,FileAccess.ReadWrite,FileShare.Read)){
                    var bytes=new byte[temp.Length];
                    if(stream.Length==temp.Length&&stream.Read(bytes,0,bytes.Length)==bytes.Length&&bytes.SequenceEqual(temp))
                        stream.SetLength(original.Length);
                }
            }
            return new FileInfo(log).Length>prior&&(!File.Exists(errors)||new FileInfo(errors).Length==errorCount);
        }catch(IOException){return false;}catch(UnauthorizedAccessException){return false;}
    }
    public string Update(bool uninstall,int? percent){
        byte[] oldState=Changes.Read(record);
        if(uninstall&&oldState==null)return LensLanguage.T("未检测到此安装包管理的用量卡。");
        var state=oldState==null?new Settings{Version=1}:ReadState(oldState);
        var pending=new Changes();
        string global=Path.Combine(home,"AGENTS.md"),over=Path.Combine(home,"AGENTS.override.md");
        var globalBytes=Changes.Read(global);
        var overBytes=Changes.Read(over);
        bool useOverride=!String.IsNullOrWhiteSpace(Decode(overBytes).TrimStart('\uFEFF'));
        string docPath=useOverride?over:global,otherPath=useOverride?global:over;
        var orig=useOverride?overBytes:globalBytes;
        var other=useOverride?globalBytes:overBytes;
        string inactive=Decode(other);
        string clean=Doc.Edit(inactive,null,ref state.DocSeparator);
        if(clean!=inactive){
            bool createdOther=state.CreatedDoc&&state.Override!=useOverride;
            pending.Add(otherPath,other,createdOther&&clean.Length==0?null:Utf8.GetBytes(clean));
        }
        if(oldState==null||state.Override!=useOverride||orig==null)state.CreatedDoc=orig==null;
        state.Override=useOverride;
        string outDoc=Doc.Edit(Decode(orig),uninstall?null:Decode(Resource("instructions.md")),ref state.DocSeparator);
        var keep=new List<string>();
        var languageFile=Path.Combine(Folder,"language.txt");
        var language=Changes.Read(languageFile);
        if(!uninstall&&language==null){
            string initial=oldState!=null||clean!=inactive||Decode(orig).Contains("<!-- codex-token-widget:start -->")?"zh-CN":"auto";
            pending.Add(languageFile,null,Utf8.GetBytes(initial));
        }
        if(uninstall&&language!=null){
            if(LensLanguage.ParseChoice(language)!=null)pending.Add(languageFile,language,null);
            else keep.Add("language.txt");
        }
        string legacy=Path.Combine(Folder,Dashboard);
        string legacyHash;
        if(File.Exists(legacy)){
            var bytes=Changes.Read(legacy);
            if(state.Files.TryGetValue(Dashboard,out legacyHash)&&legacyHash==Hash(bytes))pending.Add(legacy,bytes,null);
            else keep.Add(legacy);
        }
        if(!uninstall){
            state.SetupPath=Application.ExecutablePath;
            state.SetupHash=Hash(File.ReadAllBytes(state.SetupPath));
        }
        foreach(string name in Components){
            string f=ComponentPath(name);
            byte[] b=Changes.Read(f);
            if(uninstall){
                if(b==null)continue;
                string expected;
                if(state.Files.TryGetValue(name,out expected)&&Hash(b)==expected)pending.Add(f,b,null);
                else keep.Add(name);
            }else{
                var asset=Resource(name);
                pending.Add(f,b,asset);state.Files[name]=Hash(asset);
            }
        }
        bool skinChanged=false;
        state.Transparency=percent??state.Transparency;
        Card=state.Card??new CardOptions();
        state.Card=Card;
        string patch=uninstall?null:GlassStyle(state.Transparency,Card);
        byte[] old=Glass?Changes.Read(style):null;
        if(old!=null){
            string css=Decode(old);
            string result=Skin.Edit(css,patch,ref state.CssSeparator);
            skinChanged=result!=css;
            if(skinChanged)pending.Add(style,old,Utf8.GetBytes(result));
        }
        if(outDoc!=Decode(orig))pending.Add(docPath,orig,uninstall&&state.CreatedDoc&&outDoc.Length==0?null:Utf8.GetBytes(outDoc));
        pending.Add(record,oldState,uninstall?null:Utf8.GetBytes(Json.Serialize(state)));
        pending.Commit(backups);
        Percent=state.Transparency;
        if(!uninstall)LensLanguage.Refresh();
        bool needsReload=skinChanged&&!ReloadSkin();
        string notice=needsReload?LensLanguage.T(" 重新启动 DreamSkin 后应用外观更改。"):"";
        if(uninstall){
            foreach(string dir in new[]{Folder,boardDir}){
                if(Directory.Exists(dir)&&!Directory.EnumerateFileSystemEntries(dir).Any())
                    try{Directory.Delete(dir,false);}catch(IOException){}catch(UnauthorizedAccessException){}
            }
            return LensLanguage.T("已移除用量卡和配套看板。历史对话、用量快照及备份已保留。")+notice+(keep.Count>0?LensLanguage.T("\n已保留修改过的文件 ")+String.Join(LensLanguage.T("、"),keep):"");
        }
        reload=needsReload;kept=keep.Count>0;noNode=!HasNode();
        return (LensLanguage.T("用量卡已安装。")+" "+Notice).TrimEnd();
    }
    public void OpenDashboard(){
        string exe=ComponentPath(Dashboard);
        if(Hash(Changes.Read(exe)??new byte[0])!=Hash(Resource(Dashboard)))throw new IOException(LensLanguage.T("看板文件已更改，请重新运行安装包。"));
        var start=new ProcessStartInfo(exe){UseShellExecute=false,WorkingDirectory=boardDir};
        start.EnvironmentVariables["CODEX_HOME"]=home;
        Process.Start(start);
    }
}

static class Program {
    [DllImport("user32.dll")]static extern bool SetProcessDpiAwarenessContext(IntPtr value);
    [DllImport("user32.dll")]static extern bool SetProcessDPIAware();
    [STAThread]internal static int Main(string[] args){
        bool quiet=args.Contains("--quiet");
        try{
            bool launch=args.Length==0;
            bool uninstall=args.Contains("--uninstall");
            int? percent=null;
            for(int i=0;i<args.Length;i++){
                if(args[i]=="--transparency"&&i+1<args.Length)percent=Int32.Parse(args[++i],CultureInfo.InvariantCulture);
                else if(args[i]!="--quiet"&&args[i]!="--uninstall"&&args[i]!="--install"&&args[i]!="--manage"&&args[i]!="--settings")throw new ArgumentException(LensLanguage.T("不支持的参数 ")+args[i]);
            }
            if(!quiet){
                try{SetProcessDpiAwarenessContext(new IntPtr(-4));}catch(EntryPointNotFoundException){SetProcessDPIAware();}
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                if(uninstall&&!WindowsUI.ConfirmRemoval())return 0;
            }
            bool first;
            var setup=new Setup{OpenSettings=args.Contains("--settings")};
            using(var gate=new Mutex(true,setup.InstanceName,out first)){
                if(!first){
                    if(args.Length==1&&setup.OpenSettings){WindowsUI.RestoreSettings();return 0;}
                    if(launch&&!setup.IsInstalled())
                        throw new InvalidOperationException(LensLanguage.T("当前配置下用量卡尚未安装或文件不完整。请先在托盘菜单中选择「退出托盘」，再运行安装程序。"));
                    if(launch&&setup.EnterDesktop())return 0;
                    if(launch||(args.Length==1&&args[0]=="--manage")){
                        WindowsUI.Restore(launch?Setup.DesktopFailure:null);
                        return 0;
                    }
                    throw new InvalidOperationException(LensLanguage.T("安装管理器已在运行，请先在托盘菜单中选择「退出托盘」。"));
                }
                if(setup.OpenSettings&&!uninstall&&!percent.HasValue){
                    setup.LoadSettings();
                    if(!quiet)WindowsUI.Show(setup);
                    return 0;
                }
                var detail=setup.Update(uninstall,percent);
                if(quiet){Console.WriteLine(detail);return 0;}
                if(uninstall)WindowsUI.Notify(detail);
                else{
                    if(launch)setup.EnterDesktop();
                    WindowsUI.Show(setup);
                }
            }
            return 0;
        }catch(Exception e){
            if(!quiet)WindowsUI.Notify(e.Message,true);
            else Console.Error.WriteLine(e.Message);
            return 1;
        }
    }
}
}
