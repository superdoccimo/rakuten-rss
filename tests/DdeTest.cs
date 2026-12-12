// Synthetic legacy RSS peer for Windows DDEML. Never registers the real RSS name.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

namespace SakuraRss
{
    public static class DdeTest
    {
        [STAThread]
        public static int Main(string[] args)
        {
            try
            {
                if (args.Length >= 2 && args[0] == "--server" &&
                    Regex.IsMatch(args[1], @"\ASakuraTest[A-Za-z0-9]{1,48}\z") &&
                    (args.Length == 2 || (args.Length == 3 && args[2] == "--pipe")))
                {
                    new MockServer().Run(args[1], args.Length == 3);
                    return 0;
                }
#if !MOCK_ONLY
                if (args.Length == 0 || (args.Length == 2 && args[0] == "--peer"))
                {
                    RunTests(args.Length == 0 ? Application.ExecutablePath : args[1]);
                    return 0;
                }
#endif
                Console.Error.WriteLine("Expected --server SakuraTest<id> or test mode [--peer path-to-test-exe]");
                return 2;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                return 1;
            }
        }

#if !MOCK_ONLY
        private static void Check(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(message);
        }

        // Test-only message pump so the client can receive DDE callbacks and posted events.
        private static void Await(Func<bool> ready, string operation)
        {
            var timer = Stopwatch.StartNew();
            while (!ready())
            {
                if (timer.ElapsedMilliseconds > 8000) throw new TimeoutException(operation);
                Application.DoEvents();
                Thread.Sleep(10);
            }
        }

        private static void WithPeer(string exe, string name, Action test)
        {
            var info = new ProcessStartInfo(exe, "--server " + name + " --pipe")
            {
                UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
                RedirectStandardInput = true, RedirectStandardOutput = true
            };
            using (Process server = Process.Start(info))
            {
                try
                {
                    var line = server.StandardOutput.ReadLineAsync();
                    Await(() => line.IsCompleted, "server start");
                    Check(line.Result == "READY 32" || line.Result == "READY 64", "server failed to start");
                    Console.WriteLine("client x{0}, peer x{1}", IntPtr.Size * 8, line.Result.Substring(6));
                    test();
                }
                finally
                {
                    server.StandardInput.Close();
                    try { Await(() => server.HasExited, "server stop"); }
                    finally { if (!server.HasExited) server.Kill(); }
                }
                Check(server.ExitCode == 0, "server failed");
            }
        }

        private static void RunTests(string exe)
        {
            string name = "SakuraTest" + Guid.NewGuid().ToString("N");
            const string first = "7203.T", second = "6758.T";
            using (var client = new DdeClient(name))
            {
                int price = 0, volume = 0, other = 0, errors = 0;
                var lost = new List<string>();
                var values = new HashSet<string>();
                client.Disconnected += lost.Add;
                client.Updated += (topic, item, value) =>
                {
                    int number;
                    if (!Int32.TryParse(value, out number) || number < 1) errors++;
                    else if (topic == first && item == "現在値" && values.Add(value)) price++;
                    else if (topic == second && item == "出来高" && number % 100 == 0) volume++;
                    else errors++;
                };
                WithPeer(exe, name, delegate
                {
                    Check(client.Request(first, "銘柄名称", 2000) == "架空自動車", "first CP932 name");
                    Check(client.Request(second, "銘柄名称", 2000) == "架空電機", "second CP932 name");
                    bool refused = false;
                    try { client.Request(first, "未定義", 2000); }
                    catch (InvalidOperationException) { refused = true; }
                    Check(refused, "unknown item accepted");
                    client.Subscribe(first, "現在値", 2000);
                    client.Subscribe(first, "現在値", 2000); // idempotent
                    client.Subscribe(second, "出来高", 2000);
                    using (var observer = new DdeClient(name))
                    {
                        observer.Updated += (topic, item, value) => { if (topic == first && item == "現在値") other++; };
                        observer.Subscribe(first, "現在値", 2000);
                        Await(() => price >= 3 && volume >= 3 && other >= 3, "two observers");
                    }
                    int previous = price, closed = other;
                    Await(() => price >= previous + 2, "surviving observer");
                    Check(other == closed, "update after disposal");
                    Check(errors == 0, "unexpected update");
                });
                Await(() => lost.Contains(first) && lost.Contains(second), "disconnect");
                Check(lost.Count == 2, "duplicate disconnect");
                values.Clear();
                int before = price;
                WithPeer(exe, name, delegate
                {
                    Check(client.Request(first, "銘柄名称", 2000) == "架空自動車", "reconnect request");
                    client.Subscribe(first, "現在値", 2000);
                    Await(() => price >= before + 3, "resubscribe");
                    Check(errors == 0, "unexpected update after reconnect");
                });
                Await(() => lost.Count >= 3, "second disconnect");
                Check(lost.Count == 3 && lost[2] == first, "stale disconnect");
            }
            Console.WriteLine("PASS synthetic DDE: CP932, unknown item, two topics, dual subscription, dispose, restart");
        }
#endif

