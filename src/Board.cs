using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.Windows.Forms;

namespace SakuraRss
{
    public sealed partial class MainForm
    {
        static readonly Color Night = Color.FromArgb(13, 21, 33), Field = Color.FromArgb(37, 52, 72),
            PanelBg = Color.FromArgb(20, 32, 48), Ink = Color.FromArgb(238, 244, 249),
            Muted = Color.FromArgb(160, 181, 203), Mint = Color.FromArgb(108, 226, 201),
            Coral = Color.FromArgb(255, 143, 148), Blue = Color.FromArgb(110, 181, 255),
            Gold = Color.FromArgb(255, 203, 118);
        static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

        static string Number(decimal value) { return value.ToString("#,##0.####", Invariant); }
        static string SizeText(long volume) { return volume < 0 ? "—" : volume.ToString("N0", Invariant); }

        static void Box(Graphics g, Color color, float x, float y, float w, float h)
        {
            using (var brush = new SolidBrush(color)) g.FillRectangle(brush, x, y, w, h);
        }

        static void Line(Graphics g, Color color, float x, float y, float x2, float y2)
        {
            using (var pen = new Pen(color)) g.DrawLine(pen, x, y, x2, y2);
        }

        static void Write(Graphics g, string text, float x, float y, float width, int size, Color color,
                          bool bold = false, bool right = false, bool numeric = false)
        {
            using (var font = new Font(numeric ? "Segoe UI" : "Yu Gothic UI", size,
                bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel))
            using (var brush = new SolidBrush(color))
            using (var fmt = new StringFormat {
                FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter,
                Alignment = right ? StringAlignment.Far : StringAlignment.Near })
                g.DrawString(String.IsNullOrWhiteSpace(text) ? "—" : text, font, brush,
                    new RectangleF(x, y, width, size * 2f), fmt);
        }

        static void Logo(Graphics g)
        {
            var state = g.Save();
            g.TranslateTransform(37, 34);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var brush = new SolidBrush(Coral)) {
                for (int i = 0; i < 5; i++) {
                    g.FillEllipse(brush, -4, -15, 8, 12);
                    g.RotateTransform(72);
                }
            }
            g.Restore(state);
            Write(g, "Sakura RSS", 58, 18, 132, 22, Ink, true, false, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (book == null || scale <= 0 || ClientSize.Width == 0) return;
            Graphics g = e.Graphics;
            g.ScaleTransform(scale, scale);
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            float w = ClientSize.Width / scale, h = ClientSize.Height / scale;
            float split = w - 328, bottom = h - 51;
            if (split < 440 || bottom < 375) return;
            Logo(g);
            Line(g, Field, 0, 67, w, 67);
            string state = simulation ? (paused ? "デモ  •  一時停止" : "デモ  •  合成データ") : status;
            bool good = !simulation && feed != null && feed.Connected;
            var stateColor = good ? Mint : Gold;
            Box(g, stateColor, 24, 89, 7, 7);
            Write(g, state, 38, 81, 270, 14, stateColor, true);
            Write(g, book.Symbol + "   " + book.Name, 22, 108, 284, 21, Ink, true);
            Write(g, simulation ? "架空の価格を再生中" : "表示時刻  " + book.Time, 22, 143, 276, 14, Muted);
            float cell = (w - 326) / 4;
            string[] labels = { "現在値", "最良買気配", "最良売気配", "累積出来高" };
            string[] values = { book.Price, book.Bid, book.Ask, book.Volume };
            for (int i = 0; i < 4; i++)
            {
                float x = 306 + i * cell;
                Line(g, Field, x, 91, x, 155);
                Write(g, labels[i], x + 14, 91, cell - 17, 14, Muted);
                Write(g, values[i], x + 12, 116, cell - 14, i == 0 ? 26 : cell < 165 ? 18 : 21,
                    i == 1 ? Blue : i == 2 ? Coral : Ink, true, false, true);
            }
            Box(g, PanelBg, 22, 181, split - 22, bottom - 181);
            Box(g, PanelBg, split + 12, 181, w - split - 34, bottom - 181);
            DrawChart(g, split, bottom);
            DrawTape(g, split + 12, w - 22, bottom);
            string note;
            if (simulation) note = "旧マーケットスピードにログインし、RSSを起動してから「旧RSSに接続」を押してください。";
            else if (feed == null) note = "旧マーケットスピードとRSSの起動、銘柄コード（例 7203.T）を確認して再接続してください。";
            else note = "観測値から集計した概算です。すべての約定を示すものではありません。   集計の中断   " + book.Gaps + " 回";
            Write(g, note, 22, h - 36, w - 223, 13, Muted);
            string last = book.LastUpdate == DateTime.MinValue ? "受信待ち" :
                "最終受信  " + book.LastUpdate.ToString("HH:mm:ss", Invariant);
            bool stale = !simulation && (DateTime.Now - book.LastUpdate).TotalSeconds > 30;
            Write(g, simulation ? "デモ時刻   " + book.Time : last, w - 196, h - 37, 173, 14, stale ? Gold : Ink, true, true);
        }

