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
    public static unsafe long Read(string file,bool compressed,long start,long size,Action<string> onLine) {
        var line=new MemoryStream(4096); bool skip=false,tool=false;
        long done=start, pos=start;
        Action<byte[],int> feed=(chunk,count)=>{
            fixed(byte* src=chunk) {
                int off=0;
                while(off<count) {
                    byte* end=memchr(src+off,10,(UIntPtr)(count-off));
                    int n=end==null?count-off:(int)(end-src)-off;
                    if(!skip&&!tool) {
                        const int prefix=256;
                        int take=Math.Min(n,Math.Max(0,prefix-(int)line.Length));
                        line.Write(chunk,off,take);
                        if(line.Length==prefix && take>0){
                            string head=Encoding.UTF8.GetString(line.GetBuffer(),0,prefix);
                            tool=Tool(head);
                            if(!tool&&(!Relevant(head)||NonMessage(head)))skip=true;
                        }
                        if(line.Length+n-take>4194304)skip=true;
                        if(!skip&&!tool&&n>take)line.Write(chunk,off+take,n-take);
                    }
                    off+=n; pos+=n;
                    if(end!=null) {
                        if(!skip&&line.Length!=0){
                            var data=line.GetBuffer(); int length=(int)line.Length;
                            string head=Encoding.UTF8.GetString(data,0,Math.Min(256,length));
                            if(tool||Tool(head)||Relevant(head))onLine(length<=256?head:Encoding.UTF8.GetString(data,0,length));
                        }
                        done=++pos; ++off; line.SetLength(0); skip=tool=false;
                    }
                }
            }
        };
        using(var f=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete,131072,FileOptions.SequentialScan)){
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
                    if((Tool(tail)||Relevant(tail))&&tail.TrimEnd().EndsWith("}",StringComparison.Ordinal)){
                        try{Data.Json().DeserializeObject(tail);onLine(tail);done=pos;}catch(ArgumentException){}
                    }
                }
            }finally{if(ctx!=IntPtr.Zero)ZSTD_freeDStream(ctx);}
        }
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
    public long At,Input,Hit,Output,Reason,Total,Write;
    public string Model,Key,TurnId="";
    public bool Record;
    public object[] Row(long? ms){return new object[]{At,Model==""?"未标注":Model,Input,Hit,Output,Reason,Total,Write,TurnId==""?null:TurnId,ms,Model==""};}
    public static Usage Parse(Obj u,long at,string m,string key){
        if(u==null)return null;
        var x=new Usage{At=at,Model=String.IsNullOrWhiteSpace(m)?"":Data.Short(m,96),Key=key,Input=u.N("input_tokens"),
            Hit=u.N("cached_input_tokens"),Output=u.N("output_tokens"),Reason=u.N("reasoning_output_tokens"),Total=u.N("total_tokens"),Write=u.N("cache_write_input_tokens")};
        if(x.Total==0)x.Total=x.Input+x.Output;
        if(x.Total<=0 || at<=0 || x.Hit<0 || x.Hit>x.Input || x.Reason<0 || x.Reason>x.Output || x.Write<0)return null;
        return x;
    }
    public void Save(BinaryWriter w){
        w.Write(At);w.Write(Model);w.Write(Key);w.Write(Input);w.Write(Hit);w.Write(Output);w.Write(Reason);w.Write(Total);w.Write(Write);w.Write(TurnId);w.Write(Record);
    }
    public static Usage Load(BinaryReader r){return new Usage{At=r.ReadInt64(),Model=r.ReadString(),Key=r.ReadString(),Input=r.ReadInt64(),Hit=r.ReadInt64(),Output=r.ReadInt64(),Reason=r.ReadInt64(),Total=r.ReadInt64(),Write=r.ReadInt64(),TurnId=r.ReadString(),Record=r.ReadBoolean()};}
}
// Persist only the timing fields. A turn may span multiple rollout files.
class Stamp {
    public string Kind,TurnId="",Key="";
    public long At,Started,Ended,Tokens,Duration,First=-1;
    public void Save(BinaryWriter w){
        w.Write(Kind);w.Write(TurnId);w.Write(Key);w.Write(At);w.Write(Started);w.Write(Ended);w.Write(Tokens);w.Write(Duration);w.Write(First);
    }
    public static Stamp Load(BinaryReader r){
        return new Stamp{Kind=r.ReadString(),TurnId=r.ReadString(),Key=r.ReadString(),At=r.ReadInt64(),Started=r.ReadInt64(),
            Ended=r.ReadInt64(),Tokens=r.ReadInt64(),Duration=r.ReadInt64(),First=r.ReadInt64()};
    }
}
class Turn {
    public long Start,Last,From;
    public Stamp Finish;
    long firstMessage,textTokens,textMs;
    HashSet<string> messages=new HashSet<string>();
    public void Message(Stamp s){
        if(s.Started<=0 || s.Started<Start)return;
        if(firstMessage==0||s.Started<firstMessage)firstMessage=s.Started;
        if(s.Ended<=s.Started)return;
        Last=Math.Max(Last,s.Ended);
        if(s.Tokens<=0 || !messages.Add(s.Key))return;
        textTokens+=s.Tokens;textMs+=s.Ended-s.Started;
    }
    public long? Call(Usage u,bool active){
        Last=Math.Max(Last,u.At);
        if(!active||!u.Record)return null;
        long gap=u.At-From; From=u.At;
        return u.Output>0&&gap>0&&gap<=300000?(long?)gap:null;
    }
    public object[] Row(string id){
        long end=Finish==null?0:Finish.At;
        long duration=Finish==null?0:Finish.Duration;
        if(duration<=0&&Start>0)duration=(Finish==null?Last:end)-Start;
        long first=Finish==null?-1:Finish.First;
        bool estimated=Finish==null&&Start>0&&firstMessage>=Start;
        if(estimated)first=firstMessage-Start;
        return new object[]{id,Start>0?(long?)Start:null,end>0?(long?)end:null,duration>0?(long?)duration:null,
            first>=0?(long?)first:null,estimated,Finish==null?"open":Finish.Kind=="task_complete"?"complete":"aborted",
            textTokens>0?(long?)textTokens:null,textMs>0?(long?)textMs:null};
    }
}
class LogPart {
    public string Id="",Parent="",Folder="",Agent="",Model="",Quota="";
    public long Size,Modified,Offset,QuotaAt,Start;
    public int Malformed;
    public bool Meta,Fork;
    public List<Usage> Events=new List<Usage>(),Old=new List<Usage>();
    public List<Stamp> Stamps=new List<Stamp>();
    string current="";
    Usage previous;
    JavaScriptSerializer parser=Data.Json();
    public LogPart Copy(){
        var b=(LogPart)MemberwiseClone(); b.Events=new List<Usage>(Events); b.Old=new List<Usage>(Old); b.Stamps=new List<Stamp>(Stamps); return b;
    }
    public void Parse(string line){
        try{
            if(line.Length<=256&&Rollout.Tool(line)){
                var time=Regex.Match(line,@"""timestamp""\s*:\s*""([^""]+)""");
                var thread=Regex.Match(line,@"""thread_id""\s*:\s*""([^""]+)""");
                var toolTurn=Regex.Match(line,@"""turn_id""\s*:\s*""([^""]+)""");
                if(thread.Success&&!String.Equals(thread.Groups[1].Value,Id,StringComparison.OrdinalIgnoreCase))return;
                long returned=Data.Time(time.Groups[1].Value);
                if(returned>0&&(!Fork||returned>=Start))Stamps.Add(new Stamp{Kind="tool",At=returned,TurnId=toolTurn.Groups[1].Value});
                return;
            }
            Obj row=parser.DeserializeObject(line) as Obj,p=row.D("payload"); string type=row.S("type");
            if(p==null)return;
            if(type=="session_meta"){
                if(Meta)return;
                Meta=true; Start=Data.Time(row.S("timestamp"));
                if(p.S("id")!="")Id=p.S("id");
                Parent=p.S("parent_thread_id"); Fork=p.S("forked_from_id")!=""||Parent!="";
                if(Parent==""&&p.D("source").Get("subagent")!=null)Parent=p.S("forked_from_id");
                Agent=Data.Short(p.S("agent_nickname"),40);
                Folder=Data.Short(p.S("cwd").TrimEnd('\\','/').Split('\\','/').Last(),80);
                return;
            }
            long at=Data.Time(row.S("timestamp"));
            if(p.S("thread_id")!=""&&Id!=""&&!String.Equals(p.S("thread_id"),Id,StringComparison.OrdinalIgnoreCase))return;
            string turn=p.S("turn_id");
            if(type=="turn_context"){
                if(p.S("model")!="")Model=p.S("model");
                if(turn!=""&&(!Fork||at>=Start))current=turn;
                return;
            }
            if(type=="token_usage_record"){
                var k=p.S("response_id");
                var x=Usage.Parse(p.D("usage"),at,p.S("model")==""?Model:p.S("model"),k==""?"":Data.Hash(k));
                if(x!=null){x.TurnId=turn;x.Record=true;Events.Add(x);}
                return;
            }
            if(type!="event_msg"||(Fork&&at<Start))return;
            string kind=p.S("type");
            if(kind!="token_count"){
                if(at<=0)return;
                if(kind=="task_started")current=turn;
                if(turn=="")turn=current;
                if(turn=="")return;
                var s=new Stamp{Kind=kind,TurnId=turn,At=at};
                if(kind=="item_completed"){
                    var item=p.D("item");if(item.S("type")!="AgentMessage")return;
                    s.Started=p.N("started_at_ms");s.Ended=p.N("completed_at_ms");s.Tokens=p.N("content_token_count");
                    s.Key=Data.Hash(item.S("id")!=""?item.S("id"):s.Started+"/"+s.Ended+"/"+s.Tokens);
                }else if(kind=="task_complete"||kind=="task_aborted"||kind=="turn_aborted"){
                    if(current==turn)current="";
                    s.Duration=p.N("duration_ms");
                    if(p.Get("time_to_first_token_ms") is int||p.Get("time_to_first_token_ms") is long)s.First=p.N("time_to_first_token_ms");
                }else if(kind!="task_started")return;
                Stamps.Add(s);return;
            }
            Obj rate=p.D("rate_limits");
            if(rate!=null&&at>QuotaAt && (rate.S("limit_id")==""||rate.S("limit_id")=="codex")){
                var windows=new List<object>();
                foreach(var a in new[]{rate.D("primary"),rate.D("secondary")}){
                    if(a!=null&&a.Get("used_percent")!=null&&a.N("window_minutes")>0)
                        windows.Add(new object[]{a.N("window_minutes"),a.Get("used_percent"),a.N("resets_at")});
                }
                if(windows.Count>0){QuotaAt=at; Quota=parser.Serialize(windows);}
            }
            Obj info=p.D("info"); if(info==null)return;
            Usage cur=Usage.Parse(info.D("total_token_usage"),at,Model,"");
            if(cur!=null&&previous!=null&&cur.Total==previous.Total&&cur.Input==previous.Input&&cur.Output==previous.Output)return;
            Usage last=Usage.Parse(info.D("last_token_usage"),at,Model,"");
            if(last==null&&cur!=null) {
                long[] nums={cur.Input,cur.Hit,cur.Output,cur.Reason,cur.Total,cur.Write};
                if(previous!=null&&previous.Total<cur.Total){
                    long[] prev={previous.Input,previous.Hit,previous.Output,previous.Reason,previous.Total,previous.Write};
                    for(int i=0;i<nums.Length;i++)nums[i]-=prev[i];
                }
                if(nums.Min()>=0&&nums[1]<=nums[0]&&nums[3]<=nums[2])
                    last=new Usage{At=at,Model=cur.Model,Key="",Input=nums[0],Hit=nums[1],Output=nums[2],Reason=nums[3],Total=nums[4],Write=nums[5]};
            }
            if(cur!=null)previous=cur;
            if(last!=null){last.TurnId=turn==""?current:turn;Old.Add(last);}
        }catch(Exception){Malformed++;}
    }
    // Some clients switch formats mid-session. Match the copies one for one.
    public List<Usage> Combined(){
        if(Old.Count==0)return Events;
        if(Events.Count==0)return Old;
        var all=new List<Usage>(Events);
        var counts=Events.GroupBy(x=>Tuple.Create(x.Input,x.Output,x.Total)).ToDictionary(g=>g.Key,g=>g.Count());
        foreach(var u in Old){
            var key=Tuple.Create(u.Input,u.Output,u.Total); int n;
            if(counts.TryGetValue(key,out n)&&n>0)counts[key]=n-1;
            else all.Add(u);
        }
        return all;
    }
    // Immutable compressed logs have a small local index. No conversation text is stored.
    public void Save(string path){
        string tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            using(var w=new BinaryWriter(File.Create(tmp))){
                w.Write(7);w.Write(Size);w.Write(Modified);w.Write(Id);w.Write(Parent);w.Write(Folder);w.Write(Agent);
                w.Write(QuotaAt);w.Write(Quota);w.Write(Malformed);
                var l=Combined();w.Write(l.Count);foreach(var x in l)x.Save(w);
                w.Write(Stamps.Count);foreach(var s in Stamps)s.Save(w);
            }
            if(File.Exists(path))File.Replace(tmp,path,null);else File.Move(tmp,path);
        }catch{try{File.Delete(tmp);}catch{}}
    }
    public static LogPart Load(string path,FileInfo f){
        try{
            if(!File.Exists(path))return null;
            using(var r=new BinaryReader(File.OpenRead(path))){
                if(r.ReadInt32()!=7 || r.ReadInt64()!=f.Length ||r.ReadInt64()!=f.LastWriteTimeUtc.Ticks)return null;
                var b=new LogPart{Size=f.Length,Modified=f.LastWriteTimeUtc.Ticks,Id=r.ReadString(),Parent=r.ReadString(),Folder=r.ReadString(),Agent=r.ReadString(),QuotaAt=r.ReadInt64(),Quota=r.ReadString(),Malformed=r.ReadInt32()};
                int count=r.ReadInt32(); if(count>200000||count<0)return null;
                for(int i=0;i<count;i++)b.Events.Add(Usage.Load(r));
                count=r.ReadInt32(); if(count>1000000||count<0)return null;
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
    Dictionary<string,string> names=new Dictionary<string,string>();
    bool ReadNames(){
        var f=new FileInfo(Path.Combine(root,"session_index.jsonl")); long stamp=f.Exists?f.LastWriteTimeUtc.Ticks:0;
        if(stamp==titleStamp)return false;
        var map=new Dictionary<string,string>();var json=Data.Json();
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
    static List<object[]> TimedRows(IEnumerable<LogPart> thread,Dictionary<string,Turn> turns){
        var used=new HashSet<string>();
        var usage=thread.SelectMany(t=>t.Combined()).OrderBy(x=>x.At)
            .Where(x=>used.Add(x.Key!=""?x.Key:x.At+"/"+x.Input+"/"+x.Output+"/"+x.Total));
        var stamps=thread.SelectMany(t=>t.Stamps).OrderBy(s=>s.At).ThenBy(s=>s.Kind=="task_started"?0:1).ToList();
        var rows=new List<object[]>();
        string active="";int i=0;
        Action<Stamp> apply=s=>{
            Turn t;
            if(s.Kind=="tool"){
                if((s.TurnId==""||s.TurnId==active)&&turns.TryGetValue(active,out t))t.From=Math.Max(t.From,s.At);
                return;
            }
            if(!turns.TryGetValue(s.TurnId,out t))turns[s.TurnId]=t=new Turn();
            if(s.Kind=="task_started"){
                if(t.Start==0){t.From=t.Start=s.At;active=s.TurnId;}
            }else if(s.Kind=="item_completed")t.Message(s);
            else{
                t.Finish=s;
                if(active==s.TurnId)active="";
            }
        };
        foreach(var u in usage){
            // The last record and completion often share a millisecond.
            while(i<stamps.Count&&(stamps[i].At<u.At||(stamps[i].At==u.At&&stamps[i].Kind=="task_started")))apply(stamps[i++]);
            if(u.TurnId==""){rows.Add(u.Row(null));continue;}
            Turn t;
            if(!turns.TryGetValue(u.TurnId,out t))turns[u.TurnId]=t=new Turn();
            rows.Add(u.Row(t.Call(u,active==u.TurnId)));
        }
        while(i<stamps.Count)apply(stamps[i++]);
        return rows;
    }
    public string Scan(Action<int,int> progress,bool force){
        int errors=0;
        var files=new[]{"sessions","archived_sessions"}.SelectMany(d=>Find(new DirectoryInfo(Path.Combine(root,d)),()=>errors++)).OrderByDescending(f=>f.LastWriteTimeUtc).ToArray();
        int completed=0,changes=0,prior=Errors;
        var next=new LogPart[files.Length];
        Parallel.For(0,files.Length,new ParallelOptions{MaxDegreeOfParallelism=Math.Min(4,Environment.ProcessorCount)},i=>{
            FileInfo f=files[i]; bool z=f.Extension.Equals(".zst",StringComparison.OrdinalIgnoreCase);
            LogPart b;
            try{
                data.TryGetValue(f.FullName,out b);
                if(b!=null&&b.Size==f.Length&&b.Modified==f.LastWriteTimeUtc.Ticks){next[i]=b;return;}
                Interlocked.Increment(ref changes);
                string path=z?Path.Combine(cache,Data.Hash(f.FullName)+".bin"):"";
                var cached=z?LogPart.Load(path,f):null;
                if(cached!=null){next[i]=cached;return;}
                bool append=!z&&b!=null&&b.Size<f.Length&&b.Modified<=f.LastWriteTimeUtc.Ticks;
                if(append)b=b.Copy();
                else{
                    Match m=Regex.Match(f.Name,@"([0-9a-fA-F-]{36})\.jsonl");
                    b=new LogPart{Id=m.Success?m.Groups[1].Value:Data.Hash(f.Name)};
                }
                b.Size=f.Length;b.Modified=f.LastWriteTimeUtc.Ticks;
                b.Offset=Rollout.Read(f.FullName,z,b.Offset,b.Size,b.Parse);
                next[i]=b; if(z)b.Save(path);
            }catch{Interlocked.Increment(ref errors);data.TryGetValue(f.FullName,out next[i]);}
            finally{int done=Interlocked.Increment(ref completed); if(initial&&progress!=null&&(done%20==0||done==files.Length))progress(done,files.Length);}
        });
        bool renamed=ReadNames();
        if(!initial&&!force&&changes==0&&prior==errors&&Files==files.Length&&!renamed)return null;
        initial=false;
        data=new Dictionary<string,LogPart>(StringComparer.OrdinalIgnoreCase);
        for(int i=0;i<files.Length;i++)if(next[i]!=null)data[files[i].FullName]=next[i];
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
