using System;
using System.IO;
using System.Text;
using System.Drawing;
using System.Diagnostics;
using System.Reflection;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.WinForms;
using Microsoft.Web.WebView2.Core;
using System.Security.Cryptography;

namespace TokenLens {
static class App {
    public static string Local {get;private set;}
    public static string Bin;
    public static byte[] Resource(string name){
        using(var s=Assembly.GetExecutingAssembly().GetManifestResourceStream(name)){
            if(s==null)throw new Exception(LensLanguage.T("程序组件缺失 ")+name);
            using(var buf=new MemoryStream()){s.CopyTo(buf);return buf.ToArray();}
        }
    }
    public static string TextFile(string name){return Encoding.UTF8.GetString(Resource(name));}
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern IntPtr LoadLibraryW(string path);
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr dpi);
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hwnd,int cmd);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
    static void Library(string name){
        var content=Resource(name);
        var path=Path.Combine(Bin,name);
        using(var sha=SHA256.Create()){
            if(!File.Exists(path)||!sha.ComputeHash(File.ReadAllBytes(path)).SequenceEqual(sha.ComputeHash(content)))
                File.WriteAllBytes(path,content);
        }
        if(LoadLibraryW(path)==IntPtr.Zero)throw new Exception(LensLanguage.T("无法载入 ")+name);
    }
    [STAThread] static void Main(){
        try{
            try{SetProcessDpiAwarenessContext(new IntPtr(-4));}catch{SetProcessDPIAware();}
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            var home=Environment.GetEnvironmentVariable("CODEX_HOME");
            if(String.IsNullOrWhiteSpace(home))home=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".codex");
            home=Path.GetFullPath(home);
            var profileId=LensLanguage.ProfileId(home);
            var marker="CodexTokenLens.Dashboard."+profileId;
            Local=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CodexTokenLens","profiles",profileId);
            bool fresh;
            using(var instance=new Mutex(true,@"Local\"+marker,out fresh)){
                if(!fresh){
                    var ptr=LensLanguage.FindWindow(marker);
                    for(int i=0;ptr==IntPtr.Zero&&i<30;i++){
                        Thread.Sleep(50);
                        ptr=LensLanguage.FindWindow(marker);
                    }
                    if(ptr==IntPtr.Zero)throw new InvalidOperationException(LensLanguage.T("看板窗口尚未就绪，请稍后重试。"));
                    if(IsIconic(ptr))ShowWindow(ptr,9);
                    SetForegroundWindow(ptr);
                    return;
                }
                AppDomain.CurrentDomain.AssemblyResolve+=(s,a)=>{
                    var id=new AssemblyName(a.Name).Name;
                    if(id=="Microsoft.Web.WebView2.Core"||id=="Microsoft.Web.WebView2.WinForms")return Assembly.Load(Resource(id+".dll"));
                    return null;
                };
                Bin=Path.Combine(Local,"runtime","4370-1");
                Directory.CreateDirectory(Bin);
                Library("libzstd.dll"); Library("WebView2Loader.dll");
                Run(home,marker);
                GC.KeepAlive(instance);
            }
        }catch(Exception ex){MessageBox.Show(ex.GetBaseException().Message,LensLanguage.T("Codex 用量"),MessageBoxButtons.OK,MessageBoxIcon.Error);}
    }
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static void Run(string home,string marker){
        CoreWebView2Environment.SetLoaderDllFolderPath(Bin);
        using(var form=new Dashboard(home)){
            LensLanguage.RegisterWindow(form,marker);
            Application.Run(form);
        }
    }
}
class Dashboard:Form {
    readonly WebView2 view=new WebView2();
    readonly System.Windows.Forms.Timer timer=new System.Windows.Forms.Timer();
    readonly Meter meter;
    readonly string codexHome;
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern uint RegisterWindowMessage(string message);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr hwnd,uint message,IntPtr wParam,IntPtr lParam);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd,out uint pid);
    [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(uint pid);
    bool busy,mini,again;
    Rectangle normal;
    FormWindowState oldState;
    float scale;
    Size Pixels(int w,int h){return new Size((int)(w*scale),(int)(h*scale));}
    public Dashboard(string home){
        using(var g=CreateGraphics())scale=g.DpiX/96f;
        Text=LensLanguage.T("Codex 用量"); BackColor=Color.FromArgb(245,248,249);
        Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        StartPosition=FormStartPosition.CenterScreen;
        var area=Screen.FromPoint(Cursor.Position).WorkingArea;
        MinimumSize=Pixels(800,550);
        var desired=Pixels(1210,836);
        Size=new Size(Math.Min(desired.Width,area.Width-30),Math.Min(desired.Height,area.Height-32));
        view.Dock=DockStyle.Fill;Controls.Add(view);
        codexHome=home;
        meter=new Meter(codexHome,Path.Combine(App.Local,"index"));
        timer.Interval=5000;
        timer.Tick+=(s,e)=>{if(WindowState!=FormWindowState.Minimized)RefreshData(false);};
        Shown+=Initialize;
        LensLanguage.Watch(this,ApplyLanguage);
        FormClosing+=(s,e)=>{timer.Stop();};
    }
    void ApplyLanguage(){
        Text=LensLanguage.T("Codex 用量");
        if(view.CoreWebView2!=null)Send(Data.Json().Serialize(new{kind="language",language=LensLanguage.Choice,locale=LensLanguage.Locale}));
    }
    async void Initialize(object sender,EventArgs args){
        var profile=Path.Combine(App.Local,"view");
        try{
            var env=await CoreWebView2Environment.CreateAsync(null,profile,new CoreWebView2EnvironmentOptions("--disable-background-networking --disable-features=msEdgeShoppingAssistant"));
            await view.EnsureCoreWebView2Async(env);
            var web=view.CoreWebView2;
            web.Settings.AreDevToolsEnabled=false;
            web.Settings.AreDefaultContextMenusEnabled=false;
            web.Settings.AreBrowserAcceleratorKeysEnabled=false;
            web.Settings.IsStatusBarEnabled=false;
            web.Settings.IsZoomControlEnabled=false;
            web.Settings.IsGeneralAutofillEnabled=false;
            web.Settings.IsPasswordAutosaveEnabled=false;
            web.Settings.IsPinchZoomEnabled=false;
            web.NavigationStarting+=(s,e)=>{if(!e.Uri.StartsWith("data:text/html",StringComparison.OrdinalIgnoreCase)&&e.Uri!="about:blank")e.Cancel=true;};
            web.NewWindowRequested+=(s,e)=>{e.Handled=true;};
            web.PermissionRequested+=(s,e)=>{e.State=CoreWebView2PermissionState.Deny;};
            web.WebMessageReceived+=(s,e)=>{
                try{
                    string msg=e.TryGetWebMessageAsString();
                    if(msg=="ready"||msg=="refresh"){if(msg=="ready")ApplyLanguage();RefreshData(true);timer.Start();}
                    else if(msg.StartsWith("language/",StringComparison.Ordinal)){
                        try{LensLanguage.Save(msg.Substring(9));}
                        catch(Exception){throw new IOException(LensLanguage.T("语言设置未保存，请重试。"));}
                        finally{ApplyLanguage();}
                    }
                    else if(msg=="mini")Toggle();
                    else if(msg=="card-settings")OpenCardSettings();
                    else if(msg=="license")Send(Data.Json().Serialize(new{kind="license",text=App.TextFile("ProjectLicense")+"\n\n"+App.TextFile("ZstdLicense")+"\n\n"+App.TextFile("WVLicense")+"\n\n"+App.TextFile("WVNotice")}));
                    else if(msg.StartsWith("csv|",StringComparison.Ordinal))BeginInvoke((Action)(()=>Export(msg.Substring(4))));
                }catch(Exception ex){MessageBox.Show(this,ex.Message,LensLanguage.T("Codex 用量"));}
            };
            web.NavigateToString(App.TextFile("ui"));
        }catch(Exception ex){
            var cause=ex.GetBaseException();
            var resourceBusy=unchecked((int)0x800700AA);
            var message=ex.HResult==resourceBusy||cause.HResult==resourceBusy
                ?LensLanguage.T("WebView2 无法打开看板，资源正被占用（0x800700AA）。请关闭正在运行的看板后重试。\n看板路径 ")+Application.ExecutablePath+LensLanguage.T("\n数据目录 ")+profile
                :LensLanguage.T("无法启动界面，请检查 Microsoft Edge WebView2 运行时。\n")+cause.Message;
            MessageBox.Show(this,message,Text);
            Close();
        }
    }
    void OpenCardSettings(){
        try{
            var manager=LensLanguage.FindManager();
            if(manager!=IntPtr.Zero){
                var message=RegisterWindowMessage("CodexTokenLens.OpenCardSettings.v1");
                uint pid;
                if(GetWindowThreadProcessId(manager,out pid)!=0)AllowSetForegroundWindow(pid);
                if(message!=0&&PostMessage(manager,message,IntPtr.Zero,IntPtr.Zero))return;
                throw new InvalidOperationException();
            }
            LaunchSettings();
        }catch(Exception){
            MessageBox.Show(this,LensLanguage.T("无法打开卡片设置。请重新运行安装程序，然后重试。"),Text,MessageBoxButtons.OK,MessageBoxIcon.Information);
        }
    }
    void LaunchSettings(){
        var record=Path.Combine(codexHome,"tools","codex-token-widget","install-state.json");
        var state=Data.Json().Deserialize<System.Collections.Generic.Dictionary<string,object>>(File.ReadAllText(record));
        var path=state.S("SetupPath");
        if(path.Length<4||path[1]!=':'||path[2]!='\\'||path.IndexOf(':',2)>=0
            ||!String.Equals(Path.GetExtension(path),".exe",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException();

        path=Path.GetFullPath(path);
        if(new DriveInfo(Path.GetPathRoot(path)).DriveType!=DriveType.Fixed)
            throw new InvalidDataException();
        for(var item=path;!String.IsNullOrEmpty(item);item=Path.GetDirectoryName(item)){
            if((File.GetAttributes(item)&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException();
        }

        using(var file=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read))
        using(var sha=SHA256.Create()){
            var hash=BitConverter.ToString(sha.ComputeHash(file)).Replace("-","");
            if(!String.Equals(hash,state.S("SetupHash"),StringComparison.Ordinal))throw new InvalidDataException();

            file.Position=0;
            using(var contents=new MemoryStream()){
                file.CopyTo(contents);
                var resources=Assembly.ReflectionOnlyLoad(contents.ToArray()).GetManifestResourceNames();
                if(!resources.Contains("payload.manage.html")||!resources.Contains("payload.usage.cjs"))
                    throw new InvalidDataException();
            }

            using(var process=Process.Start(new ProcessStartInfo(path,"--settings") {
                UseShellExecute=false, WorkingDirectory=Path.GetDirectoryName(path)
            })){
                if(process==null)throw new InvalidOperationException();
            }
        }
    }
    void Toggle(){
        var area=Screen.FromControl(this).WorkingArea;
        mini=!mini;
        if(mini){
            oldState=WindowState;
            normal=WindowState==FormWindowState.Normal?Bounds:RestoreBounds;
            WindowState=FormWindowState.Normal;
            MinimumSize=Size.Empty; FormBorderStyle=FormBorderStyle.FixedSingle; MaximizeBox=false;
            ClientSize=Pixels(366,158);
            Location=new Point(area.Right-Width-20,area.Top+24);TopMost=true;
        }else{
            TopMost=false;FormBorderStyle=FormBorderStyle.Sizable;MaximizeBox=true;
            MinimumSize=Pixels(800,550); Bounds=normal; WindowState=oldState;
        }
        Send(mini?"{\"kind\":\"mini\",\"value\":true}":"{\"kind\":\"mini\",\"value\":false}");
    }
    void Export(string text){
        try{
        using(var save=new SaveFileDialog{Filter=LensLanguage.T("CSV 表格 (*.csv)|*.csv"),FileName=LensLanguage.T("Codex用量-")+DateTime.Now.ToString("yyyyMMdd-HHmmss")+".csv",DefaultExt="csv",AddExtension=true,OverwritePrompt=true}){
            if(save.ShowDialog(this)==DialogResult.OK){
                File.WriteAllText(save.FileName,text,new UTF8Encoding(true));Send("{\"kind\":\"saved\"}");
            }
        }
        }catch(Exception ex){MessageBox.Show(this,ex.Message,LensLanguage.T("CSV 保存失败"));}
    }
    void Send(string data){
        if(IsDisposed||Disposing||view.IsDisposed||view.CoreWebView2==null)return;
        view.CoreWebView2.PostWebMessageAsJson(data);
    }
    async void RefreshData(bool force){
        if(busy){again|=force;return;}
        busy=true;
        try{
            var payload=await Task.Run(()=>meter.Scan((done,total)=>{
                if(!IsDisposed&&IsHandleCreated)BeginInvoke((Action)(()=>Send("{\"kind\":\"progress\",\"done\":"+done+",\"total\":"+total+"}")));
            },force));
            if(IsDisposed)return;
            Send(payload??"{\"kind\":\"tick\"}");
        }catch(Exception ex){
            if(!IsDisposed)Send(Data.Json().Serialize(new{kind="error",message=ex.GetBaseException().Message}));
        }finally{busy=false;if(again&&!IsDisposed){again=false;RefreshData(true);}}
    }
}
}
