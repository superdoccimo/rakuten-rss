using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace SakuraRss
{
    // One JSON object on stdout. Values remain strings to preserve the feed's precision.
    public static class Cli
    {
        [STAThread]
        public static int Main(string[] args)
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            bool demo = args.Length == 1 && args[0] == "demo";
            bool test = args.Length == 4 && args[2] == "--test-service" &&
                Regex.IsMatch(args[3], @"\ASakuraTest[A-Za-z0-9]{1,48}\z");
            if (!demo && ((args.Length != 2 && !test) || args[0] != "quote" ||
                !Regex.IsMatch(args[1], @"\A[A-Z0-9]{1,16}(\.[A-Z0-9]{1,8})?\z")))
            {
                Console.Error.WriteLine("Usage: SakuraRssCli.exe demo | quote 7203.T [--test-service SakuraTestDemo]");
                return 2;
            }

            QuoteBook q = new QuoteBook(demo ? "DEMO" : args[1]);
            try
            {
                if (demo) q.Demo(0);
                else
                {
                    // These are sequential requests, not an atomic exchange snapshot.
                    using (var client = new DdeClient(test ? args[3] : "RSS"))
                    {
                        q.Set("現在値", client.Request(q.Symbol, "現在値", 1500));
                        decimal price;
                        if (!decimal.TryParse(q.Price, NumberStyles.AllowThousands | NumberStyles.AllowDecimalPoint,
                            CultureInfo.InvariantCulture, out price) || price <= 0)
                        {
                            Console.Error.WriteLine("現在値が取得できません。銘柄コードと配信状態を確認してください。");
                            return 3;
                        }
                        foreach (string item in new[] { "現在値詳細時刻", "銘柄名称", "出来高", "最良買気配値", "最良売気配値" })
                        {
                            try { q.Set(item, client.Request(q.Symbol, item, 1000)); }
                            catch (InvalidOperationException) { /* Optional item unavailable. */ }
                            catch (TimeoutException) { /* Leave this field blank. */ }
                        }
                    }
                }
                Console.WriteLine(new JavaScriptSerializer().Serialize(new {
                    source = demo ? "demo" : test ? "test" : "rss",
                    symbol = q.Symbol, name = q.Name, time = q.Time, price = q.Price,
                    bid = q.Bid, ask = q.Ask, volume = q.Volume,
                    observedAt = q.LastUpdate.ToString("o", CultureInfo.InvariantCulture)
                }));
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex is TimeoutException ? "DDE の応答がタイムアウトしました。" :
                    ex is InvalidDataException ? "DDE の応答形式が不正です。" :
                    "読み取りに失敗しました。接続先と銘柄コードを確認してください。");
                return 1;
            }
        }
    }
}