        void DrawTape(Graphics g, float left, float right, float bottom)
        {
            if (nativeTape && feed != null)
            {
                Write(g, "旧RSSの歩み", left + 15, 194, 178, 17, Ink, true);
                Write(g, feed.TapeStatus, left + 15, 228, 255, 13, Mint);
                Line(g, Field, left + 15, 258, right - 15, 258);
                for (int i = 0; i < 4; i++) {
                    int y = 267 + i * 32;
                    Write(g, "歩み" + (i + 1), left + 15, y, 60, 14, Muted);
                    Write(g, book.TapeTimes[i], left + 78, y, 92, 15, Muted, false, false, true);
                    Write(g, book.TapePrices[i], right - 121, y, 105, 16, Ink, true, true, true);
                }
                Write(g, "価格と時刻は個別に更新されます。", left + 15, 404, 266, 13, Muted);
                return;
            }
            Write(g, simulation ? "歩み値  /  デモ" : "観測した価格更新", left + 15, 194, 245, 17, Ink, true);
            Write(g, "時刻", left + 15, 232, 85, 13, Muted);
            Write(g, "価格", left + 96, 232, 85, 13, Muted, false, true);
            Write(g, simulation ? "数量" : "出来高差", right - 98, 232, 82, 13, Muted, false, true);
            Line(g, Field, left + 16, 259, right - 16, 259);
            for (int row = 0; row < book.Ticks.Count; row++)
            {
                int i = book.Ticks.Count - 1 - row;
                float y = 266 + row * 27;
                if (y + 24 > bottom) break;
                Tick t = book.Ticks[i];
                decimal change = i == 0 ? 0 : t.Price - book.Ticks[i - 1].Price;
                if (row == 0) Box(g, Field, left + 10, y - 2, right - left - 20, 25);
                Write(g, t.Time, left + 15, y, 88, 15, Muted, false, false, true);
                Write(g, Number(t.Price), left + 91, y, 90, 15,
                    change > 0 ? Coral : change < 0 ? Blue : Ink, true, true, true);
                Write(g, SizeText(t.Volume), right - 110, y, 94, 15, Ink, false, true, true);
            }
        }

        void DrawChart(Graphics g, float split, float bottom)
        {
            float left = 44, right = split - 94, top = 269;
            float lower = bottom - 34, baseY = lower - (lower - top) * .22f;
            Write(g, "1分足", left - 4, 194, 90, 17, Ink, true);
            Write(g, "赤  上昇     青  下落     下段  出来高", split - 326, 196, 306, 13, Muted, false, true);
            if (book.Bars.Count == 0)
            {
                Write(g, feed == null ? "未接続" : "価格と時刻の受信待ち", left, top + 6, right - left, 20, Muted, true);
                Write(g, "受信を開始した時点から分足を作ります。", left, top + 46, right - left, 14, Muted);
                return;
            }

            int count = Math.Min(book.Bars.Count, (int)((right - left) / 12));
            int first = book.Bars.Count - count;
            float unit = (right - left) / Math.Max(16, count);
            decimal high = decimal.MinValue, low = decimal.MaxValue;
            long maxVolume = 1;
            for (int j = first; j < book.Bars.Count; j++) {
                Bar b = book.Bars[j];
                high = Math.Max(b.High, high); low = Math.Min(b.Low, low);
                maxVolume = Math.Max(maxVolume, b.Volume);
            }
            decimal pad = Math.Max(.01m, (high - low) / 12);
            if (high < decimal.MaxValue - pad) high += pad;
            low = Math.Max(0, low - pad);
            Func<decimal, float> y = p => top + (float)((high - p) / (high - low)) * (baseY - top);
            for (int i = 0; i <= 4; i++)
            {
                decimal level = high - (high - low) * (i / 4m);
                Line(g, Field, left, y(level), right, y(level));
                Write(g, Number(Math.Round(level, 3)), right + 6, y(level) - 10, 80, 13, Muted, false, false, true);
            }

            int focus = count - 1;
            if (cursorX >= left && cursorX < left + unit * count && cursorY >= top && cursorY < lower)
            {
                focus = Math.Min(count - 1, (int)((cursorX - left) / unit));
                Box(g, Color.FromArgb(35, 192, 218, 250), left + focus * unit, top, unit, lower - top);
            }
            Bar current = book.Bars[first + focus];
            string title = current.Time + (focus == count - 1 ? "  形成中" : "  観測終了");
            Write(g, title, left - 4, 231, 116, 13, Mint, true);
            float cell = (split - 178) / 4;
            string[] ohlc = { "始  " + Number(current.Open), "高  " + Number(current.High),
                              "安  " + Number(current.Low), "終  " + Number(current.Close) };
            for (int j = 0; j < 4; j++) Write(g, ohlc[j], left + 119 + j * cell, 231, cell, 13, Ink);

            for (int j = 0; j < count; j++)
            {
                Bar b = book.Bars[first + j];
                float x = left + (j + .5f) * unit, thickness = Math.Min(14f, unit * .64f);
                Color c = b.Close > b.Open ? Coral : b.Close < b.Open ? Blue : Ink;
                Line(g, c, x, y(b.High), x, y(b.Low));
                Box(g, c, x - thickness / 2, y(Math.Max(b.Open, b.Close)), thickness, Math.Max(1.5f, Math.Abs(y(b.Open) - y(b.Close))));
                if (b.Volume > 0) {
                    float size = (lower - baseY - 13) * b.Volume / maxVolume;
                    Box(g, Color.FromArgb(156, c), x - thickness / 2, lower - size, thickness, size);
                }
                if (j % Math.Max(2, (int)Math.Ceiling(68 / unit)) == 0)
                    Write(g, b.Time, x - 13, lower + 7, 58, 13, Muted, false, false, true);
            }
        }
    }
}
