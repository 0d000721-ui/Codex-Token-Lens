using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Runtime.InteropServices;
using TokenLens;
using Obj=System.Collections.Generic.Dictionary<string,object>;

static class CacheTests {
    [DllImport("libzstd.dll",CallingConvention=CallingConvention.Cdecl)]
    static extern UIntPtr ZSTD_compress(byte[] dst,UIntPtr cap,byte[] src,UIntPtr size,int level);
    static byte[] Zip(string log){
        var src=Encoding.UTF8.GetBytes(log);
        var dst=new byte[src.Length*2+1024];
        return dst.Take((int)ZSTD_compress(dst,(UIntPtr)dst.Length,src,(UIntPtr)src.Length,1).ToUInt32()).ToArray();
    }
    static string E(string type,object payload,int seconds){
        return Data.Json().Serialize(new{timestamp=new DateTime(2026,1,2,14,59,56,DateTimeKind.Utc).AddSeconds(seconds).ToString("o"),type=type,payload=payload})+"\n";
    }
    static string R(int n){
        return E("token_usage_record",new{response_id="r"+n,thread_id="sample",usage=new{total_tokens=100*n}},n);
    }
    static object[][] Read(Meter m,bool force,params int[] expected){
        string text=m.Scan(null,force);
        if(text==null||m.Errors!=0||m.Malformed!=0)throw new Exception("Missing or failed refresh");
        var groups=(object[])((Obj)Data.Json().DeserializeObject(text))["groups"];
        var rows=groups.Cast<Obj>().SelectMany(g=>(object[])g["rows"]).Cast<object[]>().ToArray();
        if(!rows.Select(row=>(int)row[6]).SequenceEqual(expected))throw new Exception("Stale cache, expected "+String.Join(",",expected));
        return rows;
    }
    public static void Run(string home){
        string dir=Directory.CreateDirectory(Path.Combine(home,"sessions")).FullName;
        string file=Path.Combine(dir,"live.jsonl"),cache=Path.Combine(home,"index");
        string header=E("session_meta",new{id="sample"},0);
        var m=new Meter(home,cache);
        File.WriteAllText(file,header+R(1));
        Read(m,true,100);
        File.WriteAllText(file+".new",header+R(2)+R(3));
        File.Replace(file+".new",file,null);
        Read(m,false,200,300);
        File.WriteAllText(file,header+R(4)+R(5)+R(6));
        Read(m,false,400,500,600);
        var stamp=File.GetLastWriteTimeUtc(file);
        File.WriteAllText(file,header+R(1)+R(2)+R(3));
        File.SetLastWriteTimeUtc(file,stamp);
        Read(m,false,100,200,300);
        File.AppendAllText(file,R(4).Substring(0,80));
        Read(m,false,100,200,300);
        File.AppendAllText(file,R(4).Substring(80));
        Read(m,false,100,200,300,400);
        Read(m,true,100,200,300,400);
        if(m.Scan(null,false)!=null)throw new Exception("Expected idle scan");
        string archive=Path.Combine(dir,"archive.jsonl.zst");
        File.Delete(file);
        var first=Zip(header+R(1));
        File.WriteAllBytes(archive,first);
        Read(m,false,100);
        stamp=File.GetLastWriteTimeUtc(archive);
        int replacement=Enumerable.Range(2,8).First(n=>Zip(header+R(n)).Length==first.Length);
        File.WriteAllBytes(archive,Zip(header+R(replacement)));
        File.SetLastWriteTimeUtc(archive,stamp);
        Read(new Meter(home,cache),true,100*replacement);
        Read(m,false,100*replacement);
        Read(m,true,100*replacement);
        if(m.Scan(null,false)!=null)throw new Exception("Expected idle archive scan");
        string start=header+E("event_msg",new{type="task_started",turn_id="turn"},0);
        string tool=E("response_item",new{type="function_call_output",turn_id="turn",output=new string('x',5000000)+"}}"},4);
        File.WriteAllText(file,header+E("token_usage_record",new{thread_id="sample",turn_id="turn",response_id="reply",usage=new{total_tokens=100,output_tokens=10}},5));
        File.WriteAllBytes(archive,Zip(start+tool.Substring(0,tool.Length-4)));
        if((int)Read(m,false,100)[0][9]!=5000)throw new Exception("Truncated output mistaken for a completed tool");
        File.WriteAllBytes(archive,Zip(start+tool.TrimEnd()));
        if((int)Read(m,false,100)[0][9]!=1000||(int)Read(new Meter(home,cache),true,100)[0][9]!=1000)
            throw new Exception("Missing tool timing without final newline");
        Console.WriteLine("ok - rotation, append, same-stamp rewrite, warm archive and unterminated tool timing");
    }
}
