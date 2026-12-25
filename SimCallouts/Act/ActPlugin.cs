using System;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Advanced_Combat_Tracker;

namespace SimCallouts
{
    // Receives the game plugin's lines and hands them to this ACT's OverlayPlugin.
    public sealed class ActPlugin : IActPluginV1
    {
        private readonly LineInjector injector = new LineInjector();
        private UdpClient socket;
        private Thread worker;
        private System.Windows.Forms.Timer refresh;
        private Label status;
        private Label details;
        private long received;
        private long delivered;
        private volatile bool stopping;

        public void InitPlugin(TabPage pluginScreenSpace, Label pluginStatusText)
        {
            status = pluginStatusText;
            pluginScreenSpace.Text = "SimCallouts";
            details = new Label { Dock = DockStyle.Fill, Padding = new Padding(12) };
            pluginScreenSpace.Controls.Add(details);
            try
            {
                Start();
            }
            catch (SocketException e)
            {
                status.Text = "Could not start: port " + Wire.Port + " is taken (" + e.Message + ")";
                details.Text = status.Text;
                return;
            }
            refresh = new System.Windows.Forms.Timer { Interval = 1000 };
            refresh.Tick += (_, __) => ShowState();
            refresh.Start();
            ShowState();
        }

        public void DeInitPlugin()
        {
            if (refresh != null) refresh.Dispose();
            Stop();
            if (status != null) status.Text = "Stopped";
        }

        public void Start()
        {
            stopping = false;
            socket = new UdpClient(new IPEndPoint(IPAddress.Loopback, Wire.Port));
            worker = new Thread(Receive) { IsBackground = true, Name = "SimCallouts" };
            worker.Start();
        }

        public void Stop()
        {
            stopping = true;
            if (socket != null) socket.Close();
            if (worker != null) worker.Join(2000);
        }

        private void Receive()
        {
            var from = new IPEndPoint(IPAddress.Any, 0);
            while (!stopping)
            {
                try
                {
                    var text = Encoding.UTF8.GetString(socket.Receive(ref from));
                    if (!text.StartsWith(Wire.Prefix, StringComparison.Ordinal)) continue;
                    Interlocked.Increment(ref received);
                    if (injector.Deliver(text.Substring(Wire.Prefix.Length))) Interlocked.Increment(ref delivered);
                }
                catch (SocketException)
                {
                    if (!stopping) Thread.Sleep(100);
                }
                catch (ObjectDisposedException)
                {
                    return;
                }
            }
        }

        private void ShowState()
        {
            status.Text = "Waiting for a simulation. Lines received: " + Interlocked.Read(ref received);
            details.Text = "Lines received from the game: " + Interlocked.Read(ref received)
                           + "\r\nLines passed to cactbot: " + Interlocked.Read(ref delivered)
                           + (injector.LastError.Length > 0 ? "\r\nProblem: " + injector.LastError : "")
                           + "\r\n\r\nReceived but not passed on: check that OverlayPlugin is enabled in ACT.";
        }
    }
}
