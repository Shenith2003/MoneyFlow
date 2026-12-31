using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Microsoft.VisualBasic.FileIO;

namespace MoneyFlow.Infrastructure;

public record StatementSheet(string[] Headers, List<string[]> Rows, bool Excel);

/// <summary>Bounded, offline reader for plain CSV and the first worksheet of an XLSX.</summary>
public static class Tabular
{
    const int MaxRows = 25_000, MaxColumns = 128, MaxBytes = 32 * 1024 * 1024;
    const string SheetNamespace = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

    public static StatementSheet Read(string path, int skip = 0, string separator = "")
    {
        if (new FileInfo(path).Length > MaxBytes) throw new InvalidDataException("Split the statement into files smaller than 32 MB.");
        var excel = Path.GetExtension(path).Equals(".xlsx", StringComparison.OrdinalIgnoreCase);
        var rows = new List<string[]>();
        foreach (var row in excel ? ReadWorkbook(path) : ReadCsv(path, separator))
        {
            if (skip-- > 0 || row.All(string.IsNullOrWhiteSpace)) continue;
            if (row.Length > MaxColumns || rows.Count > MaxRows || row.Any(v => v.Length > 8192))
                throw new InvalidDataException("The statement exceeds 25,000 data rows, 128 columns or 8,192 characters per cell.");
            rows.Add(row);
        }
        if (rows.Count < 2) throw new InvalidDataException("Select a header row followed by transactions.");
        var headers = rows[0].Select((h, i) => $"{i + 1} · {h.Trim()}").ToArray();
        rows.RemoveAt(0);
        return new StatementSheet(headers, rows, excel);
    }

    static IEnumerable<string[]> ReadCsv(string path, string separator)
    {
        if (separator == "")
        {
            string header = File.ReadLines(path).Take(10).MaxBy(s => s.Length) ?? "";
            separator = new[] { ",", "\t", ";" }.MaxBy(s => header.Count(c => c == s[0]))!;
        }
        using var parser = new TextFieldParser(path, new UTF8Encoding(false, true), true);
        parser.SetDelimiters(separator);
        parser.HasFieldsEnclosedInQuotes = true;
        while (!parser.EndOfData)
            yield return parser.ReadFields() ?? [];
    }

    static IEnumerable<string[]> ReadWorkbook(string path)
    {
        using var file = ZipFile.OpenRead(path);
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxBytes };
        XmlReader Open(string name)
        {
            var entry = file.GetEntry(name) ?? throw new InvalidDataException($"Workbook component missing ({name}).");
            if (entry.Length > MaxBytes) throw new InvalidDataException("Worksheet too large.");
            settings.CloseInput = true;
            return XmlReader.Create(entry.Open(), settings);
        }
        XNamespace ns = SheetNamespace;
        XNamespace rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        using var bookReader = Open("xl/workbook.xml");
        var book = XDocument.Load(bookReader);
        if ((string?)book.Descendants(ns + "workbookPr").FirstOrDefault()?.Attribute("date1904") is "1" or "true")
            throw new InvalidDataException("Convert 1904-system dates to ISO text in CSV before importing.");
        string id = (string?)book.Descendants(ns + "sheet").FirstOrDefault()?.Attribute(rel + "id")
            ?? throw new InvalidDataException("Workbook has no first sheet.");
        using var relReader = Open("xl/_rels/workbook.xml.rels");
        string target = (string?)XDocument.Load(relReader).Root?.Elements().FirstOrDefault(e => (string?)e.Attribute("Id") == id)?.Attribute("Target")
            ?? throw new InvalidDataException("Workbook has no worksheet relationship.");
        var strings = new List<string>();
        if (file.GetEntry("xl/sharedStrings.xml") != null)
        {
            using var shared = Open("xl/sharedStrings.xml");
            while (shared.ReadToFollowing("si", SheetNamespace))
            {
                using var subtree = shared.ReadSubtree();
                strings.Add(string.Concat(XElement.Load(subtree).Descendants(ns + "t").Select(e => e.Value)));
            }
        }

