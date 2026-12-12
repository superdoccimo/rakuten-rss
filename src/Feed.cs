using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Windows.Forms;

namespace SakuraRss
{
    // DDE calls can block while a peer answers. Keep the whole conversation on
    // one dedicated STA. The GUI samples at most one value per field per drain.
    public sealed class Feed : IDisposable
    {
        const string Price = "現在値";
        const int TimeoutMs = 500;
        readonly string topic, service;
        readonly object gate = new object();
        readonly Dictionary<string, string> pending = new Dictionary<string, string>();
        readonly Dictionary<string, string> fields = new Dictionary<string, string>();
        readonly List<string> poll = new List<string>();
        volatile bool cancelled;
        volatile bool tapeRequested;
        volatile string tapeStatus = "取得中";
        volatile string status = "旧RSS に接続中";
        volatile int state; // 0 opening, 1 connected, 2 ended

        public Feed(string topic, string service)
        {
            this.topic = topic;
            this.service = service;
            var thread = new Thread(Run) { IsBackground = true, Name = "Sakura RSS DDE" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }

        public string Status { get { return cancelled ? "停止" : status; } }
        public bool Ended { get { return cancelled || state == 2; } }
        public bool Connected { get { return !cancelled && state == 1; } }
        public void RequestTape() { tapeRequested = true; }
        public string TapeStatus { get { return tapeStatus; } }

        void Accept(string source, string item, string value)
        {
            string key;
            if (cancelled || state == 2 || source != topic || !fields.TryGetValue(item, out key)) return;
            lock (gate)
                if (!cancelled) pending[key] = value;
        }

        public void Drain(QuoteBook book)
        {
            if (book == null) throw new ArgumentNullException("book");
            if (!String.Equals(book.Symbol, topic, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("受信銘柄と表示銘柄が異なります。", "book");
            lock (gate)
            {
                if (cancelled || pending.Count == 0) return;
                foreach (var pair in pending) book.Set(pair.Key, pair.Value);
                pending.Clear();
            }
            book.Flush();
        }

        // A peer may offer either a snapshot, an advise loop, or both.
        bool Watch(DdeClient client, string key, params string[] names)
        {
            foreach (string item in names)
            {
                if (Ended) break;
                fields[item] = key;
                bool snapshot = false;
                try
                {
                    Accept(topic, item, client.Request(topic, item, TimeoutMs));
                    snapshot = true;
                }
                catch (InvalidOperationException) { }
                catch (TimeoutException) { }
                if (Ended) break;
                try
                {
                    client.Subscribe(topic, item, TimeoutMs);
                    return true;
                }
                catch (InvalidOperationException) { }
                catch (TimeoutException) { }
                if (snapshot)
                {
                    // Names are static. Only poll changing fields without an advise loop.
                    if (key != "銘柄名称") poll.Add(item);
                    return true;
                }
                fields.Remove(item);
            }
            return false;
        }

        void End(string reason)
        {
            if (Ended) return;
            status = reason;
            state = 2;
        }

        void Run()
        {
            try
            {
                if (cancelled) return;
                using (var client = new DdeClient(service))
                using (var timer = new System.Windows.Forms.Timer { Interval = 100 })
                {
                    client.Updated += Accept;
                    client.Disconnected += delegate { End("旧RSS 切断・再接続してください"); };
                    if (!Watch(client, Price, Price))
                    {
                        End("接続失敗・旧RSS 起動と銘柄を確認");
                        return;
                    }
                    int missing = 0;
                    if (!Watch(client, "出来高", "出来高")) missing++;
                    if (!Watch(client, "現在値詳細時刻", "現在値詳細時刻", "現在値時刻")) missing++;
                    if (!Watch(client, "銘柄名称", "銘柄名称")) missing++;
                    if (!Watch(client, "最良買気配値", "最良買気配値", "最良買気配値１")) missing++;
                    if (!Watch(client, "最良売気配値", "最良売気配値", "最良売気配値１")) missing++;
                    if (Ended) return;
                    status = "旧RSS 接続中" + (poll.Count > 0 ? "・定期取得" : "・購読") +
                        (missing > 0 ? "・一部未対応" : "");
                    state = 1;

                    var clock = Stopwatch.StartNew();
                    int tapeIndex = 0, tapeFields = 0;
                    int failures = 0;
                    timer.Tick += delegate
                    {
                        if (Ended) { Application.ExitThread(); return; }
                        if (tapeRequested && tapeIndex < 8)
                        {
                            timer.Stop();
                            string name = "歩み" + "１２３４"[tapeIndex / 2] +
                                (tapeIndex % 2 == 0 ? "" : "詳細時刻");
                            if (Watch(client, name, name)) tapeFields++;
                            if (++tapeIndex == 8)
                                tapeStatus = tapeFields == 8 ? "取得中の4枠" :
                                    tapeFields == 0 ? "未対応または未配信" : "一部の項目のみ";
                            if (Ended) Application.ExitThread();
                            else timer.Start();
                            return;
                        }
                        if (poll.Count == 0 || clock.ElapsedMilliseconds < 1000) return;
                        // No nested timer while a synchronous transaction pumps DDE.
                        timer.Stop();
                        foreach (string item in poll)
                        {
                            if (Ended) break;
                            try
                            {
                                Accept(topic, item, client.Request(topic, item, TimeoutMs));
                                if (item == Price) failures = 0;
                                continue;
                            }
                            catch (Exception)
                            {
                                if (item == Price && ++failures >= 3) End("現在値の取得が途切れました");
                                else if (item != Price) Accept(topic, item, "");
                            }
                        }
                        clock.Restart();
                        if (Ended) Application.ExitThread();
                        else timer.Start();
                    };
                    timer.Start();
                    Application.Run();
                }
                End("旧RSS 受信終了");
            }
            catch (TimeoutException) { End("旧RSS 応答待ち時間を超過"); }
            catch (Exception) { End("接続失敗・旧RSS 起動と銘柄を確認"); }
        }

        public void Dispose()
        {
            // Do not block the UI thread on a slow or hung DDE peer.
            cancelled = true;
            lock (gate) pending.Clear();
        }
    }
}
