using System;
using System.IO;
using System.Text;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Globalization;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Web.Script.Serialization;
using System.Text.RegularExpressions;
using Obj = System.Collections.Generic.Dictionary<string,object>;

namespace TokenLens {
static class Data {
    public static JavaScriptSerializer Json() { return new JavaScriptSerializer { MaxJsonLength=128*1024*1024, RecursionLimit=100 }; }
    public static object Get(this Obj d, string k) { object a; return d!=null && d.TryGetValue(k,out a)?a:null; }
    public static string S(this Obj d,string k) { return d.Get(k) as string ?? ""; }
    public static Obj D(this Obj d,string k) { return d.Get(k) as Obj; }
    public static long N(this Obj d,string k) { var x=d.Get(k); return x is long || x is int || x is decimal ? Convert.ToInt64(x) : 0L; }
    public static string Short(string s,int n) { return s.Length<=n?s:s.Substring(0,n)+"…"; }
    public static string Hash(string s) {
        using(var sha=SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(s)),0,16).Replace("-","");
    }
    public static long Time(string s) {
        DateTimeOffset dto; return DateTimeOffset.TryParse(s,CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out dto)?dto.ToUnixTimeMilliseconds():0;
    }
}
// Read complete lines up to the size observed at the start of a scan.
// Large tool results (including images) never need to become strings.
static class Rollout {
    [StructLayout(LayoutKind.Sequential)]
    struct Buf { public IntPtr data; public UIntPtr size, pos; }
    const string Lib="libzstd.dll";
    [DllImport(Lib,CallingConvention=CallingConvention.Cdecl)] static extern IntPtr ZSTD_createDStream();
    [DllImport(Lib,CallingConvention=CallingConvention.Cdecl)] static extern UIntPtr ZSTD_freeDStream(IntPtr ctx);
    [DllImport(Lib,CallingConvention=CallingConvention.Cdecl)] static extern UIntPtr ZSTD_initDStream(IntPtr ctx);
    [DllImport(Lib,CallingConvention=CallingConvention.Cdecl)] static extern UIntPtr ZSTD_decompressStream(IntPtr ctx, ref Buf output,ref Buf input);
    [DllImport(Lib,CallingConvention=CallingConvention.Cdecl)] static extern uint ZSTD_isError(UIntPtr status);
    [DllImport("msvcrt.dll",CallingConvention=CallingConvention.Cdecl)] static extern unsafe byte* memchr(byte* p,int ch,UIntPtr n);
    static void Check(UIntPtr x) { if(ZSTD_isError(x)!=0)throw new InvalidDataException("zstd"); }
    public static unsafe long Read(FileStream f,bool compressed,long start,long size,Action<string> onLine) {
        const int prefix=1024;
        var line=new MemoryStream(4096); bool skip=false,tool=false;
        bool quoted=false,escaped=false; int depth=0;
        long done=start, pos=start;
        Action<byte[],int> feed=(chunk,count)=>{
            fixed(byte* src=chunk) {
                int off=0;
                while(off<count) {
                    byte* end=memchr(src+off,10,(UIntPtr)(count-off));
                    int n=end==null?count-off:(int)(end-src)-off;
                    if(!skip&&!tool) {
                        int take=Math.Min(n,Math.Max(0,prefix-(int)line.Length));
                        line.Write(chunk,off,take);
                        if(line.Length==prefix && take>0){
                            string head=Encoding.UTF8.GetString(line.GetBuffer(),0,prefix);
                            tool=Tool(head);
                            if(!tool&&(!Relevant(head)||NonMessage(head)))skip=true;
                        }
                        if(!tool&&line.Length+n-take>4194304)skip=true;
                        if(!skip&&!tool&&n>take)line.Write(chunk,off+take,n-take);
                    }
                    if(end==null&&!skip&&(tool||line.Length<prefix)){
                        // A tool line keeps only its prefix. Track the closing object across chunks.
                        for(int j=off;j<off+n;j++){
                            byte c=chunk[j];
                            if(escaped)escaped=false;
                            else if(quoted&&c=='\\')escaped=true;
                            else if(c=='"')quoted=!quoted;
                            else if(!quoted&&c=='{')depth++;
                            else if(!quoted&&c=='}')depth--;
                        }
                    }
                    off+=n; pos+=n;
                    if(end!=null) {
                        if(!skip&&line.Length!=0){
                            var data=line.GetBuffer(); int length=(int)line.Length;
                            string head=Encoding.UTF8.GetString(data,0,Math.Min(prefix,length));
                            if(tool||Tool(head)||Relevant(head))onLine(length<=prefix?head:Encoding.UTF8.GetString(data,0,length));
                        }
                        done=++pos; ++off; line.SetLength(0); skip=tool=quoted=escaped=false; depth=0;
                    }
                }
            }
        };
        f.Position=start;
        var input=new byte[262144]; var output=compressed?new byte[262144]:null;
        IntPtr ctx=IntPtr.Zero; UIntPtr status=UIntPtr.Zero;
        try{
            if(compressed){ctx=ZSTD_createDStream(); if(ctx==IntPtr.Zero)throw new IOException(); Check(ZSTD_initDStream(ctx));}
            while(f.Position<size) {
                int read=f.Read(input,0,(int)Math.Min(input.Length,size-f.Position));
                if(read==0)throw new EndOfStreamException();
                if(!compressed){feed(input,read); continue;}
                fixed(byte* a=input,b=output) {
                    Buf ib=new Buf{data=(IntPtr)a,size=(UIntPtr)read};
                    while(ib.pos.ToUInt64()<(ulong)read){
                        var ob=new Buf{data=(IntPtr)b,size=(UIntPtr)output.Length};
                        status=ZSTD_decompressStream(ctx,ref ob,ref ib); Check(status);
                        if(ob.pos!=UIntPtr.Zero)feed(output,(int)ob.pos.ToUInt32());
                    }
                }
            }
            if(compressed&&status!=UIntPtr.Zero)throw new InvalidDataException("incomplete frame");
            if(!skip&&line.Length!=0){
                string tail=Encoding.UTF8.GetString(line.GetBuffer(),0,(int)line.Length);
                if(tool&&!quoted&&depth==0){onLine(tail);done=pos;}
                else if(!tool&&(Tool(tail)||Relevant(tail))&&tail.TrimEnd().EndsWith("}",StringComparison.Ordinal)){
                    try{Data.Json().DeserializeObject(tail);onLine(tail);done=pos;}catch(ArgumentException){}
                }
            }
        }finally{if(ctx!=IntPtr.Zero)ZSTD_freeDStream(ctx);}
        return compressed?size:done;
    }
    static bool NonMessage(string head){
        if(!head.Contains("\"item_completed\""))return false;
        var kind=Regex.Match(head,@"""item""\s*:\s*\{\s*""type""\s*:\s*""([^""]+)""");
        return kind.Success&&kind.Groups[1].Value!="AgentMessage";
    }
    public static bool Tool(string s) {
        return s.Contains("\"response_item\"") && (s.Contains("\"function_call_output\"") || s.Contains("\"custom_tool_call_output\"") ||
            s.Contains("\"local_shell_call_output\"") || s.Contains("\"tool_search_output\""));
    }
    static bool Relevant(string s) {
        return s.Contains("\"token_usage_record\"") || s.Contains("\"token_count\"") || s.Contains("\"turn_context\"") || s.Contains("\"session_meta\"") ||
            s.Contains("\"task_started\"") || s.Contains("\"task_complete\"") || s.Contains("\"turn_aborted\"") ||
            s.Contains("\"task_aborted\"") || s.Contains("\"item_completed\"");
    }
}
class Usage {
    public long Input,Hit,Output,Reason,Total,Write;
    // A missing counter cannot be subtracted from a later snapshot.
    static long Field(Obj u,string name){
        var n=u.Get(name);
        return n is long||n is int?u.N(name):-1;
    }
    public static Usage Parse(Obj u,bool counter=false){
        if(u==null)return null;
        var x=new Usage{Input=Field(u,"input_tokens"),Hit=Field(u,"cached_input_tokens"),
            Output=Field(u,"output_tokens"),Reason=Field(u,"reasoning_output_tokens"),
            Total=Field(u,"total_tokens"),Write=Field(u,"cache_write_input_tokens")};
        if(u.Get("total_tokens")==null&&x.Input>=0&&x.Output>=0)x.Total=x.Input+x.Output;
        if(x.Total<0||(!counter&&x.Total==0))return null;
        return x.Checked();
    }
    Usage Checked(){
        if(Input>Total||Output>Total||(Input>=0&&Output>=0&&Input>Total-Output))Input=Output=-1;
        if(Hit>Input)Hit=-1;
        if(Reason>Output)Reason=-1;
        return this;
    }
    static long Change(long now,long before){return before<0||now<before?-1:now-before;}
    public Usage Delta(Usage previous){
        if(previous==null||previous.Total==0||Total<previous.Total)return this;
        if(Total==previous.Total)return null;
        return new Usage{Input=Change(Input,previous.Input),Hit=Change(Hit,previous.Hit),
            Output=Change(Output,previous.Output),Reason=Change(Reason,previous.Reason),
            Total=Total-previous.Total,Write=Change(Write,previous.Write)}.Checked();
    }
    static long Sum(long a,long b){return a<0||b<0?-1:a+b;}
    public Usage Plus(Usage x){
        return new Usage{Input=Sum(Input,x.Input),Hit=Sum(Hit,x.Hit),Output=Sum(Output,x.Output),
            Reason=Sum(Reason,x.Reason),Total=Total+x.Total,Write=Sum(Write,x.Write)};
    }
    public bool Matches(Usage x){
        return Total==x.Total&&(Input<0||x.Input<0||Input==x.Input)&&(Output<0||x.Output<0||Output==x.Output);
    }
    public static void Save(BinaryWriter w,Usage x){
        w.Write(x!=null);if(x==null)return;
        w.Write(x.Input);w.Write(x.Hit);w.Write(x.Output);w.Write(x.Reason);w.Write(x.Total);w.Write(x.Write);
    }
    public static Usage Load(BinaryReader r){
        return !r.ReadBoolean()?null:new Usage{Input=r.ReadInt64(),Hit=r.ReadInt64(),Output=r.ReadInt64(),Reason=r.ReadInt64(),Total=r.ReadInt64(),Write=r.ReadInt64()};
    }
}
// Keep one ordered stream per file. Snapshot differences and turn ownership depend on other files.
class Stamp {
    public string Kind,TurnId="",Key="",Model="";
    public long At,Started,Ended,Tokens,Duration,First=-1;
    public Usage Cost,Counter;
    public Stamp Copy(){return (Stamp)MemberwiseClone();}
    public object[] Row(long? ms){
        return new object[]{At,Model==""?"未标注":Model,Math.Max(0,Cost.Input),Math.Max(0,Cost.Hit),Math.Max(0,Cost.Output),
            Math.Max(0,Cost.Reason),Cost.Total,Math.Max(0,Cost.Write),TurnId==""?null:TurnId,ms,Model==""};
    }
    public void Save(BinaryWriter w){
        w.Write(Kind);w.Write(TurnId);w.Write(Key);w.Write(At);w.Write(Started);w.Write(Ended);w.Write(Tokens);w.Write(Duration);w.Write(First);
        w.Write(Model);Usage.Save(w,Cost);Usage.Save(w,Counter);
    }
    public static Stamp Load(BinaryReader r){
        return new Stamp{Kind=r.ReadString(),TurnId=r.ReadString(),Key=r.ReadString(),At=r.ReadInt64(),Started=r.ReadInt64(),
            Ended=r.ReadInt64(),Tokens=r.ReadInt64(),Duration=r.ReadInt64(),First=r.ReadInt64(),Model=r.ReadString(),
            Cost=Usage.Load(r),Counter=Usage.Load(r)};
    }
}
class Turn {
    public long Start,Last,From;
    public Stamp Finish;
    long firstMessage,partialStart,textTokens,textMs;
    HashSet<string> messages=new HashSet<string>();
    public void Message(Stamp s){
        if(s.Started<Start||s.Started>s.At||messages.Contains(s.Key))return;
        if(s.Ended<=s.Started||s.Ended>s.At||s.Tokens<=0){
            if(partialStart==0)partialStart=s.Started;
            return;
        }
        if(firstMessage==0)firstMessage=s.Started;
        messages.Add(s.Key);
        Last=Math.Max(Last,s.Ended);
        textTokens+=s.Tokens;textMs+=s.Ended-s.Started;
    }
    public long? Call(Stamp s,bool active){
        if(Finish!=null)return null;
        Last=Math.Max(Last,s.At);
        if(!active||s.Kind!="token_usage_record")return null;
        long gap=s.At-From;From=s.At;
        return s.Cost.Output>0&&gap>0&&gap<=300000?(long?)gap:null;
    }
    public object[] Row(string id){
        long end=Finish==null?0:Finish.At;
        long duration=Finish==null?0:Finish.Duration;
        if(duration<=0&&Start>0)duration=(Finish==null?Last:end)-Start;
        long first=Finish==null?-1:Finish.First;
        long message=firstMessage!=0?firstMessage:partialStart;
        bool estimated=Finish==null&&Start>0&&message>=Start;
        if(estimated)first=message-Start;
        return new object[]{id,Start>0?(long?)Start:null,end>0?(long?)end:null,duration>0?(long?)duration:null,
            first>=0?(long?)first:null,estimated,Finish==null?"open":Finish.Kind=="task_complete"?"complete":"aborted",
            textTokens>0?(long?)textTokens:null,textMs>0?(long?)textMs:null};
    }
}
class LogPart {
    const int IndexVersion=8;
    public string Id="",Parent="",Folder="",Agent="",Quota="";
    public long Size,Modified,Offset,QuotaAt,Start;
    public int Malformed;
    public bool Meta,Fork;
    public List<Stamp> Stamps=new List<Stamp>();
    string forkedFrom="";
    JavaScriptSerializer parser=Data.Json();
    static string Canonical(string key){
        Guid id;
        return key.Length==36&&Guid.TryParseExact(key,"D",out id)?id.ToString("D"):key;
    }
    public LogPart Copy(){
        var b=(LogPart)MemberwiseClone(); b.Stamps=new List<Stamp>(Stamps); return b;
    }
    public void Parse(string line){
        try{
            if(Rollout.Tool(line)){
                var time=Regex.Match(line,@"""timestamp""\s*:\s*""([^""]+)""");
                var thread=Regex.Match(line,@"""thread_id""\s*:\s*""([^""]+)""");
                var toolTurn=Regex.Match(line,@"""turn_id""\s*:\s*""([^""]+)""");
                if(thread.Success&&!String.Equals(thread.Groups[1].Value,Id,StringComparison.OrdinalIgnoreCase))return;
                long returned=Data.Time(time.Groups[1].Value);
                if(returned>0)Stamps.Add(new Stamp{Kind="tool",At=returned,TurnId=Canonical(toolTurn.Groups[1].Value)});
                return;
            }
            Obj row=parser.DeserializeObject(line) as Obj,p=row.D("payload"); string type=row.S("type");
            if(p==null)return;
            long at=Data.Time(row.S("timestamp"));
            if(type=="session_meta"){
                if(Meta)return;
                Meta=true;Start=Data.Time(p.S("timestamp"));
                if(Start<=0)Start=at;
                if(p.S("id")!="")Id=Canonical(p.S("id"));
                Parent=Canonical(p.S("parent_thread_id"));forkedFrom=Canonical(p.S("forked_from_id"));
                Fork=forkedFrom!=""||Parent!="";
                if(Parent==""&&p.D("source").Get("subagent")!=null)Parent=forkedFrom;
                Agent=Data.Short(p.S("agent_nickname"),40);
                Folder=Data.Short(p.S("cwd").TrimEnd('\\','/').Split('\\','/').Last(),80);
                return;
            }
            if(at<=0)return;
            bool inherited=Fork&&at<Start;
            string source=Canonical(p.S("thread_id"));
            if(source!=""&&Id!=""&&!String.Equals(source,Id,StringComparison.OrdinalIgnoreCase)&&
                !(inherited&&(source==Parent||source==forkedFrom)))return;
            var s=new Stamp{At=at,TurnId=Canonical(p.S("turn_id")),Kind=type=="event_msg"?p.S("type"):type};
            if(type=="turn_context"||type=="token_usage_record"){
                if(!String.IsNullOrWhiteSpace(p.S("model")))s.Model=Data.Short(p.S("model"),96);
                if(type=="token_usage_record"){
                    s.Cost=Usage.Parse(p.D("usage"));
                    s.Counter=Usage.Parse(p.D("thread_token_usage"),true);
                    if(s.Cost==null&&s.Counter==null)return;
                    if(p.S("response_id")!="")s.Key=Data.Hash(Canonical(p.S("response_id")));
                }
                Stamps.Add(s);return;
            }
            if(type!="event_msg")return;
            if(s.Kind!="token_count"){
                if(s.Kind=="item_completed"){
                    var item=p.D("item");if(item.S("type")!="AgentMessage"||String.IsNullOrWhiteSpace(item.S("id"))||s.TurnId=="")return;
                    s.Started=p.N("started_at_ms");s.Ended=p.N("completed_at_ms");s.Tokens=p.N("content_token_count");
                    s.Key=Data.Hash(Canonical(item.S("id")));
                }else if(s.Kind=="task_complete"||s.Kind=="task_aborted"||s.Kind=="turn_aborted"){
                    s.Duration=p.N("duration_ms");
                    if(p.Get("time_to_first_token_ms") is int||p.Get("time_to_first_token_ms") is long)s.First=p.N("time_to_first_token_ms");
                }else if(s.Kind!="task_started")return;
                Stamps.Add(s);return;
            }
            Obj rate=p.D("rate_limits");
            if(!inherited&&rate!=null&&at>QuotaAt && (rate.S("limit_id")==""||rate.S("limit_id")=="codex")){
                var windows=new List<object>();
                foreach(var a in new[]{rate.D("primary"),rate.D("secondary")}){
                    if(a!=null&&a.Get("used_percent")!=null&&a.N("window_minutes")>0)
                        windows.Add(new object[]{a.N("window_minutes"),a.Get("used_percent"),a.N("resets_at")});
                }
                if(windows.Count>0){QuotaAt=at; Quota=parser.Serialize(windows);}
            }
            Obj info=p.D("info"); if(info==null)return;
            s.Counter=Usage.Parse(info.D("total_token_usage"),true);
            s.Cost=Usage.Parse(info.D("last_token_usage"));
            string key=p.S("response_id")!=""?p.S("response_id"):info.S("response_id");
            if(key!="")s.Key=Data.Hash(Canonical(key));
            if(s.Cost!=null||s.Counter!=null)Stamps.Add(s);
        }catch(Exception){Malformed++;}
    }
    // Immutable compressed logs have a small local index. No conversation text is stored.
    public void Save(string path){
        string tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            using(var w=new BinaryWriter(File.Create(tmp))){
                w.Write(IndexVersion);w.Write(Size);w.Write(Modified);w.Write(Id);w.Write(Parent);w.Write(Folder);w.Write(Agent);
                w.Write(QuotaAt);w.Write(Quota);w.Write(Malformed);
                w.Write(Start);w.Write(Fork);w.Write(Meta);
                w.Write(Stamps.Count);foreach(var s in Stamps)s.Save(w);
            }
            if(File.Exists(path))File.Replace(tmp,path,null);else File.Move(tmp,path);
        }catch{try{File.Delete(tmp);}catch{}}
    }
    public static LogPart Load(string path,FileInfo f){
        try{
            if(!File.Exists(path))return null;
            using(var r=new BinaryReader(File.OpenRead(path))){
                if(r.ReadInt32()!=IndexVersion || r.ReadInt64()!=f.Length ||r.ReadInt64()!=f.LastWriteTimeUtc.Ticks)return null;
                var b=new LogPart{Size=f.Length,Modified=f.LastWriteTimeUtc.Ticks,Id=r.ReadString(),Parent=r.ReadString(),Folder=r.ReadString(),Agent=r.ReadString(),QuotaAt=r.ReadInt64(),Quota=r.ReadString(),Malformed=r.ReadInt32()};
                b.Start=r.ReadInt64();b.Fork=r.ReadBoolean();b.Meta=r.ReadBoolean();
                int count=r.ReadInt32(); if(count>1000000||count<0)return null;
                for(int i=0;i<count;i++)b.Stamps.Add(Stamp.Load(r));
                if(r.BaseStream.Position!=r.BaseStream.Length)return null;
                return b;
            }
        }catch{return null;}
    }
}
class Meter {
    readonly string root,cache;
    Dictionary<string,LogPart> data=new Dictionary<string,LogPart>(StringComparer.OrdinalIgnoreCase);
    public Meter(string home,string path){
        root=home; cache=path; try{Directory.CreateDirectory(path);}catch{}
    }
    long titleStamp=-1;
    Dictionary<string,string> names=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
    bool ReadNames(){
        var f=new FileInfo(Path.Combine(root,"session_index.jsonl")); long stamp=f.Exists?f.LastWriteTimeUtc.Ticks:0;
        if(stamp==titleStamp)return false;
        var map=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);var json=Data.Json();
        if(f.Exists)try{
            using(var reader=new StreamReader(new FileStream(f.FullName,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))){
                string line;while((line=reader.ReadLine())!=null){
                    try{var kv=json.DeserializeObject(line) as Obj; string title=kv.S("thread_name").Trim();
                        if(title!="")map[kv.S("id")]=Data.Short(title,120);}catch{}
                }
            }
        }catch{return false;}
        names=map;titleStamp=stamp;return true;
    }
    public int Files,Errors,Compressed,Malformed;
    bool initial=true;
    static IEnumerable<FileInfo> Find(DirectoryInfo dir,Action error){
        if(!dir.Exists)yield break;
        FileSystemInfo[] files;try{files=dir.GetFileSystemInfos();}catch{error();yield break;}
        foreach(var f in files){
            if((f.Attributes&FileAttributes.ReparsePoint)!=0)continue;
            if(f is DirectoryInfo){foreach(var sub in Find((DirectoryInfo)f,error))yield return sub;}
            else if(f.Name.EndsWith(".jsonl",StringComparison.OrdinalIgnoreCase)||f.Name.EndsWith(".jsonl.zst",StringComparison.OrdinalIgnoreCase))yield return (FileInfo)f;
        }
    }
    // A token_count mirror can arrive minutes after the native record, even after later responses.
    // Reconcile within each reset interval before any delayed snapshot can move the baseline.
    static IEnumerable<Stamp> WithoutMirrors(List<Stamp> events,long fork){
        int i=0;
        while(i<events.Count){
            var first=events[i];
            if(first.At<fork||(first.Counter!=null&&first.Counter.Total==0)){
                yield return events[i++];continue;
            }
            int begin=i;
            var records=new List<Stamp>();
            while(i<events.Count){
                var s=events[i];
                if(s.Counter!=null&&s.Counter.Total==0)break;
                if(s.Kind=="token_usage_record"&&s.Counter!=null&&s.Cost!=null)records.Add(s);
                i++;
            }
            var totals=records.ToLookup(r=>r.Counter.Total);
            var costs=records.ToLookup(r=>r.Cost.Total);
            for(int j=begin;j<i;j++){
                var s=events[j];
                if(s.Kind=="token_count"&&s.Counter!=null){
                    bool anonymous=s.Key==""&&s.TurnId=="";
                    if(totals[s.Counter.Total].Any(r=>
                        (s.Key==""||r.Key==""||r.Key==s.Key)&&(s.TurnId==""||r.TurnId==""||r.TurnId==s.TurnId)&&
                        (anonymous||s.Cost==null||s.Cost.Matches(r.Cost))))continue;
                    if(anonymous&&s.Cost!=null&&costs[s.Cost.Total].Any(r=>r.At<=s.At&&r.Counter.Total>s.Counter.Total&&
                        r.Cost.Matches(s.Cost)&&totals.Contains(r.Counter.Total-r.Cost.Total)&&
                        costs[r.Counter.Total-s.Counter.Total].Any(missing=>missing.At<=r.At)))continue;
                }
                yield return s;
            }
        }
    }
    static List<Stamp> Timeline(IEnumerable<LogPart> thread){
        var parts=thread.OrderBy(p=>p.Stamps.Count==0?0:p.Stamps[0].At).ThenBy(p=>p.Start).ThenByDescending(p=>p.Stamps.Count);
        long fork=thread.Where(p=>p.Fork&&p.Start>0).Select(p=>p.Start).DefaultIfEmpty().Min();
        var timeline=new List<Stamp>();
        var ids=new Dictionary<string,Stamp>();
        var withoutId=new HashSet<Tuple<string,string,long,long,long,long>>();
        var pairs=new List<Stamp>();
        long at=0;
        Usage previous=null;
        bool projected=false;
        string current="",model="";
        var ordered=parts.SelectMany(p=>p.Stamps).OrderBy(s=>s.At).ToList();
        foreach(var raw in WithoutMirrors(ordered,fork)){
            if(raw.At<fork){
                if(raw.Counter!=null)previous=raw.Counter;
                continue;
            }
            if(raw.Kind=="turn_context"){
                if(raw.Model!="")model=raw.Model;
                if(raw.TurnId!="")current=raw.TurnId;
                continue;
            }
            if(raw.Kind=="task_started")current=raw.TurnId;
            if(raw.Kind!="token_count"&&raw.Kind!="token_usage_record"){
                if((raw.Kind=="task_complete"||raw.Kind=="task_aborted"||raw.Kind=="turn_aborted")&&
                    (raw.TurnId==""||current==raw.TurnId))current="";
                timeline.Add(raw);continue;
            }
            var s=raw.Copy();
            if(s.TurnId=="")s.TurnId=current;
            if(s.Model=="")s.Model=model;
            if(at!=s.At){
                at=s.At;withoutId.Clear();
                pairs.RemoveAll(p=>at-p.At>1);
            }
            bool modern=s.Kind=="token_usage_record";
            Stamp pair=null;
            if(s.Key!=""){
                if(ids.TryGetValue(s.Key,out pair)&&(!modern||pair.Kind==s.Kind))continue;
                ids[s.Key]=s;
            }
            if(s.Key==""){
                var value=s.Counter??s.Cost;
                if(!withoutId.Add(Tuple.Create(s.Kind,s.TurnId,value.Total,value.Input,value.Output,s.Counter==null?-1L:s.Counter.Total)))continue;
            }
            if(s.Counter!=null&&s.Counter.Total==0){
                pairs.Clear();withoutId.Clear();
                previous=s.Counter;projected=false;continue;
            }
            bool repeated=!projected&&s.Counter!=null&&previous!=null&&s.Counter.Total==previous.Total;
            if(s.Cost==null)s.Cost=s.Counter.Delta(previous);
            if(pair==null&&s.Cost!=null)pair=pairs.FirstOrDefault(p=>p.Kind!=s.Kind&&p.TurnId==s.TurnId&&
                (p.Counter==null||s.Counter==null||p.Counter.Total==s.Counter.Total)&&
                (p.Key!=""&&s.Key!=""?p.Key==s.Key:p.Cost.Matches(s.Cost)));
            if(s.Counter!=null){
                previous=s.Counter;projected=false;
            }else if(pair==null){
                if(previous!=null)s.Counter=previous.Plus(s.Cost);
                previous=s.Counter??s.Cost;projected=true;
            }
            if(pair!=null){
                pairs.Remove(pair);
                if(!modern)continue;
                if(s.Cost==null)s.Cost=pair.Cost;
                pair.Cost=null;
            }else{
                if(s.Cost==null||(!modern&&repeated))continue;
                pairs.Add(s);
            }
            timeline.Add(s);
        }
        return timeline;
    }
    static List<object[]> TimedRows(IEnumerable<LogPart> thread,Dictionary<string,Turn> turns){
        var rows=new List<object[]>();
        string active="";
        foreach(var s in Timeline(thread)){
            Turn t;
            if(s.Kind=="tool"){
                if((s.TurnId==""||s.TurnId==active)&&turns.TryGetValue(active,out t)){
                    t.From=Math.Max(t.From,s.At);t.Last=Math.Max(t.Last,s.At);
                }
                continue;
            }
            if(s.Kind=="token_count"||s.Kind=="token_usage_record"){
                if(s.Cost==null)continue;
                if(s.TurnId==""){rows.Add(s.Row(null));continue;}
                if(!turns.TryGetValue(s.TurnId,out t))turns[s.TurnId]=t=new Turn();
                rows.Add(s.Row(t.Call(s,active==s.TurnId)));
                continue;
            }
            string id=s.TurnId==""?active:s.TurnId;
            if(id=="")continue;
            if(s.Kind=="task_started"){
                if(!turns.TryGetValue(id,out t))turns[id]=t=new Turn();
                if(t.Start==0&&t.Finish==null){t.From=t.Start=s.At;active=id;}
                continue;
            }
            if(!turns.TryGetValue(id,out t)||t.Finish!=null)continue;
            if(s.Kind=="item_completed"){
                if(active==id)t.Message(s);
            }else{
                t.Finish=s;
                if(active==id)active="";
            }
        }
        return rows;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct BasicInfo { public long Created,Accessed,Written,Changed; public uint Attributes; }
    [StructLayout(LayoutKind.Sequential)]
    struct FileId { public long Volume,Low,High; }
    [DllImport("kernel32.dll")]
    static extern bool GetFileInformationByHandleEx(Microsoft.Win32.SafeHandles.SafeFileHandle file,int kind,out BasicInfo info,int size);
    [DllImport("kernel32.dll")]
    static extern bool GetFileInformationByHandleEx(Microsoft.Win32.SafeHandles.SafeFileHandle file,int kind,out FileId id,int size);
    class Snapshot {
        public FileId Id;
        public long Changed;
        public string Boundary,Hash,RecentHash;
    }
    Dictionary<LogPart,Snapshot> snapshots=new Dictionary<LogPart,Snapshot>();
    static string Digest(FileStream file){
        file.Position=0;
        using(var sha=SHA256.Create())return Convert.ToBase64String(sha.ComputeHash(file));
    }
    static Snapshot Inspect(FileStream file){
        var stamp=new Snapshot();
        BasicInfo basic;
        if(GetFileInformationByHandleEx(file.SafeFileHandle,0,out basic,Marshal.SizeOf(typeof(BasicInfo)))&&basic.Changed!=0&&
           GetFileInformationByHandleEx(file.SafeFileHandle,18,out stamp.Id,Marshal.SizeOf(typeof(FileId))))
            stamp.Changed=basic.Changed;
        else stamp.Hash=Digest(file);
        return stamp;
    }
    static string Boundary(FileStream file,long size){
        const int block=4096;
        var sample=new byte[(int)Math.Min(size,block*2)];
        int offset=0;
        while(offset<sample.Length){
            file.Position=offset<block?offset:size-sample.Length+offset;
            int n=file.Read(sample,offset,Math.Min(block-offset%block,sample.Length-offset));
            if(n==0)throw new EndOfStreamException();
            offset+=n;
        }
        using(var sha=SHA256.Create())return Convert.ToBase64String(sha.ComputeHash(sample));
    }
    public string Scan(Action<int,int> progress,bool force){
        int errors=0;
        var files=new[]{"sessions","archived_sessions"}.SelectMany(d=>Find(new DirectoryInfo(Path.Combine(root,d)),()=>errors++)).OrderByDescending(f=>f.LastWriteTimeUtc).ToArray();
        int completed=0,changes=0,prior=Errors;
        var next=new LogPart[files.Length];
        var stamps=new Snapshot[files.Length];
        // Startup requests a full payload but can reuse a content-matched archive index.
        bool rebuild=force&&!initial;
        Parallel.For(0,files.Length,new ParallelOptions{MaxDegreeOfParallelism=Math.Min(4,Environment.ProcessorCount)},i=>{
            FileInfo f=files[i]; bool z=f.Extension.Equals(".zst",StringComparison.OrdinalIgnoreCase);
            LogPart old;
            data.TryGetValue(f.FullName,out old);
            Snapshot priorStamp=old==null?null:snapshots[old];
            try{
                using(var file=new FileStream(f.FullName,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete)){
                    var stamp=stamps[i]=Inspect(file);
                    bool same=!rebuild&&old!=null&&stamp.Id.Equals(priorStamp.Id);
                    // Two rewrites can share the same Windows change-time tick.
                    bool recent=stamp.Changed!=0&&Math.Abs(DateTime.UtcNow.ToFileTimeUtc()-stamp.Changed)<TimeSpan.TicksPerMillisecond*100;
                    if(same&&old.Size==f.Length&&old.Modified==f.LastWriteTimeUtc.Ticks&&
                       stamp.Changed==priorStamp.Changed&&stamp.Hash==priorStamp.Hash&&
                       (priorStamp.RecentHash==null||priorStamp.RecentHash==Digest(file))){
                        if(!recent)priorStamp.RecentHash=null;
                        next[i]=old;stamps[i]=priorStamp;return;
                    }
                    Interlocked.Increment(ref changes);
                    if(recent)stamp.RecentHash=Digest(file);
                    string path=null;
                    if(z){
                        string digest=stamp.Hash??stamp.RecentHash??Digest(file);
                        path=Path.Combine(cache,Data.Hash("v2/"+f.FullName+"/"+digest)+".bin");
                        var cached=rebuild?null:LogPart.Load(path,f);
                        if(cached!=null){next[i]=cached;return;}
                    }
                    bool append=!z&&same&&stamp.Changed!=0&&old.Size<f.Length&&old.Modified<=f.LastWriteTimeUtc.Ticks&&
                        priorStamp.Boundary==Boundary(file,old.Offset);
                    LogPart b;
                    if(append)b=old.Copy();
                    else{
                        Match m=Regex.Match(f.Name,@"([0-9a-fA-F-]{36})\.jsonl");
                        b=new LogPart{Id=m.Success?m.Groups[1].Value:Data.Hash(f.Name)};
                    }
                    b.Size=f.Length;b.Modified=f.LastWriteTimeUtc.Ticks;
                    b.Offset=Rollout.Read(file,z,b.Offset,b.Size,b.Parse);
                    if(z){
                        var end=Inspect(file);
                        if(file.Length!=b.Size||end.Changed!=stamp.Changed||end.Hash!=stamp.Hash)
                            throw new IOException("Archive changed during scan");
                        b.Save(path);
                    }else stamp.Boundary=Boundary(file,b.Offset);
                    next[i]=b;
                }
            }catch{Interlocked.Increment(ref errors);next[i]=old;stamps[i]=priorStamp;}
            finally{int done=Interlocked.Increment(ref completed); if(initial&&progress!=null&&(done%20==0||done==files.Length))progress(done,files.Length);}
        });
        bool renamed=ReadNames();
        if(!initial&&!force&&changes==0&&prior==errors&&Files==files.Length&&!renamed)return null;
        initial=false;
        data=new Dictionary<string,LogPart>(StringComparer.OrdinalIgnoreCase);
        snapshots=new Dictionary<LogPart,Snapshot>();
        for(int i=0;i<files.Length;i++)if(next[i]!=null){
            data[files[i].FullName]=next[i];
            snapshots[next[i]]=stamps[i];
        }
        Files=files.Length;Errors=errors;Compressed=files.Count(f=>f.Extension.Equals(".zst",StringComparison.OrdinalIgnoreCase));
        Malformed=data.Values.Sum(b=>b.Malformed);
        var groups=new List<object>();
        var latest=data.Values.OrderByDescending(b=>b.QuotaAt).FirstOrDefault();
        var serializer=Data.Json();
        foreach(var thread in data.Values.GroupBy(t=>t.Id,StringComparer.OrdinalIgnoreCase)){
            var b=thread.OrderByDescending(t=>t.Size).First();
            var timing=new Dictionary<string,Turn>();
            var rows=TimedRows(thread,timing);
            var turns=timing.Select(t=>t.Value.Row(t.Key)).ToList();
            if(rows.Count==0)continue;
            string name; bool untitled=false;
            if(!names.TryGetValue(b.Id,out name)){
                if(!names.TryGetValue(b.Parent,out name))name=b.Folder;
                if(String.IsNullOrWhiteSpace(name)){name="未命名会话";untitled=true;}
                if(b.Agent!="")name+=" · "+b.Agent;
            }
            groups.Add(new{id=b.Id,n=name,untitled=untitled,agent=untitled?b.Agent:"",child=b.Parent!="",rows=rows,turns=turns});
        }
        return serializer.Serialize(new{kind="data",files=Files,z=Compressed,errors=Errors,bad=Malformed,groups=groups,
            qt=latest==null?0:latest.QuotaAt,limit=latest==null||latest.Quota==""?null:serializer.DeserializeObject(latest.Quota)});
    }
}
}