        private sealed class MockServer
        {
            private const int CP_WINUNICODE = 1200;
            private const uint CF_TEXT = 1, DNS_REGISTER = 1, DNS_UNREGISTER = 2;
            private const uint CBF_FAIL_EXECUTES = 0x8000, CBF_FAIL_POKES = 0x10000;
            private static readonly string[] Topics = { "7203.T", "6758.T" };
            private static readonly string[] Items = {
                "現在値", "出来高", "現在値詳細時刻", "銘柄名称", "最良買気配値", "最良売気配値",
                "歩み１", "歩み２", "歩み３", "歩み４",
                "歩み１詳細時刻", "歩み２詳細時刻", "歩み３詳細時刻", "歩み４詳細時刻"
            };
            private readonly Dictionary<string, IntPtr> handles = new Dictionary<string, IntPtr>();
            private readonly Encoding text = Encoding.GetEncoding(932);
            private uint id;
            private int tick;
            private volatile bool stopping;
            private string name;
            private Callback callback;
            private Exception error;

            public void Run(string service, bool pipe)
            {
                name = service;
                callback = Respond;
                uint status = DdeInitializeW(ref id, callback, CBF_FAIL_EXECUTES | CBF_FAIL_POKES, 0);
                if (status != 0) throw new Exception("DdeInitialize: " + status);
                try
                {
                    RegisterString(service);
                    foreach (string s in Topics) RegisterString(s);
                    foreach (string s in Items) RegisterString(s);
                    if (DdeNameService(id, handles[name], IntPtr.Zero, DNS_REGISTER) == IntPtr.Zero)
                        throw new Exception("DDE test registration failed");
                    // The parent owns the pipe. EOF also closes an orphaned peer.
                    if (pipe) ThreadPool.QueueUserWorkItem(delegate { Console.ReadLine(); stopping = true; });
                    using (var timer = new System.Windows.Forms.Timer { Interval = 150 })
                    {
                        timer.Tick += delegate
                        {
                            if (stopping || error != null) { Application.ExitThread(); return; }
                            tick++;
                            foreach (string topic in Topics)
                                foreach (string item in Items)
                                    if (item != "銘柄名称") DdePostAdvise(id, handles[topic], handles[item]);
                        };
                        timer.Start();
                        Console.WriteLine("READY " + (IntPtr.Size * 8));
                        Console.Out.Flush();
                        Application.Run();
                    }
                }
                finally
                {
                    DdeNameService(id, IntPtr.Zero, IntPtr.Zero, DNS_UNREGISTER);
                    foreach (IntPtr h in handles.Values) DdeFreeStringHandle(id, h);
                    DdeUninitialize(id);
                    GC.KeepAlive(callback);
                }
                if (error != null) throw error;
            }

            private void RegisterString(string value)
            {
                IntPtr handle = DdeCreateStringHandleW(id, value, CP_WINUNICODE);
                if (handle == IntPtr.Zero) throw new Exception("DDE test string creation failed");
                handles.Add(value, handle);
            }