        using var rows = Open(target.StartsWith('/') ? target.TrimStart('/') : "xl/" + target);
        while (rows.ReadToFollowing("row", SheetNamespace))
        {
            var row = new List<string>();
            using var subtree = rows.ReadSubtree();
            foreach (var cell in XElement.Load(subtree).Elements(ns + "c"))
            {
                if (cell.Element(ns + "f") != null)
                    throw new InvalidDataException("Paste formulas as values before importing a financial statement.");
                int position = 0;
                foreach (char letter in ((string?)cell.Attribute("r") ?? "").TakeWhile(char.IsAsciiLetterUpper))
                    position = checked(position * 26 + letter - 'A' + 1);
                if (position > MaxColumns || row.Count >= MaxColumns) throw new InvalidDataException("Too many columns.");
                while (row.Count < position - 1) row.Add("");
                string v = cell.Element(ns + "v")?.Value ?? "";
                row.Add((string?)cell.Attribute("t") switch
                {
                    "s" => strings[int.Parse(v, CultureInfo.InvariantCulture)],
                    "inlineStr" => string.Concat(cell.Descendants(ns + "t").Select(t => t.Value)),
                    "e" => throw new InvalidDataException("Resolve Excel errors before importing."),
                    _ => v
                });
            }
            yield return row.ToArray();
        }
    }

    static string CsvCell(string value)
    {
        string trimmed = value.TrimStart();
        // Preserve signed numeric text. Prevent formula evaluation of imported free text.
        if (trimmed.Length > 0 && "=+-@".Contains(trimmed[0]) &&
            !decimal.TryParse(trimmed, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out _))
            value = "'" + value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }

    public static void Export(string path, string[] headers, IReadOnlyList<string[]> rows, bool excel)
    {
        var tmp = path + $".{Guid.NewGuid():N}.partial";
        try
        {
            var lines = rows.Prepend(headers);
            if (excel) WriteWorkbook(tmp, lines);
            else File.WriteAllLines(tmp, lines.Select(row => string.Join(",", row.Select(CsvCell))), new UTF8Encoding(true));
            File.Move(tmp, path, true);
        }
        finally { File.Delete(tmp); }
    }

    static void WriteWorkbook(string path, IEnumerable<string[]> rows)
    {
        using var file = ZipFile.Open(path, ZipArchiveMode.Create);
        void Add(string name, string xml)
        {
            using var writer = new StreamWriter(file.CreateEntry(name).Open());
            writer.Write(xml);
        }
        Add("[Content_Types].xml", """
            <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
              <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
              <Default Extension="xml" ContentType="application/xml"/>
              <Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>
              <Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
            </Types>
            """);
        Add("_rels/.rels", """
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/>
            </Relationships>
            """);
        Add("xl/workbook.xml", """
            <workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">
              <sheets><sheet name="MoneyFlow" sheetId="1" r:id="rId1"/></sheets>
            </workbook>
            """);
        Add("xl/_rels/workbook.xml.rels", """
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/>
            </Relationships>
            """);
        using var stream = file.CreateEntry("xl/worksheets/sheet1.xml").Open();
        using var writer = XmlWriter.Create(stream, new XmlWriterSettings { Encoding = new UTF8Encoding(false) });
        void Start(string element) => writer.WriteStartElement(element, SheetNamespace);
        Start("worksheet");
        Start("cols");
        Start("col");
        writer.WriteAttributeString("min", "1");
        writer.WriteAttributeString("max", "128");
        writer.WriteAttributeString("width", "24");
        writer.WriteAttributeString("customWidth", "1");
        writer.WriteEndElement();
        writer.WriteEndElement();
        Start("sheetData");
        foreach (var row in rows)
        {
            Start("row");
            foreach (var value in row)
            {
                // Explicit inline strings retain formatted currency and references with leading zeroes.
                Start("c");
                writer.WriteAttributeString("t", "inlineStr");
                Start("is");
                writer.WriteElementString("t", SheetNamespace, value);
                writer.WriteEndElement();
                writer.WriteEndElement();
            }
            writer.WriteEndElement();
        }
        writer.WriteEndDocument();
    }
}
