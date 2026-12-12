using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace SakuraRss
{
    public sealed partial class MainForm
    {
        static void Await(Func<bool> condition, string operation)
        {
            var elapsed = Stopwatch.StartNew();
            while (!condition()) {
                if (elapsed.ElapsedMilliseconds > 10000) throw new TimeoutException(operation);
                Application.DoEvents();
                Thread.Sleep(10);
            }
        }

        void Render(string name, bool save)
        {
            using (var image = new Bitmap(Width, Height)) {
                DrawToBitmap(image, new Rectangle(0, 0, Width, Height));
                if (save) image.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, name + ".png"), ImageFormat.Png);
            }
        }

        internal void ValidateOffline(bool save)
        {
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            Location = new Point(-20000, -20000);
            Opacity = 0;
            Show();
            Application.DoEvents();
            if (!connect.Visible || !inspect.Visible || !symbol.Visible || help.Right > demo.Left)
                throw new InvalidOperationException("toolbar layout");
            if (!simulation || book.Bars.Count < 30 || book.Ticks.Count != 200)
                throw new InvalidOperationException("demo setup");
            Render("demo", save);
            ClientSize = new Size(Px(880), Px(506));
            Render("small", save);
            string service = "SakuraTest" + Guid.NewGuid().ToString("N");
            string peer = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Dde32.exe");
            var info = new ProcessStartInfo(peer, "--server " + service + " --pipe") {
                UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
                CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden
            };
            using (var server = Process.Start(info)) {
                try {
                    var ready = server.StandardOutput.ReadLineAsync();
                    Await(() => ready.IsCompleted, "mock startup");
                    if (ready.Result != "READY 32") throw new InvalidOperationException("peer");
                    StartFeed("7203.T", service);
                    Await(() => book.Ticks.Count >= 2 && feed.Connected, "live board simulation");
                    if (book.Name != "架空自動車" || book.Bid == "" || book.Ask == "" || simulation)
                        throw new InvalidOperationException("wrong book");
                    Render("peer", save);
                    pause.PerformClick();
                    Await(() => nativeTape && !String.IsNullOrEmpty(book.TapeTimes[3]), "four native slots");
                    if (String.IsNullOrEmpty(book.TapePrices[0]) || book.TapePrices[0] == book.TapePrices[3])
                        throw new InvalidOperationException("wrong history slots");
                    Render("tape", save);
                    pause.PerformClick();
                    if (nativeTape) throw new InvalidOperationException("tape toggle");
                }
                finally {
                    server.StandardInput.Close();
                    if (!server.WaitForExit(3000)) server.Kill();
                }
            }
            Await(() => feed == null, "server disconnect");
            if (book.Price != "" || book.Ticks.Count != 0) throw new InvalidOperationException("stale data");
            Render("disconnect", save);
            StartDemo();
            if (book.Symbol != "DEMO") throw new InvalidOperationException("demo reset");
        }
    }

    public static class BoardTest
    {
        [STAThread]
        public static int Main(string[] args)
        {
            try {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                using (var form = new MainForm()) form.ValidateOffline(args.Length == 1 && args[0] == "--screenshots");
                Console.WriteLine("PASS offline form rendering, DDE feed, price clearing, demo reset");
                return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
    }
}
