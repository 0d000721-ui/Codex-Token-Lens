using System;
using System.IO;

namespace TokenLensSetup {
// Compiled instead of Manager.cs. The routing test cannot activate a real app.
static class WindowsUI {
    static int activations,shows,restores;
    static bool available=true,installedBeforeLaunch=true;
    static string target,notice;
    static bool? desktop;
    static string record,lastError;
    static bool expectConflict;
    public static bool ConfirmRemoval(){return true;}
    public static void Notify(string message,bool error=false){
        if(error&&expectConflict)lastError=message;
        else Check(!error,message);
    }
    static void CheckConflict(string scenario){
        int before=activations;
        expectConflict=true;
        lastError=null;
        int result=Program.Main(new string[0]);
        expectConflict=false;
        Check(result!=0&&before==activations&&!String.IsNullOrWhiteSpace(lastError),scenario);
    }
    public static bool Activate(string appId){
        ++activations;
        installedBeforeLaunch&=File.Exists(record);
        target=appId;
        return available;
    }
    public static void Restore(string message){++restores;notice=message;}
    public static void RestoreSettings(){++restores;notice="settings";}
    public static void Show(Setup setup){
        ++shows;
        desktop=setup.DesktopActivated;
        if(shows!=1)return;
        Program.Main(new string[0]);
        Check(activations==2&&restores==0,"repeat launch");
        Program.Main(new[]{"--manage"});
        Check(activations==2&&restores==1&&notice==null,"restore manager");
        Program.Main(new[]{"--settings"});
        Check(activations==2&&restores==2&&notice=="settings","open card settings");
        string home=Environment.GetEnvironmentVariable("CODEX_HOME");
        Environment.SetEnvironmentVariable("CODEX_HOME",Path.Combine(home,"other"));
        try{CheckConflict("other uninstalled profile");}
        finally{Environment.SetEnvironmentVariable("CODEX_HOME",home);}
        foreach(string path in new[]{record,Path.Combine(setup.Folder,"usage.cjs")}){
            File.Move(path,path+".hold");
            try{CheckConflict("missing "+Path.GetFileName(path));}
            finally{File.Move(path+".hold",path);}
        }
        available=false;
        Program.Main(new string[0]);
        Check(activations==3&&restores==3&&!String.IsNullOrEmpty(notice),"repeat failure");
        Check(setup.Card.ShowTiming,"timing details enabled by default");
        string lang=Path.Combine(setup.Folder,"language.txt");
        Check(File.ReadAllText(lang)=="auto","automatic language on first install");
        Check(LensLanguage.Resolve("zh-Hant-HK")=="zh-TW"&&LensLanguage.Resolve("zh-CN")=="zh-CN"&&
              LensLanguage.Resolve("ko-KR")=="ko"&&LensLanguage.Resolve("ja_JP")=="ja"&&
              LensLanguage.Resolve("de-DE")=="en","locale matching and fallback");
        foreach(string code in new[]{"zh-TW","en","ja","ko","zh-CN"}){
            LensLanguage.Save(code);
            Check(LensLanguage.Locale==code&&File.ReadAllText(lang)==code,"language persistence "+code);
        }
        bool invalidLanguage=false;
        try{LensLanguage.Save("../../x");}catch(InvalidDataException){invalidLanguage=true;}
        Check(invalidLanguage&&File.ReadAllText(lang)=="zh-CN","invalid language rejected");
        File.Delete(lang);
        setup.Update(false,null);
        Check(LensLanguage.Choice=="zh-CN"&&File.ReadAllText(lang)=="zh-CN","existing install keeps Chinese");
        LensLanguage.Save("ko");
        var options=new CardOptions{Scope="turn",Compact=true,ShowTime=false,ShowTiming=false,Accent="green",Blur=7,Radius=23};
        setup.SaveCard(options,63);
        var next=new Setup();
        next.Update(false,null);
        Check(File.ReadAllText(lang)=="ko"&&LensLanguage.T("进入 ChatGPT")!="进入 ChatGPT","reinstall preserves language");
        Check(next.Card.Scope=="turn"&&next.Card.Compact&&!next.Card.ShowTime&&!next.Card.ShowTiming&&next.Card.Accent=="green"&&next.Card.Blur==7&&next.Card.Radius==23&&next.Percent==63,"card settings persisted without DreamSkin");
        bool invalid=false;
        try{next.SaveCard(new CardOptions{Blur=-1},80);}catch(InvalidDataException){invalid=true;}
        Check(invalid&&next.Percent==63,"invalid settings rejected");
        setup.Update(true,null);
        Check(!File.Exists(lang),"language removed on uninstall");
        CheckConflict("manager still open after uninstall");
        Console.WriteLine("PASS repeat launch rejected for uninstalled profile, missing record/component and completed uninstall");
    }
    static void Check(bool pass,string message){
        if(!pass){Console.Error.WriteLine("FAIL "+message);Environment.Exit(1);}
    }
    [STAThread]static void Main(){
        string root=AppDomain.CurrentDomain.BaseDirectory;
        Check(Environment.GetEnvironmentVariable("CODEX_HOME")==Path.Combine(root,"profile")&&
              Environment.GetEnvironmentVariable("TOKENLENS_TEST_DREAMSKIN")==Path.Combine(root,"skin"),"isolated fixture");
        record=Path.Combine(root,"profile","tools","codex-token-widget","install-state.json");
        Check(!File.Exists(record),"fresh installation");
        Program.Main(new string[0]);
        Check(installedBeforeLaunch&&target=="OpenAI.Codex_2p2nqsd0c76g0!App"&&desktop==true&&shows==1,"default destination");
        Program.Main(new string[0]);
        Check(desktop==false&&shows==2&&activations==4,"failed activation keeps management");
        Program.Main(new[]{"--manage"});
        string localScript=Path.Combine(Path.GetDirectoryName(record),"usage.cjs");
        File.AppendAllText(localScript,"// user customization");
        Program.Main(new[]{"--settings"});
        Check(File.ReadAllText(localScript).EndsWith("// user customization"),"opening settings must not reinstall");
        Program.Main(new[]{"--install"});
        Program.Main(new[]{"--transparency","65"});
        Program.Main(new[]{"--uninstall"});
        Check(!File.Exists(record),"explicit uninstall");
        Program.Main(new[]{"--quiet"});
        Check(File.Exists(record),"quiet install");
        File.WriteAllText(record,File.ReadAllText(record).Replace("\"Scope\":\"thread\"","\"Scope\":\"invalid\""));
        Program.Main(new[]{"--quiet","--uninstall"});
        Check(!File.Exists(record)&&activations==4&&shows==6&&desktop==null,"explicit actions");
        Console.WriteLine("PASS native destination, repeat launch, unavailable client, management and explicit actions");
    }
}
}
