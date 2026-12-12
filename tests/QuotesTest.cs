using System;
using System.Globalization;
using System.Threading;

namespace SakuraRss
{
    public static class QuotesTest
    {
        private static int checks;

        private static void Check(bool pass, string label)
        {
            checks++;
            if (!pass) throw new Exception(label);
        }

        private static void Send(QuoteBook b, string stamp, string price, string volume)
        {
            b.Set("現在値詳細時刻", stamp);
            b.Set("現在値", price);
            b.Set("出来高", volume);
            b.Flush();
        }

        public static int Main()
        {
            Thread.CurrentThread.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            QuoteBook b = new QuoteBook("TEST.T");
            b.Set("銘柄名称", "さくら\0");
            b.Set("最良買気配値", "100.9");
            b.Set("最良売気配値", "101.1");
            b.Flush();
            Check(b.Name == "さくら" && b.Ask == "101.1" && b.Bid == "100.9", "fields");
            Check(b.Ticks.Count == 0 && b.LastUpdate != DateTime.MinValue, "quotes only");
            Send(b, "08:59:59", "100", "1,000");
            Check(b.Ticks[0].Volume == -1 && b.Bars[0].Volume == -1, "unknown baseline");
            Send(b, "09:00:00", "101", "1,100");
            Send(b, "09:00:01", "101.5", "1,300");
            Send(b, "09:00:02", "100", "1,500");
            Send(b, "09:00:03", "101.2", "1,700");
            Send(b, "09:00:03", "101.2", "1,900");
            Send(b, "09:00:03", "101.2", "1,900");
            b.Set("最良買気配値", "101");
            b.Flush();
            b.Flush();
            Bar bar = b.Bars[1];
            Check(b.Ticks.Count == 6 && b.Ticks[5].Volume == 200, "same-second and duplicate");
            Check(bar.Time == "09:00" && bar.Open == 101m && bar.High == 101.5m
                && bar.Low == 100m && bar.Close == 101.2m && bar.Volume == 900, "minute OHLCV");
            Check(bar.Uncertain && b.Ticks[5].Uncertain, "snapshots marked");
            Send(b, "09:01:00", "101.4", "2,000");
            Check(b.Bars.Count == 3 && b.Bars[2].Volume == 100, "next minute");
            Send(b, "09:00:50", "99", "1,950");
            Check(b.Bars.Count == 3 && bar.Low == 100m && b.Ticks.Count == 7, "late sample");
            Send(b, "09:01:02", "102", "2,200");
            Check(b.Ticks[7].Volume == -1 && b.Gaps == 1, "re-establish baseline");
            Send(b, "09:05:03", "102", "3,200");
            Send(b, "09:05:04", "102", "3,300");
            Check(b.Bars.Count == 4 && b.Bars[3].Volume == 100 && b.Gaps == 2, "no gap filling");
            Send(b, "09:05:05", "101", "100");
            Check(b.Ticks[9].Volume == -1 && b.Gaps == 3, "cumulative reset");
            b.Set("現在値", "102.2");
            b.Flush();
            b.Set("出来高", "300");
            b.Flush();
            Check(b.Ticks.Count == 11 && b.Ticks[10].Volume == 200
                && b.Bars[3].Volume == 300, "delayed cumulative field");
            Send(b, "09:05:06", "--", "--");
            Send(b, "25:65:00", "2000", "9,000");
            Send(b, "09:05:07", "0", "0");
            Check(b.Ticks.Count == 11 && b.Gaps == 4, "invalid data");
            Send(b, "09:05:08", "1,000.5", "9,100");
            Check(b.Ticks[11].Price == 1000.5m && b.Ticks[11].Volume == -1, "no stale difference");

            b = new QuoteBook("FUTURE");
            Send(b, "23:59:59.870", "1.25", "500");
            Send(b, "000000", "1.5", "700");
            Check(b.Bars.Count == 2 && b.Bars[1].Time == "00:00"
                && b.Bars[1].Volume == 200 && b.Gaps == 0, "midnight");
            Send(b, "23:59:59", "9.5", "900");
            Check(b.Ticks.Count == 2, "late yesterday");

            b = new QuoteBook("DEMO");
            for (int n = 0; n < 12; n++) b.Demo(n);
            b.Demo(11);
            Check(b.Ticks.Count == 12 && b.Bars.Count == 1 && !b.Bars[0].Uncertain
                && b.Bars[0].Volume == 3000 && b.Volume == "3,000", "demo");
            for (int n = 12; n <= 2400; n++) b.Demo(n);
            Check(b.Bars.Count == 200 && b.Ticks.Count == 200 && b.Bars[0].Time == "09:01"
                && b.Bars[199].Time == "12:20", "bounded chronological buffers");
            Console.WriteLine("Quotes: {0} checks passed.", checks);
            return 0;
        }
    }
}
