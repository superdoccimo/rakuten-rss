using System;
using System.Drawing;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SakuraRss
{
    public sealed partial class MainForm : Form
    {
        readonly Timer timer = new Timer { Interval = 250 };
        readonly TextBox symbol = new TextBox();
        readonly Button connect, demo, pause, inspect, help;
        readonly float scale;
        readonly Font buttonFont, symbolFont;
        readonly Icon appIcon;
        QuoteBook book;
        Feed feed;
        bool simulation, paused, closing, nativeTape;
        int step, cursorX = -1, cursorY;
        string status;

        public MainForm()
        {
            Text = "Sakura RSS   •   旧マーケットスピード用  /  v0.1.1";
            appIcon = new Icon(typeof(MainForm), "SakuraRss.ico");
            Icon = appIcon;
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Night;
            DoubleBuffered = true;
            ResizeRedraw = true;
            using (var g = CreateGraphics()) scale = g.DpiX / 96f;
            buttonFont = new Font("Yu Gothic UI", 14 * scale, FontStyle.Bold, GraphicsUnit.Pixel);
            symbolFont = new Font("Segoe UI Semibold", 16 * scale, FontStyle.Regular, GraphicsUnit.Pixel);
            symbol.AccessibleName = "銘柄と市場コード（例 7203.T）";
            symbol.Font = symbolFont;
            symbol.BackColor = Field;
            symbol.ForeColor = Ink;
            symbol.BorderStyle = BorderStyle.FixedSingle;
            symbol.CharacterCasing = CharacterCasing.Upper;
            symbol.Text = "7203.T";
            symbol.MaxLength = 25;
            symbol.KeyDown += delegate(object sender, KeyEventArgs e) {
                if (e.KeyCode == Keys.Enter && connect.Enabled) {
                    e.SuppressKeyPress = true;
                    connect.PerformClick();
                }
            };
            Controls.Add(symbol);
            connect = ActionButton("旧RSSに接続", ToggleConnection);
            help = ActionButton("使い方", delegate {
                MessageBox.Show(this,
                    "デモでは架空の銘柄を使います。ローソク足にマウスを合わせると、その分の始値・高値・安値・終値を表示します。\r\n\r\n" +
                    "ご自身の旧楽天RSSを使うには\r\n" +
                    "1. 初代マーケットスピードにログインし、RSSを起動します。\r\n" +
                    "2. 左上に銘柄と市場を指定します。東証の例は 7203.T です。\r\n" +
                    "3. 「旧RSSに接続」を押します。銘柄を替えるときは「切断」を押します。\r\n\r\n" +
                    "価格更新の観測から作る参考表示です。休場中の値や未更新の値にご注意ください。\r\n" +
                    "「ブック診断」は、選んだExcelファイルの旧RSS参照を調べます。ファイルは変更しません。",
                    "Sakura RSS の使い方", MessageBoxButtons.OK, MessageBoxIcon.Information);
            });
            demo = ActionButton("デモを開始", delegate { StartDemo(); });
            pause = ActionButton("一時停止", delegate {
                if (!simulation && feed != null)
                {
                    nativeTape = !nativeTape;
                    if (nativeTape) feed.RequestTape();
                    StyleControls();
                    return;
                }
                paused = !paused;
                pause.Text = paused ? "再生" : "一時停止";
                Invalidate();
            });
            inspect = ActionButton("ブック診断", Inspect);
            MinimumSize = SizeFromClientSize(new Size(Px(880), Px(506)));
            var desktop = Screen.FromControl(this).WorkingArea;
            ClientSize = new Size(Math.Min(Px(1060), desktop.Width - 36),
                                  Math.Min(Px(670), desktop.Height - 64));
            Arrange();
            StartDemo();
            timer.Tick += delegate { UpdateBoard(); };
            timer.Start();
        }

        int Px(float n) { return (int)Math.Round(n * scale); }

        Button ActionButton(string text, EventHandler action)
        {
            var b = new Button { Text = text, ForeColor = Ink, BackColor = Field, Font = buttonFont,
                FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand, UseVisualStyleBackColor = false };
            b.FlatAppearance.BorderSize = 0;
            b.FlatAppearance.MouseOverBackColor = Color.FromArgb(58, 78, 99);
            b.Click += action;
            Controls.Add(b);
            return b;
        }

        void Arrange()
        {
            if (inspect == null) return;
            var w = ClientSize.Width;
            symbol.SetBounds(Px(193), Px(21), Px(120), symbol.PreferredHeight);
            connect.SetBounds(Px(321), Px(16), Px(128), Px(36));
            help.SetBounds(Px(457), Px(16), Px(68), Px(36));
            demo.SetBounds(w - Px(349), Px(16), Px(108), Px(36));
            pause.SetBounds(w - Px(233), Px(16), Px(92), Px(36));
            inspect.SetBounds(w - Px(133), Px(16), Px(111), Px(36));
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            Arrange();
        }

        void StyleControls()
        {
            bool running = feed != null;
            symbol.Enabled = !running;
            connect.Text = running ? "切断" : "旧RSSに接続";
            connect.BackColor = running ? Field : Mint;
            connect.ForeColor = running ? Ink : Night;
            connect.FlatAppearance.MouseOverBackColor = running ? Color.FromArgb(58, 78, 99) : Color.FromArgb(164, 244, 222);
            pause.Visible = simulation || running;
            pause.Text = simulation ? (paused ? "再生" : "一時停止") : (nativeTape ? "価格更新" : "歩み4件");
            demo.Text = simulation ? "デモをリセット" : "デモを開始";
            Invalidate();
        }

        void StartDemo()
        {
            StopFeed();
            simulation = true;
            paused = false;
            book = new QuoteBook("DEMO");
            for (step = 0; step < 486; step++) book.Demo(step);
            StyleControls();
        }

        void StopFeed()
        {
            nativeTape = false;
            if (feed != null) { feed.Dispose(); feed = null; }
        }

        void ToggleConnection(object sender, EventArgs args)
        {
            if (feed != null)
            {
                StopFeed();
                status = "切断済み";
                book = new QuoteBook(book.Symbol);
                StyleControls();
                return;
            }
            string topic = symbol.Text.Trim().ToUpperInvariant();
            if (!Regex.IsMatch(topic, @"\A[A-Z0-9]{1,16}(\.[A-Z0-9]{1,8})?\z"))
            {
                MessageBox.Show(this, "銘柄と市場コードを半角で入力してください。例　7203.T",
                    "銘柄の指定", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            StartFeed(topic, "RSS");
        }

        internal void StartFeed(string topic, string service)
        {
            StopFeed();
            simulation = false;
            book = new QuoteBook(topic);
            status = "接続中";
            feed = new Feed(topic, service);
            StyleControls();
        }

        void UpdateBoard()
        {
            if (closing) return;
            if (simulation)
            {
                if (paused) return;
                if (step >= 4320) { StartDemo(); return; }
                book.Demo(step++);
            }
            else if (feed != null)
            {
                feed.Drain(book);
                if (feed.Ended)
                {
                    status = feed.Status;
                    StopFeed();
                    book = new QuoteBook(book.Symbol);
                    StyleControls();
                }
                else status = feed.Status;
            }
            Invalidate();
        }

        async void Inspect(object sender, EventArgs args)
        {
            string path;
            using (var picker = new OpenFileDialog {
                Title = "旧RSSの参照を調べる • ローカルファイルを選択",
                Filter = "Excel ブック (*.xlsx, *.xlsm)|*.xlsx;*.xlsm",
                Multiselect = false, CheckFileExists = true, RestoreDirectory = true })
            {
                if (picker.ShowDialog(this) != DialogResult.OK) return;
                path = picker.FileName;
            }
            inspect.Enabled = false;
            string result = await Task.Run(() => Workbook.Inspect(path));
            if (closing || IsDisposed) return;
            inspect.Enabled = true;
            MessageBox.Show(this, result, "ブック診断  /  Sakura RSS", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !closing) {
                closing = true;
                timer.Dispose();
                StopFeed();
                buttonFont.Dispose();
                symbolFont.Dispose();
                Icon = null;
                appIcon.Dispose();
            }
            base.Dispose(disposing);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            cursorX = (int)(e.X / scale);
            cursorY = (int)(e.Y / scale);
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e) { cursorX = -1; Invalidate(); }

        [STAThread]
        public static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using (var form = new MainForm()) Application.Run(form);
        }
    }
}
