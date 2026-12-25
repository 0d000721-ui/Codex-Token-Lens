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
  Need(currentFormat>6&&(bool)rows[0][10],"missing model has a translation flag");
  Array.Copy(BitConverter.GetBytes(6),bytes,4);File.WriteAllBytes(bin,bytes);
  var rebuilt=Group(new Meter(home,cache));
  Need((int)TurnRow(rebuilt,"a")[7]==22&&BitConverter.ToInt32(File.ReadAllBytes(bin),0)==currentFormat&&
       Data.Json().Serialize(group)==Data.Json().Serialize(rebuilt),"rebuild v6 index with metadata and timing intact");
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
 }
}
