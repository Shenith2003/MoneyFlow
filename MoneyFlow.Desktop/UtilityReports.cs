using Microsoft.Win32;
using MoneyFlow.Infrastructure;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace MoneyFlow.Desktop;

public partial class MainWindow
{
    void ExportReport(string title, string[] columns, IReadOnlyList<string[]> rows)
    {
        if (Private) { Info("Show balances before exporting reports."); return; }
        string name = $"MoneyFlow-{DateTime.Today:yyyyMMdd}";
        void Save(bool excel)
        {
            var picker = new SaveFileDialog { Filter = excel ? Tr("Excel workbook","Excel වැඩපොත") + " (*.xlsx)|*.xlsx" : Tr("CSV file","CSV ගොනුව") + " (*.csv)|*.csv",
                AddExtension = true, FileName = name, OverwritePrompt = true };
            if (picker.ShowDialog(Host) != true) return;
            string path = picker.FileName;
            string extension = excel ? ".xlsx" : ".csv";
            if (!Path.GetExtension(path).Equals(extension, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Use the expected file extension.");
            UtilityWork("Saving report…", () => { Tabular.Export(path, columns, rows, excel); return true; });
            Info("Report saved.");
        }
        void Print()
        {
            var dialog = new PrintDialog();
            if(dialog.ShowDialog()!=true||Private||locked)return;
            var document = new FlowDocument
            {
                FontFamily = FontFamily, FontSize = 10, PagePadding = new Thickness(40),
                ColumnWidth = double.PositiveInfinity, PageWidth = dialog.PrintableAreaWidth,
                PageHeight = dialog.PrintableAreaHeight, Foreground = Brushes.Black, Background = Brushes.White
            };
            document.Blocks.Add(new Paragraph(new Run("MoneyFlow   /   " + title)) { FontSize = 17, FontWeight = FontWeights.Bold });
            document.Blocks.Add(new Paragraph(new Run($"{DateLabel(From)} – {DateLabel(To)}    ·    {Currency}    ·    {Tr($"{rows.Count:N0} rows",$"පේළි {rows.Count:N0}")}")));
            var table = new Table { CellSpacing = 0 };
            foreach (var _ in columns) table.Columns.Add(new TableColumn());
            var group = new TableRowGroup();
            table.RowGroups.Add(group);
            int index = 0;
            foreach (var values in rows.Prepend(columns))
            {
                var row = new TableRow
                {
                    Background = index == 0 ? Brushes.Gainsboro : index % 2 == 0 ? Brushes.WhiteSmoke : Brushes.White,
                    FontWeight = index++ == 0 ? FontWeights.Bold : FontWeights.Normal
                };
                foreach (var value in values)
                    row.Cells.Add(new TableCell(new Paragraph(new Run(value)) { Margin = new Thickness(0) }) { Padding = new Thickness(4) });
                group.Rows.Add(row);
            }
            document.Blocks.Add(table);
            dialog.PrintDocument(((IDocumentPaginatorSource)document).DocumentPaginator, name);
        }
        Dialog(Tr("Export report", "වාර්තාව අපනයනය කරන්න"), Stack(Heading(title),
            Txt(Tr($"{rows.Count:N0} rows. Exported reports are unencrypted. Save in a private folder.",
                $"පේළි {rows.Count:N0}ක්. අපනයනය කරන වාර්තා සංකේතනය කර නැත. පෞද්ගලික ෆෝල්ඩරයක සුරකින්න."), 14, Muted),
            Row(Btn("Excel", () => Save(true), true), Btn("CSV", () => Save(false)), Btn("PDF", () => SaveReportPdf(title,columns,rows)), Btn("Print", Print)),
            Txt(Tr("PDF saves a visual copy with up to 5,000 rows or 200 pages. Use Excel or CSV for larger tables.","PDF රූපමය පිටපතක උපරිම පේළි 5,000ක් හෝ පිටු 200ක් සුරැකේ. වැඩි දත්ත සඳහා Excel හෝ CSV භාවිතා කරන්න."), 13, Muted)));
    }
}
