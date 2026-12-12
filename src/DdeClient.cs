using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace SakuraRss
{
    /// <summary>
    /// Read-only DDEML client. Construct, use and dispose on the same STA thread.
    /// A WinForms message loop on that thread delivers updates and disconnects.
    /// </summary>
    public sealed class DdeClient : IDisposable
    {
        const uint ClientOnly = 0x10, RequestType = 0x20b0, AdvStart = 0x1030;
        const uint AdvData = 0x4010, DisconnectType = 0x80c2, Ack = 0x8000;
        const uint Text = 1, UnicodeText = 13, NotProcessed = 0x4009;
        const int CpWinUnicode = 1200;
        static readonly Encoding Sjis = Encoding.GetEncoding(932,
            EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        static readonly Encoding Wide = new UnicodeEncoding(false, false, true);

        sealed class Conversation
        {
            internal readonly string Topic;
            internal readonly IntPtr Handle;
            internal readonly HashSet<string> Items = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            internal Conversation(string topic, IntPtr handle) { Topic = topic; Handle = handle; }
        }

        readonly Dictionary<string, Conversation> topics =
            new Dictionary<string, Conversation>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<IntPtr, Conversation> handles = new Dictionary<IntPtr, Conversation>();
        readonly Thread owner = Thread.CurrentThread;
        readonly string service;
        readonly Control dispatcher;
        GCHandle callbackRoot;
        uint instance;
        bool closed;

        public event Action<string, string, string> Updated;
        public event Action<string> Disconnected;

        public DdeClient(string service)
        {
            CheckName(service, "service");
            if (!service.Equals("RSS", StringComparison.OrdinalIgnoreCase) &&
                !service.StartsWith("SakuraTest", StringComparison.Ordinal))
                throw new ArgumentException("RSS または試験用 SakuraTest サービスを指定してください。", "service");
            if (owner.GetApartmentState() != ApartmentState.STA)
                throw new InvalidOperationException("DDE には STA スレッドが必要です。");
            this.service = service;
            dispatcher = new Control();
            dispatcher.CreateControl();
            Callback callback = Receive;
            callbackRoot = GCHandle.Alloc(callback);
            try
            {
                uint error = DdeInitializeW(ref instance, callback, ClientOnly, 0);
                if (error != 0) throw Failure("DDE 初期化", error);
            }
            catch
            {
                callbackRoot.Free();
                dispatcher.Dispose();
                throw;
            }
        }

        /// <summary>Fetch the current text. The timeout bounds the transaction after DdeConnect.</summary>
        public string Request(string topic, string item, int timeoutMs)
        {
            return Transact(topic, item, timeoutMs, RequestType);
        }

        /// <summary>Start a hot advise loop once per topic and item. Dispose closes all loops.</summary>
        public void Subscribe(string topic, string item, int timeoutMs)
        {
            Transact(topic, item, timeoutMs, AdvStart);
        }

        static void CheckName(string name, string parameter)
        {
            if (String.IsNullOrWhiteSpace(name) || name.Length > 255 || name.IndexOf('\0') >= 0)
                throw new ArgumentException("DDE 名が無効です。", parameter);
        }

        void CheckThread()
        {
            if (Thread.CurrentThread != owner)
                throw new InvalidOperationException("DDE の作成元スレッドで操作してください。");
        }

        static Exception Failure(string operation, uint error)
        {
            string message = operation + "に失敗しました (DDE 0x" + error.ToString("X4") + ")。";
            if (error == 0x4000 || error == 0x4002)
                return new TimeoutException(message);
            return new InvalidOperationException(message);
        }

        IntPtr Name(string value)
        {
            IntPtr h = DdeCreateStringHandleW(instance, value, CpWinUnicode);
            if (h == IntPtr.Zero) throw Failure("DDE 名の登録", DdeGetLastError(instance));
            return h;
        }

        Conversation Connect(string topic)
        {
            Conversation conv;
            if (topics.TryGetValue(topic, out conv)) return conv;
            IntPtr svc = Name(service), key = IntPtr.Zero;
            try
            {
                key = Name(topic);
                IntPtr handle = DdeConnect(instance, svc, key, IntPtr.Zero);
                if (handle == IntPtr.Zero) throw Failure("DDE 接続", DdeGetLastError(instance));
                conv = new Conversation(topic, handle);
                handles.Add(handle, conv);
                topics.Add(topic, conv);
                return conv;
            }
            finally
            {
                if (key != IntPtr.Zero) DdeFreeStringHandle(instance, key);
                DdeFreeStringHandle(instance, svc);
            }
        }

        string Transact(string topic, string item, int timeoutMs, uint operation)
        {
            CheckThread();
            if (closed) throw new ObjectDisposedException("DdeClient");
            CheckName(topic, "topic");
            CheckName(item, "item");
            if (timeoutMs < 1) throw new ArgumentOutOfRangeException("timeoutMs");
            Conversation conv = Connect(topic);
            if (operation == AdvStart && conv.Items.Contains(item)) return null;
            IntPtr key = Name(item);
            try
            {
                if (operation == AdvStart) conv.Items.Add(item);
                Stopwatch elapsed = Stopwatch.StartNew();
                // Classic RSS returns CF_TEXT in CP932. Try UTF-16 only on explicit refusal.
                uint format = Text;
                while (true)
                {
                    long remaining = timeoutMs - elapsed.ElapsedMilliseconds;
                    if (remaining <= 0) throw new TimeoutException("DDE 応答待ち時間を超過しました。");
                    IntPtr data = DdeClientTransaction(IntPtr.Zero, 0, conv.Handle, key, format,
                        operation, (uint)remaining, IntPtr.Zero);
                    if (data != IntPtr.Zero)
                    {
                        // ADVSTART returns a success flag. Only REQUEST returns an owned HDDEDATA.
                        if (operation == AdvStart) return null;
                        try { return Read(data, format); }
                        finally { DdeFreeDataHandle(data); }
                    }
                    uint error = DdeGetLastError(instance);
                    if (format != Text || error != NotProcessed || !handles.ContainsKey(conv.Handle))
                        throw Failure(operation == AdvStart ? "DDE 購読" : "DDE 取得", error);
                    format = UnicodeText;
                }
            }
            catch
            {
                if (operation == AdvStart) conv.Items.Remove(item);
                throw;
            }
            finally { DdeFreeStringHandle(instance, key); }
        }

        static string Read(IntPtr data, uint format)
        {
            uint length = DdeGetData(data, null, 0, 0);
            if (length == 0 || length > 65536 || (format == UnicodeText && length % 2 != 0))
                throw new InvalidDataException("DDE 応答の長さが無効です。");
            byte[] bytes = new byte[length];
            if (DdeGetData(data, bytes, length, 0) != length)
                throw new InvalidDataException("DDE 応答が不完全です。");
            int step = format == UnicodeText ? 2 : 1, count = 0;
            while (count < bytes.Length &&
                (bytes[count] != 0 || (step == 2 && bytes[count + 1] != 0))) count += step;
            return (format == UnicodeText ? Wide : Sjis).GetString(bytes, 0, count).TrimEnd('\r', '\n');
        }

        // DDEML owns the callback's string and data handles. Copy the data here,
        // then invoke application code outside the native callback to avoid re-entry.
        IntPtr Receive(uint type, uint format, IntPtr handle, IntPtr topicKey,
            IntPtr itemKey, IntPtr data, UIntPtr arg1, UIntPtr arg2)
        {
            try
            {
                Conversation conv;
                if (closed || !handles.TryGetValue(handle, out conv)) return IntPtr.Zero;
                if (type == DisconnectType)
                {
                    handles.Remove(handle);
                    topics.Remove(conv.Topic);
                    dispatcher.BeginInvoke((Action)delegate {
                        var callback = Disconnected;
                        if (!closed && callback != null && !topics.ContainsKey(conv.Topic)) callback(conv.Topic);
                    });
                }
                else if ((type & 0xfff0) == AdvData && data != IntPtr.Zero &&
                    (format == Text || format == UnicodeText))
                {
                    StringBuilder name = new StringBuilder(256);
                    if (DdeQueryStringW(instance, itemKey, name, 256, CpWinUnicode) == 0) return IntPtr.Zero;
                    string item = name.ToString();
                    if (!conv.Items.Contains(item)) return IntPtr.Zero;
                    string value = Read(data, format);
                    dispatcher.BeginInvoke((Action)delegate {
                        Conversation current;
                        var callback = Updated;
                        if (!closed && callback != null && handles.TryGetValue(handle, out current) &&
                            current == conv && conv.Items.Contains(item)) callback(conv.Topic, item, value);
                    });
                    return new IntPtr(Ack);
                }
            }
            catch (Exception) { return IntPtr.Zero; } // Never unwind through USER32.
            return IntPtr.Zero;
        }

        public void Dispose()
        {
            CheckThread();
            if (closed) return;
            closed = true;
            foreach (IntPtr handle in handles.Keys) DdeDisconnect(handle);
            handles.Clear();
            topics.Clear();
            DdeUninitialize(instance);
            callbackRoot.Free();
            dispatcher.Dispose();
            Updated = null;
            Disconnected = null;
        }

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        delegate IntPtr Callback(uint type, uint format, IntPtr conv, IntPtr topic, IntPtr item,
            IntPtr data, UIntPtr first, UIntPtr second);

        const string User32 = "user32.dll";
        [DllImport(User32, ExactSpelling = true)]
        static extern uint DdeInitializeW(ref uint id, Callback callback, uint flags, uint reserved);
        [DllImport(User32)] static extern bool DdeUninitialize(uint id);
        [DllImport(User32)] static extern uint DdeGetLastError(uint id);
        [DllImport(User32, ExactSpelling = true, CharSet = CharSet.Unicode)]
        static extern IntPtr DdeCreateStringHandleW(uint id, string value, int cp);
        [DllImport(User32, ExactSpelling = true, CharSet = CharSet.Unicode)]
        static extern uint DdeQueryStringW(uint id, IntPtr key, StringBuilder buffer, uint length, int cp);
        [DllImport(User32)] static extern bool DdeFreeStringHandle(uint id, IntPtr key);
        [DllImport(User32)] static extern IntPtr DdeConnect(uint id, IntPtr service, IntPtr topic, IntPtr context);
        [DllImport(User32)] static extern bool DdeDisconnect(IntPtr conv);
        [DllImport(User32)] static extern IntPtr DdeClientTransaction(IntPtr data, uint size, IntPtr conv,
            IntPtr item, uint format, uint type, uint timeout, IntPtr result);
        [DllImport(User32)] static extern uint DdeGetData(IntPtr data, [Out] byte[] bytes, uint size, uint offset);
        [DllImport(User32)] static extern bool DdeFreeDataHandle(IntPtr data);
    }
}
