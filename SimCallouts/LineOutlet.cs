using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace SimCallouts;

// Delivers lines off the game's thread, in order: to IINACT inside the game, and to the SimCallouts
// ACT plugin over the loopback interface (sent blind; nobody listening is fine).
public sealed class LineOutlet : IDisposable
{
    private const int RecentCount = 200;

    private readonly BlockingCollection<string> queue = new(10_000);
    private readonly LineInjector iinact = new();
    private readonly UdpClient udp = new(AddressFamily.InterNetwork);
    private readonly IPEndPoint act = new(IPAddress.Loopback, Wire.Port);
    private readonly Thread worker;
    private readonly Queue<string> recent = new();

    public bool IinactConnected { get; private set; }
    public string IinactError { get; private set; } = "";
    public long Sent { get; private set; }

    public LineOutlet()
    {
        worker = new Thread(Run) { IsBackground = true, Name = "SimCallouts" };
        worker.Start();
    }

    public void Write(string line) => queue.TryAdd(line);

    public string RecentLines()
    {
        lock (recent) return string.Join(Environment.NewLine, recent);
    }

    private void Run()
    {
        while (!queue.IsCompleted)
        {
            // The timeout keeps the shown connection state current between lines.
            if (queue.TryTake(out var line, 1000)) Deliver(line);
            else iinact.Refresh();
            IinactConnected = iinact.Connected;
            IinactError = iinact.LastError;
        }
    }

    private void Deliver(string line)
    {
        iinact.Deliver(line);
        try
        {
            var bytes = Encoding.UTF8.GetBytes(Wire.Prefix + line);
            udp.Send(bytes, bytes.Length, act);
        }
        catch (SocketException) { }
        Sent++;
        lock (recent)
        {
            recent.Enqueue(line);
            if (recent.Count > RecentCount) recent.Dequeue();
        }
    }

    public void Dispose()
    {
        queue.CompleteAdding();
        worker.Join(2000);
        udp.Dispose();
        iinact.Forget();
    }
}
