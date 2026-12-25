using System;
using System.IO;
using System.Text;
using System.Linq;
using System.Collections.Generic;
using TokenLens;
using Obj=System.Collections.Generic.Dictionary<string,object>;
class Tests {
 static void Need(bool ok,string label){if(!ok)throw new Exception("failed: "+label);Console.WriteLine("ok - "+label);}
 static object U(int n){return new{input_tokens=100*n,cached_input_tokens=70*n,output_tokens=10*n,reasoning_output_tokens=3*n,total_tokens=110*n};}
 static string E(string type,object p,int n){
  return Data.Json().Serialize(new{timestamp=new DateTime(2026,1,2,14,59,56,DateTimeKind.Utc).AddSeconds(n).ToString("o"),type=type,payload=p})+"\n";
 }
 static string R(int n,string key){return E("token_usage_record",new{thread_id="testthread",response_id=key,model="unit",usage=U(n)},n);}
 static string L(int n,int total){return E("event_msg",new{type="token_count",info=new{total_token_usage=U(total),last_token_usage=U(n)}},n);}
 static List<object[]> Rows(Meter m){
  Obj s=Data.Json().DeserializeObject(m.Scan(null,true)) as Obj;
  return ((object[])s["groups"]).SelectMany(x=>(object[])((Obj)x)["rows"]).Cast<object[]>().ToList();
 }
 [System.Runtime.InteropServices.DllImport("libzstd.dll",CallingConvention=System.Runtime.InteropServices.CallingConvention.Cdecl)]
 static extern UIntPtr ZSTD_compress(byte[] dst,UIntPtr cap,byte[] src,UIntPtr size,int level);
 static void Compress(string file,string log){
  var src=Encoding.UTF8.GetBytes(log);var dst=new byte[src.Length*2+1024];
  var count=ZSTD_compress(dst,(UIntPtr)dst.Length,src,(UIntPtr)src.Length,1).ToUInt32();
  File.WriteAllBytes(file,dst.Take((int)count).ToArray());
 }
 static Obj Group(Meter meter,string id="testthread"){
  var json=(Obj)Data.Json().DeserializeObject(meter.Scan(null,true));
  return ((object[])json["groups"]).Cast<Obj>().Single(x=>x.S("id")==id);
 }
 static object[] TurnRow(Obj group,string id){
  return ((object[])group["turns"]).Cast<object[]>().Single(t=>(string)t[0]==id);
 }
 static string Call(string turn,string key,int at,string thread="testthread"){
  return E("token_usage_record",new{thread_id=thread,turn_id=turn,response_id=key,usage=U(1)},at);
 }
 static void Timing(string home){
  var sessions=Path.Combine(home,"sessions");Directory.CreateDirectory(sessions);
  var cache=Path.Combine(home,"index");
  var meter=new Meter(home,cache);
  var f=Path.Combine(sessions,"live.jsonl");
  var archive=Path.Combine(sessions,"first.jsonl.zst");
  var header=E("session_meta",new{id="testthread"},0);
  var start=E("event_msg",new{type="task_started",turn_id="a"},0);
  long at=Data.Time("2026-01-02T14:59:56Z");
  var msg=E("event_msg",new{type="item_completed",turn_id="a",started_at_ms=at+350,completed_at_ms=at+900,
    content_token_count=22,item=new{type="AgentMessage",id="private-id",text="private-message"}},1);
  Compress(archive,header+start+msg+Call("a","first",1));
  var large=E("response_item",new{type="function_call_output",output="short"},6).Replace("short",new string('x',5000000));
  File.WriteAllText(f,header+msg+Call("a","first",1)+large+Call("a","second",8)+
   E("event_msg",new{type="item_completed",turn_id="a",started_at_ms=at+40,completed_at_ms=at+9000,
    content_token_count=999,item=new{type="Reasoning",id="r"}},9));
  var group=Group(meter);
  var t=TurnRow(group,"a");
  var rows=((object[])group["rows"]).Cast<object[]>().ToArray();
  Need(rows.Length==2&&(string)rows[0][8]=="a"&&(int)rows[0][9]==1000&&(int)rows[1][9]==2000,"split record dedup and long tool output excluded");
  Need((long)t[1]==at&&t[2]==null&&(int)t[3]==8000&&(int)t[4]==350&&(bool)t[5]&&(string)t[6]=="open","open elapsed ends at last usage and TTFT is estimated");
  Need((int)t[7]==22&&(int)t[8]==550,"dedup assistant text only");
  var bin=Directory.GetFiles(cache,"*.bin").Single();
  var bytes=File.ReadAllBytes(bin);
  Need(!Encoding.UTF8.GetString(bytes).Contains("private-"),"cache excludes message content and raw item ids");
  Need(Data.Json().Serialize(group)==Data.Json().Serialize(Group(new Meter(home,cache))),"cached zstd timings match initial scan");
  int currentFormat=BitConverter.ToInt32(bytes,0);
  Need(currentFormat>7&&(bool)rows[0][10],"missing model has a translation flag");
  Array.Copy(BitConverter.GetBytes(7),bytes,4);File.WriteAllBytes(bin,bytes);
  var rebuilt=Group(new Meter(home,cache));
  Need((int)TurnRow(rebuilt,"a")[7]==22&&BitConverter.ToInt32(File.ReadAllBytes(bin),0)==currentFormat&&
       Data.Json().Serialize(group)==Data.Json().Serialize(rebuilt),"rebuild v7 index with metadata and timing intact");
  File.AppendAllText(f,E("event_msg",new{type="item_completed",turn_id="a",started_at_ms=at+9100,completed_at_ms=at+9550,
    content_token_count=33,item=new{type="AgentMessage",id="m2"}},10));
  t=TurnRow(Group(meter),"a");
  Need((int)t[3]==9550&&(int)t[7]==55&&(int)t[8]==1000,"appended message advances elapsed and sums matched text intervals");
  File.AppendAllText(f,E("event_msg",new{type="task_complete",turn_id="a",duration_ms=9876,time_to_first_token_ms=130},10)+
   E("event_msg",new{type="task_started",turn_id="b"},11)+Call("b","third",312)+Call("b","fourth",313)+
   E("event_msg",new{type="turn_aborted",turn_id="b"},315)+Call("unknown","fifth",316)+
   E("event_msg",new{type="task_started",thread_id="alien",turn_id="unknown"},315)+Call("unknown","other",317,"alien")+
   "{\"type\":\"event_msg\",\"payload\":{\"type\":\"task_started\"\n");
  group=Group(meter);t=TurnRow(group,"a");
  Need((long)t[2]==at+10000&&(int)t[3]==9876&&(int)t[4]==130&&!(bool)t[5]&&(string)t[6]=="complete","native completion replaces estimates on append");
  t=TurnRow(group,"b");
  Need((string)t[6]=="aborted"&&(int)t[3]==304000&&t[4]==null&&t[7]==null&&t[8]==null,"aborted elapsed and missing TTFT/text");
  rows=((object[])group["rows"]).Cast<object[]>().ToArray();
  Need(rows.Length==5&&rows[2][9]==null&&(int)rows[3][9]==1000&&rows[4][9]==null&&TurnRow(group,"unknown")[3]==null,"idle gap, missing start and foreign thread");
  Need(meter.Malformed==1&&meter.Errors==0,"malformed timing line isolated");
  File.WriteAllText(Path.Combine(sessions,"another.jsonl"),E("session_meta",new{id="other"},0)+start+Call("a","first",5,"other"));
  Need((int)TurnRow(Group(meter,"other"),"a")[3]==5000,"same identifiers across independent threads");
  File.AppendAllText(f,E("event_msg",new{type="task_started",turn_id="last"},320)+
    E("response_item",new{type="custom_tool_call_output",turn_id="last"},321)+
    E("response_item",new{type="function_call_output",turn_id="foreign"},322)+
    E("response_item",new{type="function_call_output",thread_id="alien"},323)+
    Call("last","final",324)+E("event_msg",new{type="task_complete",turn_id="last"},324));
  rows=((object[])Group(meter)["rows"]).Cast<object[]>().ToArray();
  Need((int)rows.Last()[9]==3000,"matching tool and completion at same timestamp as last call");
 }
 static string Counter(int at,object total,string turn="a",object last=null,string key=null){
  return E("event_msg",new{type="token_count",turn_id=turn,response_id=key,info=new{total_token_usage=total,last_token_usage=last}},at);
 }
 static void Reconciliation(string home){
  var live=Directory.CreateDirectory(Path.Combine(home,"sessions")).FullName;
  var history=Directory.CreateDirectory(Path.Combine(home,"archived_sessions")).FullName;
  var file=Path.Combine(live,"live.jsonl");
  var archive=Path.Combine(history,"first.jsonl.zst");
  var cache=Path.Combine(home,"index");
  var header=E("session_meta",new{id="testthread"},0);
  var context=E("turn_context",new{turn_id="a",model="split"},0);
  var first=Counter(1,U(1),"");
  var second=Counter(2,U(3),"");
  var third=Counter(3,U(6),"");
  File.WriteAllText(file,header+context+first+second+third);
  var meter=new Meter(home,cache);
  var expected=Rows(meter);
  Need(expected.Select(r=>(int)r[6]).SequenceEqual(new[]{110,220,330}),"continuous deltas");
  File.WriteAllText(file,header+third+second);
  Compress(archive,header+context+first+second);
  var rows=Rows(meter);
  Need(Data.Json().Serialize(expected)==Data.Json().Serialize(rows)&&rows.All(r=>(string)r[1]=="split"&&(string)r[8]=="a"),
   "reversed split stream and overlapping archive keep model, turn and deltas");
  var reopened=new Meter(home,cache);
  var json=(Obj)Data.Json().DeserializeObject(reopened.Scan(null,false));
  var group=((object[])json["groups"]).Cast<Obj>().Single();
  Need(Data.Json().Serialize(expected)==Data.Json().Serialize(group["rows"])&&reopened.Scan(null,false)==null,
   "raw archive snapshots survive a non-forced reopen and idle poll");
  File.Delete(archive);
  File.WriteAllText(file,header+first+Counter(2,new{total_tokens=0})+Counter(3,U(1))+
   Counter(4,new{total_tokens=330})+Counter(5,U(4))+Counter(6,U(5)));
  rows=Rows(new Meter(home,cache));
  Need(rows.Select(r=>(int)r[6]).SequenceEqual(new[]{110,110,220,110,110}),"explicit zero resets even when the next total repeats");
  Need((int)rows[2][2]==0&&(int)rows[2][4]==0&&(int)rows[3][2]==0&&(int)rows[4][2]==100,
   "a total-only snapshot keeps unverifiable detail unclassified until consistent again");
  File.WriteAllText(file,header+Counter(1,U(1))+Counter(2,new{input_tokens=300,output_tokens=30,total_tokens=330}));
  rows=Rows(new Meter(home,cache));
  Need(rows.Count==2&&(int)rows[1][2]==200&&(int)rows[1][3]==0&&(int)rows[1][4]==20&&(int)rows[1][6]==220,
   "missing cache and reasoning counters keep known input and output");
  File.WriteAllText(file,header+Call("a","one",1)+Call("a","one",1)+Call("b","two",2));
  Compress(archive,header+Counter(1,U(1),"a",U(1))+Counter(3,U(3),"c",U(1)));
  rows=Rows(new Meter(home,cache));
  Need(rows.Count==3&&rows.Select(r=>(string)r[8]).SequenceEqual(new[]{"a","b","c"}),
   "mixed copies pair once across files without swallowing a distinct turn");
  File.Delete(archive);
  File.WriteAllText(file,header+E("token_usage_record",new{turn_id="a",response_id="first",thread_token_usage=U(1),usage=U(1)},1)+
   Counter(2,U(3),"b")+Counter(3,U(4),"c",U(1),"shared")+Call("c","shared",4));
  rows=Rows(new Meter(home,cache));
  Need(rows.Select(r=>(int)r[6]).SequenceEqual(new[]{110,220,110})&&(string)rows.Last()[8]=="c",
   "modern aggregate seeds legacy delta and a shared response ID wins over log delay");
  var fork=E("session_meta",new{id="testthread",forked_from_id="parent"},5);
  Compress(archive,fork+E("token_usage_record",new{usage=U(1)},1)+Counter(2,U(9),"parent"));
  File.WriteAllText(file,header+Counter(6,U(11),"child")+Call("child","foreign",7,"parent"));
  rows=Rows(new Meter(home,cache));
  Need(rows.Count==1&&(int)rows[0][6]==220&&(string)rows[0][8]=="child",
   "pre-fork history only seeds child baseline, including across archive boundaries");
 }
 static string Message(string turn,string id,int logged,int start,int end,int tokens){
  long epoch=Data.Time("2026-01-02T14:59:56Z");
  return E("event_msg",new{type="item_completed",turn_id=turn,started_at_ms=epoch+start,completed_at_ms=end>0?(long?)(epoch+end):null,
    content_token_count=tokens,item=new{type="AgentMessage",id=id}},logged);
 }
 static void Boundaries(string home){
  var f=Path.Combine(Directory.CreateDirectory(Path.Combine(home,"sessions")).FullName,"live.jsonl");
  var cache=Path.Combine(home,"index");
  var start=E("session_meta",new{id="testthread"},0)+E("event_msg",new{type="task_started",turn_id="a"},0);
  var tool=E("response_item",new{type="function_call_output"},31);
  File.WriteAllText(f,start+Call("a","one",1)+tool+Call("a","two",31)+Call("a","three",33));
  var rows=Rows(new Meter(home,cache));
  Need((int)rows[0][9]==1000&&rows[1][9]==null&&(int)rows[2][9]==2000,
   "tool then call in the same millisecond excludes waiting without inventing output");
  File.WriteAllText(f,start+Call("a","one",1)+Call("a","two",31)+tool);
  rows=Rows(new Meter(home,cache));
  Need((int)rows[1][9]==30000,"call then tool in the same millisecond retains the original gap");
  File.WriteAllText(f,start+Call("a","one",1)+tool);
  var group=Group(new Meter(home,cache));
  Need((int)TurnRow(group,"a")[3]==31000&&((object[])group["rows"]).Length==1,"last tool advances elapsed without creating a call");
  File.WriteAllText(f,start+Message("a","same",1,250,0,30)+Message("a","same",1,250,1000,30)+Call("a","one",2)+
   E("event_msg",new{type="task_complete",turn_id="a",duration_ms=1900,time_to_first_token_ms=400},2)+
   E("event_msg",new{type="task_started",turn_id="b"},2)+Call("b","two",3)+
   Message("a","late",4,3200,4000,500)+Message("b","same",4,3200,3900,60)+Message("b","same",10,3200,9900,999)+
   E("event_msg",new{type="turn_aborted",turn_id="a"},12));
  group=Group(new Meter(home,cache));
  var a=TurnRow(group,"a");var b=TurnRow(group,"b");
  rows=((object[])group["rows"]).Cast<object[]>().ToList();
  Need((int)rows[0][9]==2000&&(int)rows[1][9]==1000,"same-millisecond turn transition preserves both samples");
  Need((int)a[3]==1900&&(int)a[4]==400&&(string)a[6]=="complete","late abort cannot rewrite completion or first token");
  Need((int)a[7]==30&&(int)a[8]==750&&(int)b[7]==60&&(int)b[8]==700&&(int)b[3]==1900,
   "first complete interval per turn and item wins, late and duplicate text ignored");
  File.WriteAllText(f,start+Message("a","future",1,10000,11000,999)+Call("a","one",2));
  a=TurnRow(Group(new Meter(home,cache)),"a");
  Need(a[4]==null&&a[7]==null&&(int)a[3]==2000,"future timestamps cannot inflate first token, text or elapsed");
 }
 static void EdgeCases(string home){
  var file=Path.Combine(Directory.CreateDirectory(Path.Combine(home,"sessions")).FullName,"live.jsonl");
  var archive=Path.Combine(home,"sessions","overlap.jsonl.zst");
  var cache=Path.Combine(home,"index");
  var header=E("session_meta",new{id="testthread"},0);
  var start=header+E("event_msg",new{type="task_started",turn_id="a"},0);
  var tick=Counter(1,U(1));
  File.WriteAllText(file,header+tick+Counter(1,new{total_tokens=0})+tick);
  var rows=Rows(new Meter(home,cache));
  Need(rows.Count==2&&rows.Sum(r=>(int)r[6])==220,"same-millisecond zero separates identical cumulative samples");
  var guid="abcdef01-0000-4000-8000-000000000002";
  File.WriteAllText(file,header+E("event_msg",new{type="task_started",turn_id=guid},0)+
   Call(guid.ToUpperInvariant(),guid,1)+Call(guid,guid.ToUpperInvariant(),2)+Call(guid,"Case",3)+Call(guid,"case",4));
  rows=Rows(new Meter(home,cache));
  Need(rows.Count==3&&(string)rows[0][8]==guid&&(int)rows[0][9]==1000,
   "GUID case normalizes turn and response identity without changing opaque keys");
  var fork=E("session_meta",new{id="testthread",forked_from_id="parent",timestamp="2026-01-02T15:00:01Z"},7);
  File.WriteAllText(file,fork+
   E("token_usage_record",new{thread_id="parent",thread_token_usage=U(9)},1)+
   E("token_usage_record",new{thread_id="alien",thread_token_usage=U(7)},2)+Counter(6,U(10),"child"));
  rows=Rows(new Meter(home,cache));
  Need(rows.Count==1&&(int)rows[0][6]==110,"fork payload timestamp and declared parent select the inherited baseline");
  File.WriteAllText(file,start+Call("a","first",1)+Message("a","m",2,1100,0,90));
  var turn=TurnRow(Group(new Meter(home,cache)),"a");
  Need((int)turn[4]==1100&&turn[7]==null,"an incomplete message can estimate first token if no complete sample exists");
  File.AppendAllText(file,Message("a","m",3,1300,2200,30)+Message("a","m",5,2500,5000,100));
  turn=TurnRow(Group(new Meter(home,cache)),"a");
  Need((int)turn[4]==1300&&(int)turn[7]==30&&(int)turn[8]==900,"a repaired interval replaces the provisional start once");
  File.WriteAllText(file,start+E("token_usage_record",new{turn_id="a",response_id="one",usage=U(1),thread_token_usage=U(1)},1)+
   E("token_usage_record",new{turn_id="a",response_id="two",usage=U(2),thread_token_usage=U(3)},2));
  foreach(int offset in new[]{-1,0,1}){
   foreach(bool last in new[]{false,true}){
    var mirror=Counter(2,U(3),"a",last?U(2):null);
    var at=new DateTime(2026,1,2,14,59,58,DateTimeKind.Utc);
    Compress(archive,header+mirror.Replace(at.ToString("o"),at.AddMilliseconds(offset).ToString("o")));
    rows=Rows(new Meter(home,cache));
    Need(rows.Count==2&&(int)rows[1][6]==220&&(int)rows[1][9]==1000,
     "legacy mirror keeps modern timing at "+offset+" ms, explicit last="+last);
   }
  }
  Compress(archive,header+Counter(2,U(5),"a",U(2)));
  rows=Rows(new Meter(home,cache));
  Need(rows.Count==3&&rows.Sum(r=>(int)r[6])==550,"a different cumulative total proves a separate equal-cost event");
 }
 static string Native(int at,int amount,int total){
  return E("token_usage_record",new{turn_id="a",response_id="r"+at,usage=U(amount),thread_token_usage=U(total)},at);
 }
 static void DelayedSnapshots(string home){
  var file=Path.Combine(Directory.CreateDirectory(Path.Combine(home,"sessions")).FullName,"live.jsonl");
  var archive=Path.Combine(home,"sessions","mirrors.jsonl.zst");
  var cache=Path.Combine(home,"index");
  var header=E("session_meta",new{id="testthread"},0);
  var start=header+E("event_msg",new{type="task_started",turn_id="a"},0);
  File.WriteAllText(file,start+Native(1,1,1)+Native(2,2,3)+Native(5,3,6));
  Compress(archive,header+Counter(3,U(1),"",U(1))+Counter(4,U(3),"",U(2))+Counter(145,U(6),"",U(3)));
  var group=Group(new Meter(home,cache));
  var rows=((object[])group["rows"]).Cast<object[]>().ToList();
  Need(rows.Select(r=>(int)r[6]).SequenceEqual(new[]{110,220,330})&&(int)TurnRow(group,"a")[3]==5000,
   "late overlapping mirrors do not rewind totals or extend elapsed time");
  File.Delete(archive);
  File.WriteAllText(file,start+Native(1,1,1)+Native(2,2,3)+Counter(3,U(1),"",new{total_tokens=55})+
   Native(4,3,6)+Counter(5,U(4),"",U(3))+Native(6,4,10)+Counter(7,U(8),"",U(4)));
  rows=Rows(new Meter(home,cache));
  Need(rows.Select(r=>(int)r[6]).SequenceEqual(new[]{110,220,330,440})&&rows.All(r=>r[9]!=null),
   "anonymous stale snapshots preserve only the four native calls");
  File.WriteAllText(file,start+Native(1,1,1)+Counter(2,U(2),"",U(1))+Native(3,3,5));
  rows=Rows(new Meter(home,cache));
  Need(rows.Select(r=>(int)r[6]).SequenceEqual(new[]{110,110,330}),"an equal-cost legacy call filling a cumulative gap is retained");
  File.WriteAllText(file,start+Native(1,1,1)+Call("a","second",2)+Counter(2,U(3),"a",U(1)).Replace(".0000000Z",".0010000Z"));
  rows=Rows(new Meter(home,cache));
  Need(rows.Count==3&&rows.Sum(r=>(int)r[6])==330,"projected cumulative distinguishes two equal amounts one millisecond apart");
 }
 public static void Main(){
  var home=Path.Combine(Environment.CurrentDirectory,"work","fixtures",Guid.NewGuid().ToString("N"));
  var ses=Path.Combine(home,"sessions");Directory.CreateDirectory(ses);
  string f=Path.Combine(ses,"base.jsonl");
  var m=new Meter(home,Path.Combine(home,"index"));
  Need(Rows(m).Count==0,"empty directory");
  string header=E("session_meta",new{id="testthread"},0)+E("turn_context",new{model="demo"},0);
  string a=R(1,"a");
  File.WriteAllText(f,header+a.Substring(0,a.Length-4));
  Need(Rows(m).Count==0,"incomplete JSON record");
  File.AppendAllText(f,a.Substring(a.Length-4)+L(1,1)+L(1,1));
  Need(Rows(m).Count==1,"appended fragment + legacy overlap");
  File.AppendAllText(f,R(2,"b")+R(2,"b")+L(2,3));
  var rows=Rows(m);
  Need(rows.Count==2&&rows.Sum(x=>(int)x[6])==330,"response id and event de-duplication");
  Need(rows.Sum(x=>(int)x[2])==300&&rows.Sum(x=>(int)x[3])==210&&rows.Sum(x=>(int)x[4])==30&&rows.Sum(x=>(int)x[5])==9,"cached and reasoning subsets");
  string archive=Path.Combine(home,"archived_sessions");Directory.CreateDirectory(archive);
  File.WriteAllText(Path.Combine(archive,"part.jsonl"),header+R(2,"b")+R(3,"c"));
  Need(Rows(m).Count==3,"split session with duplicate response across files");
  File.WriteAllText(f,header+L(4,4)+L(4,4)+L(5,9));
  rows=Rows(m);Need(rows.Count==4&&rows.Sum(x=>(int)x[6])==1540,"truncate and restart, legacy duplicate");
  File.AppendAllText(f,E("event_msg",new{type="token_count",info=new{total_token_usage=U(15)}},6));
  rows=Rows(m);Need(rows.Count==5&&rows.Sum(x=>(int)x[6])==2200,"cumulative-only delta");
  File.AppendAllText(f,E("event_msg",new{type="token_count",info=new{total_token_usage=U(1)}},7));
  rows=Rows(m);Need(rows.Count==6&&rows.Sum(x=>(int)x[6])==2310,"cumulative count reset");
  File.AppendAllText(f,E("event_msg",new{type="token_count",info=new{total_token_usage=new{total_tokens=50},last_token_usage=new{total_tokens=50}}},8).TrimEnd());
  rows=Rows(m);Need(rows.Count==7&&rows.Sum(x=>(int)x[6])==2360,"total-only entry without newline");
  Need(m.Scan(null,false)==null,"idle cache hit");
  Timing(Path.Combine(home,"timing"));
  Reconciliation(Path.Combine(home,"merge"));
  Boundaries(Path.Combine(home,"boundaries"));
  CacheTests.Run(Path.Combine(home,"cache"));
  EdgeCases(Path.Combine(home,"edges"));
  DelayedSnapshots(Path.Combine(home,"delayed"));
 }
}
