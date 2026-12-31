using Microsoft.Win32;
using MoneyFlow.Infrastructure;
using System.IO;
using System.Printing;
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
            var picker = new SaveFileDialog { Filter = excel ? "Excel workbook (*.xlsx)|*.xlsx" : "CSV file (*.csv)|*.csv",
                AddExtension = true, FileName = name, OverwritePrompt = true };
            if (picker.ShowDialog(Host) != true) return;
            string path = picker.FileName;
            string extension = excel ? ".xlsx" : ".csv";
            if (!Path.GetExtension(path).Equals(extension, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Use the expected file extension.");
            UtilityWork("Saving report…", () => { Tabular.Export(path, columns, rows, excel); return true; });
            Info("Report saved.");
        }
        void Print(bool pdf)
        {
            var dialog = new PrintDialog();
            if (pdf)
            {
                using var server = new LocalPrintServer();
                var queue = server.GetPrintQueues([EnumeratedPrintQueueTypes.Local])
                    .FirstOrDefault(q => q.Name.Equals("Microsoft Print to PDF", StringComparison.OrdinalIgnoreCase));
                if (queue == null) throw new InvalidOperationException("Enable Microsoft Print to PDF in Windows Features or select an installed PDF printer using Print.");
                dialog.PrintQueue = queue;
                dialog.PrintTicket = queue.DefaultPrintTicket;
            }
            else if (dialog.ShowDialog() != true) return;
            if (pdf && columns.Length > 5) dialog.PrintTicket.PageOrientation = PageOrientation.Landscape;
            var document = new FlowDocument
            {
                FontFamily = FontFamily, FontSize = 10, PagePadding = new Thickness(40),
                ColumnWidth = double.PositiveInfinity, PageWidth = dialog.PrintableAreaWidth,
                PageHeight = dialog.PrintableAreaHeight, Foreground = Brushes.Black, Background = Brushes.White
            };
            document.Blocks.Add(new Paragraph(new Run("MoneyFlow   /   " + title)) { FontSize = 17, FontWeight = FontWeights.Bold });
            document.Blocks.Add(new Paragraph(new Run($"{DateLabel(From)} – {DateLabel(To)}    ·    {Currency}    ·    {rows.Count:N0} rows")));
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
            Txt($"{rows.Count:N0} rows. Exported reports are unencrypted. Save in a private folder.", 14, Muted),
            Row(Btn("Excel", () => Save(true), true), Btn("CSV", () => Save(false)), Btn("PDF", () => Print(true)), Btn("Print", () => Print(false))),
            Txt("PDF uses the Microsoft Print to PDF driver. Choose the destination in the Windows save prompt.", 13, Muted)));
    }
}
