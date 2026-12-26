using System;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Web.WebView2.WinForms;
using Microsoft.Web.WebView2.Core;

namespace TokenLensSetup {
static class WindowsUI {
    public static string Title{get{return LensLanguage.T("Codex 用量 · 安装与管理");}}
    public static bool ConfirmRemoval(){
        return MessageBox.Show(LensLanguage.T("移除对话用量卡和配套看板？历史对话和快照将保留。"),LensLanguage.T("Codex 用量"),MessageBoxButtons.YesNo,MessageBoxIcon.Question)==DialogResult.Yes;
    }
    public static void Notify(string message,bool error=false){
        if(error)MessageBox.Show(message,LensLanguage.T("Codex 用量 · 操作未完成"),MessageBoxButtons.OK,MessageBoxIcon.Error);
        else MessageBox.Show(message,LensLanguage.T("Codex 用量"));
    }
    [ComImport,Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C")]
    class ActivationManager {}
    [ComImport,Guid("2E941141-7F97-4756-BA1D-9DECDE894A3D"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IApplicationActivationManager {
        void ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string appId,
            [MarshalAs(UnmanagedType.LPWStr)] string arguments,uint options,out uint processId);
    }
    [DllImport("ole32.dll")]static extern int CoAllowSetForegroundWindow([MarshalAs(UnmanagedType.IUnknown)] object manager,IntPtr reserved);
    [DllImport("user32.dll")]public static extern bool ShowWindow(IntPtr hwnd,int command);
    [DllImport("user32.dll")]static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern int RegisterWindowMessage(string name);
    [DllImport("user32.dll")]static extern bool PostMessage(IntPtr hwnd,int msg,IntPtr w,IntPtr l);
    public static readonly int SettingsMessage=RegisterWindowMessage("CodexTokenLens.OpenCardSettings.v1");
    public static readonly int ManageMessage=RegisterWindowMessage("CodexTokenLens.ShowManager.v1");
    public static bool Activate(string appId){
        try{
            var manager=(IApplicationActivationManager)new ActivationManager();
            CoAllowSetForegroundWindow(manager,IntPtr.Zero);
            uint pid;
            manager.ActivateApplication(appId,null,0,out pid);
            return true;
        }catch(Exception){return false;}
    }
    public static void RestoreSettings(){Restore(SettingsMessage,null);}
    public static void Restore(string notice){Restore(ManageMessage,notice);}
    static void Restore(int message,string notice){
        IntPtr hwnd=LensLanguage.FindManager();
        if(hwnd==IntPtr.Zero)
            throw new InvalidOperationException(LensLanguage.T("当前配置的管理窗口未就绪。如果另一配置正在运行，请先在托盘菜单中选择「退出托盘」。"));
        if(message==0||!PostMessage(hwnd,message,IntPtr.Zero,IntPtr.Zero))
            throw new InvalidOperationException(LensLanguage.T("管理窗口尚未就绪，请稍后重试。"));
        ShowWindow(hwnd,9);
        SetForegroundWindow(hwnd);
        if(notice!=null)Notify(notice);
    }
    public static readonly string Runtime=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CodexTokenLens","setup");
    public static void Show(Setup setup){
        try{
            AppDomain.CurrentDomain.AssemblyResolve+=delegate(object s,ResolveEventArgs a){
                string name=new AssemblyName(a.Name).Name;
                if(name=="Microsoft.Web.WebView2.Core"||name=="Microsoft.Web.WebView2.WinForms")
                    return Assembly.Load(Setup.Resource(name+".dll"));
                return null;
            };
            var dll=Setup.Resource("WebView2Loader.dll");
            string version;
            using(var sha=SHA256.Create())version=BitConverter.ToString(sha.ComputeHash(dll),0,8).Replace("-","");
            string dir=Path.Combine(Runtime,version);
            string f=Path.Combine(dir,"WebView2Loader.dll");
            Changes.CheckPath(f);
            Directory.CreateDirectory(dir);
            if(!File.Exists(f)||!System.Linq.Enumerable.SequenceEqual(dll,File.ReadAllBytes(f)))File.WriteAllBytes(f,dll);
            Run(setup,dir);
        }catch(Exception e){Fallback(e);}
    }
    public static void Fallback(Exception e){
        MessageBox.Show(LensLanguage.T("用量卡已安装。管理窗口无法加载，请检查 Edge WebView2 运行时。\n\n")+e.GetBaseException().Message,LensLanguage.T("Codex 用量"),MessageBoxButtons.OK,MessageBoxIcon.Information);
    }
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static void Run(Setup setup,string dir){
        CoreWebView2Environment.SetLoaderDllFolderPath(dir);
        using(var form=new Manager(setup))Application.Run(form);
    }
}
sealed class Manager:Form {
    [DllImport("user32.dll")] static extern bool ReleaseCapture();
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hwnd,int msg,IntPtr w,IntPtr l);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd,int attr,ref int value,int size);
    readonly WebView2 browser=new WebView2();
    readonly Setup setup;
    readonly JavaScriptSerializer json=new JavaScriptSerializer{MaxJsonLength=24000000};
    sealed class CardRequest {
        public CardOptions card{get;set;}
        public int? percent{get;set;}
    }
    readonly NotifyIcon tray=new NotifyIcon();
    readonly ContextMenuStrip menu=new ContextMenuStrip();
    bool busy,removed,exiting,started,ready,settingsPending;
    public Manager(Setup app){
        setup=app;
        LensLanguage.RegisterManager(this);
        settingsPending=app.OpenSettings;
        Text=WindowsUI.Title;
        Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        FormBorderStyle=FormBorderStyle.None;
        StartPosition=FormStartPosition.CenterScreen;
        BackColor=Color.FromArgb(236,246,255);
        Opacity=0;
        using(var g=CreateGraphics()){
            var work=Screen.FromPoint(Cursor.Position).WorkingArea;
            float scale=g.DpiX/96f;
            ClientSize=new Size(Math.Min((int)(676*scale),work.Width-12),Math.Min((int)(602*scale),work.Height-12));
        }
        Controls.Add(browser);browser.Dock=DockStyle.Fill;
        menu.Items.Add(LensLanguage.T("卡片设置"),null,(s,e)=>Present(true)).Tag="卡片设置";
        menu.Items.Add(LensLanguage.T("显示管理窗口"),null,(s,e)=>Present(false)).Tag="显示管理窗口";
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(LensLanguage.T("打开用量看板"),null,(s,e)=>HandleAction("open",true)).Tag="打开用量看板";
        menu.Items.Add(LensLanguage.T("进入 ChatGPT"),null,(s,e)=>HandleAction("desktop",true)).Tag="进入 ChatGPT";
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(LensLanguage.T("退出托盘"),null,(s,e)=>{if(!busy){exiting=true;Close();}}).Tag="退出托盘";
        tray.Text=LensLanguage.T("Codex 用量");
        LensLanguage.Watch(this,ApplyLanguage);
        tray.Icon=Icon;
        tray.ContextMenuStrip=menu;
        tray.DoubleClick+=(s,e)=>Present(false);
        FormClosing+=delegate(object sender,FormClosingEventArgs e){
            if(e.CloseReason!=CloseReason.UserClosing||exiting||removed)return;
            e.Cancel=true;
            if(!busy)Hide();
        };
        Shown+=delegate{
            tray.Visible=true;
            if(setup.DesktopActivated==true&&!started&&!settingsPending){
                WindowsUI.ShowWindow(Handle,7); // SW_SHOWMINNOACTIVE
                Resize+=Start;
            }else Start(this,EventArgs.Empty);
        };
    }
    protected override void Dispose(bool disposing){
        if(disposing&&!IsDisposed){
            tray.Visible=false;
            tray.Dispose();
            menu.Dispose();
        }
        base.Dispose(disposing);
    }
    protected override void WndProc(ref Message m){
        if(m.Msg!=0&&(m.Msg==WindowsUI.SettingsMessage||m.Msg==WindowsUI.ManageMessage)){
            Present(m.Msg==WindowsUI.SettingsMessage);
            return;
        }
        base.WndProc(ref m);
    }
    void Present(bool settings){
        if(exiting)return;
        settingsPending|=settings;
        if(!Visible)Show();
        if(WindowState==FormWindowState.Minimized)WindowState=FormWindowState.Normal;
        Start(this,EventArgs.Empty);
        Activate();
        SendSettings();
    }
    void SendSettings(){
        if(!settingsPending||!ready||busy||removed||IsDisposed)return;
        Send(new {kind="settings"});
        settingsPending=false;
    }
    protected override bool ShowWithoutActivation{get{return setup!=null&&setup.DesktopActivated==true;}}
    async void Start(object sender,EventArgs args){
        if(started||WindowState==FormWindowState.Minimized)return;
        started=true;
        Resize-=Start;
        try{
            int round=2;
            try{DwmSetWindowAttribute(Handle,33,ref round,4);}catch(DllNotFoundException){}
            var env=await CoreWebView2Environment.CreateAsync(null,Path.Combine(WindowsUI.Runtime,"view"),new CoreWebView2EnvironmentOptions("--disable-background-networking"));
            if(IsDisposed)return;
            await browser.EnsureCoreWebView2Async(env);
            if(IsDisposed)return;
            var web=browser.CoreWebView2;
            web.Settings.AreDevToolsEnabled=false;
            web.Settings.AreDefaultContextMenusEnabled=false;
            web.Settings.AreBrowserAcceleratorKeysEnabled=false;
            web.Settings.IsStatusBarEnabled=web.Settings.IsZoomControlEnabled=false;
            web.Settings.IsGeneralAutofillEnabled=web.Settings.IsPasswordAutosaveEnabled=false;
            web.Settings.IsPinchZoomEnabled=false;
            web.NewWindowRequested+=(s,e)=>e.Handled=true;
            web.PermissionRequested+=(s,e)=>e.State=CoreWebView2PermissionState.Deny;
            web.NavigationStarting+=(s,e)=>{
                if(!e.Uri.StartsWith("data:text/html",StringComparison.OrdinalIgnoreCase)&&e.Uri!="about:blank")e.Cancel=true;
            };
            web.WebMessageReceived+=(s,e)=>{
                var value=e.TryGetWebMessageAsString();
                BeginInvoke((Action)(()=>HandleAction(value)));
            };
            web.NavigateToString(Encoding.UTF8.GetString(Setup.Resource("manage.html")));
            await Task.Delay(6500);
            if(!IsDisposed&&Opacity==0){
                if(!ready)throw new Exception(LensLanguage.T("页面加载超时"));
                Opacity=1; // A hidden WebView may suspend requestAnimationFrame.
            }
        }catch(Exception e){if(!IsDisposed){exiting=true;WindowsUI.Fallback(e);Close();}}
    }
    void Send(object payload){
        if(!IsDisposed)browser.CoreWebView2.PostWebMessageAsJson(json.Serialize(payload));
    }
    void ApplyLanguage(){
        if(removed||exiting||IsDisposed)return;
        Text=WindowsUI.Title;
        tray.Text=LensLanguage.T("Codex 用量");
        foreach(ToolStripItem item in menu.Items)
            if(item.Tag is string)item.Text=LensLanguage.T((string)item.Tag);
        if(ready)Send(new {kind="language",language=LensLanguage.Choice,locale=LensLanguage.Locale,
            notice=setup.Notice,desktopError=setup.DesktopActivated==false?Setup.DesktopFailure:null});
    }
    async void HandleAction(string action,bool fromTray=false){
        if(IsDisposed||exiting)return;
        if(busy){
            if(action.StartsWith("save/",StringComparison.Ordinal)||action.StartsWith("card/",StringComparison.Ordinal)||action=="uninstall")
                Send(new {kind="error",message=LensLanguage.T("上一次操作尚未完成，请稍后重试。"),glass=setup.Glass});
            return;
        }
        try{
            if(action=="drag"){ReleaseCapture();SendMessage(Handle,0xA1,new IntPtr(2),IntPtr.Zero);return;}
            if(action=="min"){WindowState=FormWindowState.Minimized;return;}
            if(action=="close"){Close();return;}
            if(removed)return;
            if(action=="ready"){
                string panelColor,scheme;
                var photo=setup.Preview(out panelColor,out scheme);
                ready=true;
                ApplyLanguage();
                Send(new {kind="state",card=setup.Card,percent=setup.Percent,glass=setup.Glass,path=setup.Folder,art=photo,panelColor,scheme,notice=setup.Notice,
                    desktopError=setup.DesktopActivated==false?Setup.DesktopFailure:null});
                return;
            }
            if(action.StartsWith("language/",StringComparison.Ordinal)){
                try{LensLanguage.Save(action.Substring(9));}
                catch(Exception){throw new IOException(LensLanguage.T("语言设置未保存，请重试。"));}
                finally{ApplyLanguage();}
                return;
            }
            if(action=="painted"){
                Opacity=1;
                return;
            }
            if(action=="open"){setup.OpenDashboard();return;}
            if(action=="desktop"){
                bool ok=setup.EnterDesktop();
                if(ready)Send(new {kind="desktop",desktopError=ok?null:Setup.DesktopFailure});
                if(!ok&&fromTray)WindowsUI.Notify(Setup.DesktopFailure,true);
                if(ok&&Visible)WindowsUI.ShowWindow(Handle,7);
                return;
            }
            if(action=="uninstall"){
                busy=true;
                string result=await Task.Run(()=>setup.Update(true,null));
                removed=true;
                Send(new {kind="removed",message=result});return;
            }
            int n;
            if(action.StartsWith("card/",StringComparison.Ordinal)){
                var request=json.Deserialize<CardRequest>(action.Substring(5));
                if(request==null||request.card==null||!request.percent.HasValue||request.percent<0||request.percent>95)
                    throw new ArgumentException(LensLanguage.T("卡片设置无效，请检查透明度和显示选项。"));
                busy=true;
                await Task.Run(()=>setup.SaveCard(request.card,request.percent.Value));
            }else if(action.StartsWith("save/",StringComparison.Ordinal)){
                if(!Int32.TryParse(action.Substring(5),System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out n)||n>95)
                    throw new ArgumentException(LensLanguage.T("透明度范围为 0 至 95。"));
                busy=true;
                await Task.Run(()=>setup.SaveAppearance(n));
            }else return;
            Send(new {kind="saved",card=setup.Card,percent=setup.Percent,glass=setup.Glass,notice=setup.Notice});
        }catch(Exception e){
            if(fromTray)WindowsUI.Notify(e.Message,true);
            else Send(new {kind="error",message=e.Message,glass=setup.Glass});
        }finally{busy=false;SendSettings();}
    }
}
}
