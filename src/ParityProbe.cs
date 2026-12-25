using System;
using System.IO;
using System.Text;
using TokenLens;

class ParityProbe {
    public static void Main(string[] names) {
        Console.OutputEncoding = new UTF8Encoding(false);
        foreach (string name in names) {
            string home = Path.GetFullPath(name);
            string cache = Path.Combine(home, "index");
            var meter = new Meter(home, cache);
            string first = meter.Scan(null, false);
            foreach (string tail in Directory.GetFiles(home, "*.jsonl.append", SearchOption.AllDirectories)) {
                File.AppendAllText(Path.ChangeExtension(tail, null), File.ReadAllText(tail));
                first = meter.Scan(null, false);
            }
            string reopened = new Meter(home, cache).Scan(null, false);
            string refreshed = meter.Scan(null, true);
            if (first != reopened || first != refreshed)
                throw new Exception(name + " differs after reopening or refreshing");
            Console.WriteLine(first);
        }
    }
}
