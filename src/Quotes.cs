using System;
using System.Collections.Generic;
using System.Globalization;

namespace SakuraRss
{
    public sealed class Tick
    {
        public string Time;
        public decimal Price;
        public long Volume; // -1: no reliable difference from the last cumulative value
        public bool Uncertain;
    }

    public sealed class Bar
    {
        public string Time;
        public decimal Open, High, Low, Close;
        public long Volume; // Sum of observed increments only, -1 if none are known.
        public bool Uncertain;
    }

    // One instance per symbol and connection. All calls run on the owner's STA.
    // A DDE notification reports a field, not an exchange trade. Batch field changes
    // before sampling, and never generate observations for changes to the book alone.
    public sealed class QuoteBook
    {
        public readonly string Symbol;
        public string Name = "", Time = "", Price = "", Bid = "", Ask = "", Volume = "";
        public DateTime LastUpdate;
        public readonly List<Bar> Bars = new List<Bar>();
        public readonly List<Tick> Ticks = new List<Tick>();
        // Keep the four native RSS history slots separate from sampled price changes.
        public readonly string[] TapePrices = new string[4], TapeTimes = new string[4];
        public int Gaps { get; private set; }

        private const int Limit = 200;
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        private static readonly string[] Formats = {
            "H:mm:ss", "H:mm:ss.FFFFFFF", "H:mm", "HHmmss", "Hmmss"
        };
        private bool dirty, gap, waitingForVolume;
        private DateTime lastTime, lastClock;
        private long previous = -1;
        private int lastStep = -1;
        private long demoVolume;

        public QuoteBook(string symbol)
        {
            Symbol = symbol;
        }

        public void Set(string item, string value)
        {
            string text = (value ?? "").Trim(' ', '\t', '\r', '\n', '\0', '　');
            switch (item)
            {
                case "銘柄名称": Name = text; break;
                case "最良買気配値": Bid = text; break;
                case "最良売気配値": Ask = text; break;
                case "現在値": Price = text; dirty = true; break;
                case "出来高": Volume = text; dirty = true; break;
                case "現在値詳細時刻":
                case "現在値時刻": Time = text; dirty = true; break;
                default:
                    if (!item.StartsWith("歩み", StringComparison.Ordinal) || item.Length < 3) return;
                    int index = item[2] - '１';
                    if (index < 0 || index >= 4) return;
                    if (item.Length == 3) TapePrices[index] = text;
                    else if (item.Substring(3) == "詳細時刻") TapeTimes[index] = text;
                    else return;
                    break;
            }
            LastUpdate = DateTime.Now;
        }

        private void BreakContinuity()
        {
            if (!gap && Ticks.Count != 0) Gaps++;
            previous = -1;
            gap = true;
            waitingForVolume = false;
        }

        public void Flush()
        {
            if (!dirty) return;
            dirty = false;
            DateTime stamp;
            decimal price;
            long total;
            if (!DateTime.TryParseExact(Time, Formats, Inv, DateTimeStyles.NoCurrentDateDefault, out stamp)
                || !decimal.TryParse(Price, NumberStyles.AllowThousands | NumberStyles.AllowDecimalPoint,
                    Inv, out price) || price <= 0 || price > 1000000000000000m)
            {
                BreakContinuity();
                return;
            }

            if (!long.TryParse(Volume, NumberStyles.AllowThousands, Inv, out total)) total = -1;
            bool first = Ticks.Count == 0;
            Tick last = first ? null : Ticks[Ticks.Count - 1];
            if (!first)
            {
                // The feed has no date. Only treat a late-evening to early-morning
                // transition as midnight. Never reopen an older minute.
                double seconds = (stamp - lastClock).TotalSeconds;
                if (lastClock.Hour >= 21 && stamp.Hour <= 3) seconds += 86400;
                else if (lastClock.Hour <= 3 && stamp.Hour >= 21) seconds -= 86400;
                if (seconds < 0)
                {
                    BreakContinuity();
                    return;
                }
                if (seconds > 90 || total < previous) BreakContinuity();
            }

            long delta = previous >= 0 && total > previous ? total - previous : -1;
            bool canPair = !first && !gap && previous >= 0 && total == previous;
            previous = total;
            lastClock = stamp;
            gap = false;
            if (!first && price == last.Price)
            {
                // A duplicate or time-only message is not evidence of a trade.
                if (delta < 0) return;
                // A delayed volume update can complete the immediately preceding
                // price change. It must not produce a second copy of that change.
                if (waitingForVolume && stamp == lastTime)
                {
                    last.Volume = delta;
                    AddVolume(Bars[Bars.Count - 1], delta);
                    waitingForVolume = false;
                    return;
                }
            }
            Append(stamp, price, delta, true);
            waitingForVolume = canPair;
        }

        private static void AddVolume(Bar bar, long delta)
        {
            if (delta < 0) return;
            long known = Math.Max(0L, bar.Volume);
            if (delta <= long.MaxValue - known) bar.Volume = known + delta;
            else bar.Uncertain = true;
        }

        private void Append(DateTime stamp, decimal price, long delta, bool estimated)
        {
            string minute = stamp.ToString("HH:mm", Inv);
            lastTime = stamp;
            Ticks.Add(new Tick { Time = stamp.ToString("HH:mm:ss", Inv),
                Price = price, Volume = delta, Uncertain = estimated });
            if (Ticks.Count > Limit) Ticks.RemoveAt(0);
            Bar bar = Bars.Count == 0 ? null : Bars[Bars.Count - 1];
            if (bar == null || bar.Time != minute)
            {
                bar = new Bar { Time = minute, Open = price, High = price, Low = price, Volume = -1 };
                Bars.Add(bar);
                if (Bars.Count > Limit) Bars.RemoveAt(0);
            }
            bar.High = Math.Max(bar.High, price);
            bar.Low = Math.Min(bar.Low, price);
            bar.Close = price;
            bar.Uncertain |= estimated;
            AddVolume(bar, delta);
        }

        // The demo generates its own quantities. Never infer these from live values.
        public void Demo(int step)
        {
            if (step < 0 || step <= lastStep) return;
            bool skipped = step != lastStep + 1;
            lastStep = step;
            DateTime stamp = DateTime.MinValue.AddSeconds(32400L + step * 5L);
            decimal price = Math.Round((decimal)(1020 + 6 * Math.Sin(step * .017)
                + 2 * Math.Cos(step * .051) + 1.3 * Math.Sin(step * .099) +
                .5 * Math.Sin(step * 1.17) + 2.5 * Math.Sin(step * .003)), 1);
            int n = step % 4 + 1;
            if (step >= 12) n += (int)(3 * (1 + Math.Cos(step * .047)) * (1 + Math.Sin(step * .139)));
            demoVolume += n * 100L;
            Name = "さくら工業（架空）";
            Time = stamp.ToString("HH:mm:ss", Inv);
            Price = price.ToString("0.0", Inv);
            Bid = (price - 0.1m).ToString("0.0", Inv);
            Ask = (price + 0.1m).ToString("0.0", Inv);
            Volume = demoVolume.ToString("N0", Inv);
            LastUpdate = DateTime.Now;
            Append(stamp, price, n * 100L, skipped);
        }
    }
}
