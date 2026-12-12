using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using SakuraRss;

static class WorkbookTest
{
    static void Add(ZipArchive zip, string name, string data)
    {
        using (var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false)))
            writer.Write(data);
    }

    static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    public static int Main()
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".xlsm");
        try
        {
            using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
            using (var zip = new ZipArchive(file, ZipArchiveMode.Create))
            {
                Add(zip, "xl/workbook.xml", "<workbook><sheets><sheet name='PRIVATE'/></sheets>" +
                    "<definedNames><definedName name='PRIVATE'>RSS|'TEST.T'!現在値</definedName>" +
                    "<definedName name='OTHER'>A1</definedName></definedNames></workbook>");
                Add(zip, "xl/worksheets/sheet1.xml", "<worksheet xmlns='http://schemas.openxmlformats.org/spreadsheetml/2006/main'>" +
                    "<sheetData><row><c><f>rss|'TEST.T'!現在値</f><v>PRIVATE</v></c>" +
                    "<c><f>INDIRECT(B1)</f></c><c><f>[2]!現在値</f></c><c><f t='shared' si='0'/></c>" +
                    "<c><f>SUM(A1,A2)</f></c><c><f>\"RSS|'TEST.T'!現在値\"</f></c></row></sheetData></worksheet>");
                Add(zip, "xl/externalLinks/externalLink1.xml", "<externalLink><ddeLink ddeService='RSS' ddeTopic='TEST.T'/></externalLink>");
                Add(zip, "xl/externalLinks/externalLink2.xml", "<externalLink><ddeLink ddeService='OTHER'/></externalLink>");
                Add(zip, "xl/vbaProject.bin", "PRIVATE");
            }
            var before = File.ReadAllBytes(path);
            string report = Workbook.Inspect(path);
            Require(report.Contains("セル　1") && report.Contains("その他の式　2") && report.Contains("など）　3"), "formula counts");
            Require(report.Contains("定義名　2（旧RSSの直接参照 1）") && report.Contains("外部DDEリンク　2（RSS 1）"), "link counts");
            Require(report.Contains("マクロを検出") && !report.Contains("PRIVATE") &&
                    !report.Contains("TEST.T") && !report.Contains(path), "privacy");
            Require(Convert.ToBase64String(before) == Convert.ToBase64String(File.ReadAllBytes(path)), "file changed");
            Require(Workbook.Inspect(@"\\invalid\path\book.xlsx").Contains("ローカル"), "UNC");
            Require(Workbook.Inspect(path + ".xls").Contains("ローカル"), "unsupported type");
            using (var file = new FileStream(path, FileMode.Create, FileAccess.Write))
            using (var zip = new ZipArchive(file, ZipArchiveMode.Create))
            {
                Add(zip, "xl/workbook.xml", "<!DOCTYPE workbook [<!ENTITY x 'PRIVATE'>]><workbook>&x;</workbook>");
                Add(zip, "xl/worksheets/sheet1.xml", "<worksheet/>");
            }
            Require(Workbook.Inspect(path).Contains("診断できません"), "DTD");
            File.WriteAllText(path, "PRIVATE");
            Require(Workbook.Inspect(path).Contains("診断できません"), "invalid file");
            Console.WriteLine("PASS workbook: formulas, names, DDE links, macros, privacy, read-only, UNC, type, DTD, invalid ZIP");
            return 0;
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }
}
