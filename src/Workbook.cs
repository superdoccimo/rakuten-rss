using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace SakuraRss
{
    // Static inspection only. Never start Excel, resolve package links, extract files or evaluate cells.
    public static class Workbook
    {
        const int MiB = 1024 * 1024;
        const string Limit = "診断を中止しました。ファイルのサイズ、部品数、式数のいずれかが上限を超えています。";
        const string Invalid = "診断できません。暗号化、破損、未対応の形式、または読み取り権限を確認してください。";
        static readonly Regex Legacy = Pattern(@"(?<![\w.])'?rss'?\s*\|\s*[^!]{1,128}!");
        static readonly Regex Dynamic = Pattern(@"(?:\b(?:indirect|offset|evaluate|call|rtd|rss\w*)\s*\(|\[\d+\]|#ref!|\|)");

        static Regex Pattern(string s)
        {
            return new Regex(s, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
        }

        public static string Inspect(string path)
        {
            try
            {
                // Reject UNC, device paths, URLs, alternate data streams and network drives before opening.
                if (String.IsNullOrEmpty(path) || !Regex.IsMatch(path, @"^[a-zA-Z]:[\\/][^:]+\.xls[mx]\z",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) ||
                    new DriveInfo(path.Substring(0, 1)).DriveType != DriveType.Fixed)
                    return "ローカルディスクの .xlsx または .xlsm ファイルを選んでください。";

                using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    if (file.Length > 16 * MiB) return Limit;
                    using (var zip = new ZipArchive(file, ZipArchiveMode.Read))
                    {
                        if (zip.Entries.Count > 4096) return Limit;
                        var counts = new Counts();
                        long remaining = 48 * MiB;
                        foreach (ZipArchiveEntry entry in zip.Entries)
                        {
                            var name = entry.FullName.ToLowerInvariant();
                            if (name.EndsWith("/vbaproject.bin") || name.StartsWith("xl/macrosheets/"))
                                counts.Macros = true;
                            bool book = name == "xl/workbook.xml";
                            bool sheet = name.StartsWith("xl/worksheets/") && name.EndsWith(".xml");
                            bool link = name.StartsWith("xl/externallinks/") && name.EndsWith(".xml");
                            if (!book && !sheet && !link) continue;
                            if (entry.Length > 24 * MiB || entry.Length > remaining) return Limit;
                            remaining -= entry.Length;
                            var options = new XmlReaderSettings {
                                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
                                MaxCharactersInDocument = Math.Max(1L, entry.Length), IgnoreComments = true
                            };
                            using (Stream data = entry.Open())
                            using (XmlReader reader = XmlReader.Create(data, options))
                            {
                                reader.MoveToContent();
                                if (reader.LocalName != (book ? "workbook" : sheet ? "worksheet" : "externalLink"))
                                    return Invalid;
                                if (book && ++counts.Books > 1) return Invalid;
                                if (sheet) counts.Sheets++;
                                while (reader.Read())
                                {
                                    if (reader.NodeType != XmlNodeType.Element) continue;
                                    string tag = reader.LocalName;
                                    if (link && tag == "ddeLink")
                                    {
                                        counts.Dde++;
                                        if (String.Equals(reader.GetAttribute("ddeService"), "RSS",
                                            StringComparison.OrdinalIgnoreCase)) counts.RssDde++;
                                    }
                                    if ((book && tag == "definedName") || (sheet && tag == "f"))
                                    {
                                        if (++counts.Expressions > 100000) return Limit;
                                        // ReadString leaves the cursor on the end tag, including for adjacent names.
                                        string formula = reader.ReadString();
                                        if (formula.Length > 32768) return Limit;
                                        counts.CountFormula(formula, book);
                                    }
                                }
                            }
                        }
                        return counts.Books == 1 && counts.Sheets > 0 ? counts.Report() : Invalid;
                    }
                }
            }
            catch (RegexMatchTimeoutException) { return Limit; }
            catch (Exception) { return Invalid; } // Never leak paths or XML fragments to the UI.
        }

        sealed class Counts
        {
            public int Books, Sheets, Expressions, Dde, RssDde;
            public bool Macros;
            int legacy, names, rssNames, other, unresolved;

            public void CountFormula(string formula, bool name)
            {
                // Skip quoted literals such as ="RSS|'TEST.T'!現在値".
                var text = new StringBuilder(formula.Length);
                bool quoted = false;
                foreach (char ch in formula)
                {
                    if (ch == '"') quoted = !quoted;
                    text.Append(quoted || ch == '"' ? ' ' : ch);
                }
                string expression = text.ToString();
                bool rss = Legacy.IsMatch(expression);
                if (name)
                {
                    names++;
                    if (rss) rssNames++;
                }
                else if (rss) legacy++;
                else if (String.IsNullOrWhiteSpace(formula) || Dynamic.IsMatch(expression)) unresolved++;
                else other++;
            }

            public string Report()
            {
                return "読み取り専用の診断結果　" + Sheets + " シート\r\n\r\n" +
                    "旧RSSの直接参照を含むセル　" + legacy + "\r\n" +
                    "その他の式　" + other + "\r\n" +
                    "要確認の式（外部参照・動的参照・共有式など）　" + unresolved + "\r\n" +
                    "定義名　" + names + "（旧RSSの直接参照 " + rssNames + "）\r\n" +
                    "外部DDEリンク　" + Dde + "（RSS " + RssDde + "）\r\n" +
                    (Macros ? "マクロを検出しました。内容は未確認です。\r\n" : "") +
                    "\r\n式とリンクは別々に集計しています。リンク先や定義名の参照関係は追跡しません。" +
                    "直接参照が0件でも、旧RSSを使用している場合があります。";
            }
        }
    }
}