            private string ReadString(IntPtr handle)
            {
                var buffer = new StringBuilder(256);
                DdeQueryStringW(id, handle, buffer, buffer.Capacity, CP_WINUNICODE);
                return buffer.ToString();
            }

            private IntPtr Respond(uint type, uint format, IntPtr conversation, IntPtr topicHandle,
                IntPtr itemHandle, IntPtr data, UIntPtr arg1, UIntPtr arg2)
            {
                try
                {
                    // Strip DDE class and flags. All non-read transactions are refused.
                    uint kind = type & 0xf0;
                    if (kind != 0x60 && kind != 0x30 && kind != 0xb0 && kind != 0x20)
                        return IntPtr.Zero;
                    string topic = ReadString(topicHandle).ToUpperInvariant();
                    if (Array.IndexOf(Topics, topic) < 0) return IntPtr.Zero;
                    string item = ReadString(itemHandle);
                    if (kind == 0x60) // CONNECT: itemHandle carries the service name.
                        return String.Equals(item, name, StringComparison.OrdinalIgnoreCase) ? new IntPtr(1) : IntPtr.Zero;
                    if (format != CF_TEXT || Array.IndexOf(Items, item) < 0) return IntPtr.Zero;
                    if (kind == 0x30) return new IntPtr(1); // ADVSTART
                    // REQUEST and ADVREQ return a new handle owned by DDEML.
                    byte[] bytes = text.GetBytes(Value(topic, item) + "\0");
                    return DdeCreateDataHandle(id, bytes, (uint)bytes.Length, 0, itemHandle, CF_TEXT, 0);
                }
                catch (Exception ex)
                {
                    error = ex;
                    return IntPtr.Zero;
                }
            }

            private string Value(string topic, string item)
            {
                int price = (topic == Topics[0] ? 1000 : 2000) + tick;
                if (item.StartsWith("歩み", StringComparison.Ordinal))
                {
                    int offset = item[2] - '１';
                    return item.Length == 3 ? (price - offset).ToString(CultureInfo.InvariantCulture)
                        : new DateTime(2000, 1, 1, 9, 0, 0).AddSeconds(tick - offset).ToString("HH:mm:ss", CultureInfo.InvariantCulture);
                }
                switch (item)
                {
                    case "銘柄名称": return topic == Topics[0] ? "架空自動車" : "架空電機";
                    case "現在値詳細時刻": return new DateTime(2000, 1, 1, 9, 0, 0).AddSeconds(tick)
                        .ToString("HH:mm:ss", CultureInfo.InvariantCulture);
                    case "出来高": return (tick * 100).ToString(CultureInfo.InvariantCulture);
                    case "最良買気配値": return (price - 1).ToString(CultureInfo.InvariantCulture);
                    case "最良売気配値": return (price + 1).ToString(CultureInfo.InvariantCulture);
                    default: return price.ToString(CultureInfo.InvariantCulture);
                }
            }

            private delegate IntPtr Callback(uint type, uint fmt, IntPtr conv, IntPtr topic,
                IntPtr item, IntPtr data, UIntPtr arg1, UIntPtr arg2);
            [DllImport("user32.dll", ExactSpelling = true)]
            private static extern uint DdeInitializeW(ref uint id, Callback callback, uint flags, uint reserved);
            [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
            private static extern IntPtr DdeCreateStringHandleW(uint id, string text, int codepage);
            [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
            private static extern uint DdeQueryStringW(uint id, IntPtr h, StringBuilder buffer, int count, int codepage);
            [DllImport("user32.dll")] private static extern IntPtr DdeNameService(uint id, IntPtr service, IntPtr reserved, uint command);
            [DllImport("user32.dll")] private static extern IntPtr DdeCreateDataHandle(uint id, byte[] bytes, uint size, uint offset, IntPtr item, uint format, uint flags);
            [DllImport("user32.dll")] private static extern bool DdePostAdvise(uint id, IntPtr topic, IntPtr item);
            [DllImport("user32.dll")] private static extern bool DdeFreeStringHandle(uint id, IntPtr handle);
            [DllImport("user32.dll")] private static extern bool DdeUninitialize(uint id);
        }
    }
}
