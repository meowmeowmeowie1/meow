using System;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using SimCallouts;

// net10.0: the game plugin with IINACT in the same process. net48: the ACT plugin, fed over the socket.
internal static class Program
{
    private const int LineCount = 2000;

    private static int Main()
    {
        var parser = new CombatParser();
        var overlay = new FFXIVOptionalEventSource();
        var sent = Enumerable.Range(0, LineCount).Select(i => (i % 2 == 0 ? "20" : "263") + "|time|" + i + "|Usurper ❘ of Frost|hash").ToArray();
#if NET48
        var act = new ActPlugin();
        act.Start();
        using (var game = new UdpClient())
        {
            var to = new IPEndPoint(IPAddress.Loopback, Wire.Port);
            var noise = Encoding.UTF8.GetBytes("20|not|ours");
            game.Send(noise, noise.Length, to);
            for (var i = 0; i < sent.Length; i++)
            {
                var bytes = Encoding.UTF8.GetBytes(Wire.Prefix + sent[i]);
                game.Send(bytes, bytes.Length, to);
                if (i % 50 == 49) Thread.Sleep(5);
            }
        }
#else
        var outlet = new SimCallouts.LineOutlet();
        foreach (var line in sent) outlet.Write(line);
#endif
        for (var i = 0; i < 100 && Count(overlay) < LineCount; i++) Thread.Sleep(50);
        Thread.Sleep(100);
#if NET48
        act.Stop();
#else
        outlet.Dispose();
#endif
        var ok = Check(overlay.Lines.SequenceEqual(sent), "every line reached the overlays, unchanged and in order (" + overlay.Lines.Count + ")")
                 & Check(overlay.Types.SequenceEqual(sent.Select(LineInjector.TypeOf)), "with its line type")
                 & Check(parser.Seen == 0, "the combat parser got none");
        return ok ? 0 : 1;
    }

    private static int Count(FFXIVOptionalEventSource overlay)
    {
        lock (overlay.Lines) return overlay.Lines.Count;
    }

    private static bool Check(bool ok, string what)
    {
        Console.WriteLine((ok ? "ok   " : "FAIL ") + what);
        return ok;
    }
}
