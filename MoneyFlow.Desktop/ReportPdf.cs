using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace MoneyFlow.Desktop;

public partial class MainWindow
{
    void SaveReportPdf(string title, string[] columns, IReadOnlyList<string[]> rows)
    {
        if (Private || locked)
            throw new InvalidOperationException(Tr("Show balances before exporting reports.","වාර්තා අපනයනයට පෙර ශේෂ පෙන්වන්න."));
        var pick = new SaveFileDialog
        {
            Filter = "PDF (*.pdf)|*.pdf", FileName = $"MoneyFlow-{DateTime.Today:yyyyMMdd}.pdf",
            DefaultExt = ".pdf", AddExtension = true, OverwritePrompt = true
        };
        if (pick.ShowDialog(Host) != true || Private || locked) return;
        string target = pick.FileName;
        var details = $"{DateLabel(From)} - {DateLabel(To)}    /    {Currency}    /    " +
            Tr($"{rows.Count:N0} rows", $"පේළි {rows.Count:N0}");
        bool sinhala = Sinhala;
        int pages = UtilityWork("Saving report…", () => ReportPdf.Save(target, title, details, columns, rows, sinhala));
        if (!locked) Info(Tr($"Saved a {pages}-page PDF.", $"පිටු {pages}ක PDF වාර්තාව සුරකින ලදි."));
    }

    void CheckReportPdf(string root)
    {
        if (!demo || !smoke) throw new InvalidOperationException("Only the isolated smoke workspace can create sample reports.");
        var path = Path.Combine(root,"SampleReport.pdf");
        string[] columns = ["දිනය", "ගිණුම", "ගනුදෙනුව", "වෙනස", "ශේෂය"];
        var sample = Enumerable.Range(1,35).Select(i=>new[]
        {
            $"{i%28+1:00} Dec 2026",i%2==0?"බැංකු ගිණුම":"Wallet",
            i%4==0?"Household essentials and groceries - sample purchase":"ඉතුරුම් තැන්පතුව",
            "Rs. 1,200.00",$"Rs. {i*1200m:N2}"
        }).ToArray();
        int pages = ReportPdf.Save(path,"ගිණුම් ප්‍රකාශය","01 Dec 2026 - 31 Dec 2026    /    LKR    /    පේළි 35",columns,sample,true);
        if(pages<2 || new FileInfo(path).Length<5000) throw new InvalidDataException("PDF pagination failed.");
        var original=File.ReadAllBytes(path);
        try
        {
            ReportPdf.Save(path,"Invalid","Sample",columns,[["Too few columns"]],false);
            throw new InvalidDataException("Malformed rows were accepted.");
        }
        catch(ArgumentException){ }
        if(!original.AsSpan().SequenceEqual(File.ReadAllBytes(path))) throw new InvalidDataException("A failed export changed the previous PDF.");
    }
}

/// <summary>
/// A4 PDF pages contain losslessly compressed 144 dpi RGB images so Windows
/// shapes Sinhala glyphs locally. No fonts, text commands or user-supplied PDF
/// syntax are embedded. Only one rendered page is retained at a time.
/// </summary>
internal sealed class ReportPdf
{
    const int MaxPages = 200, MaxRows = 5000;
    const int Margin = 42, CellPadding = 8;
    const double Dpi = 144;
    readonly int widthPt, heightPt, pixelsWide, pixelsHigh;
    readonly double width, height, cellWidth;
    readonly string title, details;
    readonly string[] columns;
    readonly IReadOnlyList<string[]> rows;
    readonly bool sinhala;
    readonly Stream output;
    readonly List<long> offsets = [0,0,0];
    readonly List<int> pages = [];
    readonly Brush ink = new SolidColorBrush(Color.FromRgb(24,43,55));
    readonly Brush accent = new SolidColorBrush(Color.FromRgb(8,104,86));
    readonly Brush muted = new SolidColorBrush(Color.FromRgb(76,94,108));
    readonly Brush alternate = new SolidColorBrush(Color.FromRgb(241,246,247));
    readonly Brush line = new SolidColorBrush(Color.FromRgb(214,226,231));
    readonly Typeface normal;
    readonly Typeface strong;

    ReportPdf(Stream stream,string title,string details,string[] columns,IReadOnlyList<string[]> rows,bool sinhala)
    {
        output=stream;this.title=title;this.details=details;this.columns=columns;this.rows=rows;this.sinhala=sinhala;
        (widthPt,heightPt)=columns.Length>5?(842,595):(595,842);
        pixelsWide=widthPt*2; pixelsHigh=heightPt*2;
        width=widthPt*96d/72; height=heightPt*96d/72;
        cellWidth=(width-2*Margin)/columns.Length;
        var family=new FontFamily("Segoe UI, Nirmala UI, Iskoola Pota");
        normal=new(family,FontStyles.Normal,FontWeights.Normal,FontStretches.Normal);
        strong=new(family,FontStyles.Normal,FontWeights.SemiBold,FontStretches.Normal);
    }

    public static int Save(string path,string title,string details,string[] columns,IReadOnlyList<string[]> rows,bool sinhala)
    {
        if(!string.Equals(Path.GetExtension(path),".pdf",StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException(sinhala?"PDF ගොනු දිගුව භාවිත කරන්න.":"Use the .pdf extension.");
        if(columns.Length is <1 or >10 || rows.Count is 0 or >MaxRows || title.Length>200 || details.Length>400)
            throw new ArgumentException(sinhala?"මෙම වාර්තාව සඳහා කුඩා කාල පරාසයක් හෝ Excel තෝරන්න.":
                "Export up to 5,000 rows at a time. Narrow the period or use Excel.");
        string target=Path.GetFullPath(path);
        string temporary=Path.Combine(Path.GetDirectoryName(target)!, $".MoneyFlow-{Guid.NewGuid():N}.tmp");
        int pageCount=0;
        ExceptionDispatchInfo? failure=null;
        // WPF drawing objects belong to a single STA. A background worker may
        // call this method without gaining access to any desktop UI objects.
        var renderer=new Thread(()=>
        {
            try
            {
                using(var file=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {
                    pageCount=new ReportPdf(file,title,details,columns,rows,sinhala).Write();
                    file.Flush(true);
                }
                File.Move(temporary,target,true);
            }
            catch(Exception ex)
            {
                failure=ExceptionDispatchInfo.Capture(ex);
                try { File.Delete(temporary); } catch(IOException) { } catch(UnauthorizedAccessException) { }
            }
            finally { System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        }){IsBackground=true,Name="MoneyFlow PDF"};
        renderer.SetApartmentState(ApartmentState.STA);
        renderer.Start();renderer.Join();
        failure?.Throw();
        return pageCount;
    }

    ArgumentException TooLarge() => new(sinhala?"වාර්තාව ඉතා විශාලයි. කුඩා කාල පරාසයක් හෝ Excel තෝරන්න.":
        "This report exceeds the PDF page or cell limit. Choose a shorter period or Excel.");

    FormattedText Text(string value,double maxWidth,double size,Brush brush,bool bold=false)
    {
        if(value.Length>4096)throw TooLarge();
        return new FormattedText(value,CultureInfo.InvariantCulture,FlowDirection.LeftToRight,
            bold?strong:normal,size,brush,Dpi/96d){MaxTextWidth=maxWidth,Trimming=TextTrimming.None};
    }

    FormattedText[] Cells(string[] values,bool heading=false)
    {
        if(values.Length!=columns.Length)throw new ArgumentException(sinhala?"වාර්තාවේ තීරු පරීක්ෂා කරන්න.":"Check the report column count.");
        return values.Select(value=>Text(value,cellWidth-2*CellPadding,heading?12:12.5,heading?Brushes.White:ink,heading)).ToArray();
    }
    static double RowHeight(FormattedText[] values)=>Math.Ceiling(values.Max(t=>t.Height))+2*CellPadding;
    void DrawRow(DrawingContext canvas,FormattedText[] cells,double y,double h,Brush bg)
    {
        canvas.DrawRectangle(bg,null,new Rect(Margin,y,width-2*Margin,h));
        for(int i=0;i<cells.Length;i++)
        {
            var cell=cells[i];
            canvas.DrawText(cell,new Point(Margin+i*cellWidth+CellPadding,y+(h-cell.Height)/2));
        }
    }

    byte[] RenderPage(ref int index)
    {
        var page=new DrawingVisual();
        using(var canvas=page.RenderOpen())
        {
            canvas.DrawRectangle(Brushes.White,null,new Rect(0,0,width,height));
            var available=width-2*Margin;
            var brand=Text("MoneyFlow",available,18,accent,true);
            var report=Text(title,available,24,ink,true);
            var period=Text(details,available,12.5,muted);
            canvas.DrawText(brand,new Point(Margin,32));
            canvas.DrawText(report,new Point(Margin,67));
            double y=67+report.Height+6;
            canvas.DrawText(period,new Point(Margin,y));
            y+=period.Height+20;
            var header=Cells(columns,true);
            double h=RowHeight(header);
            DrawRow(canvas,header,y,h,accent);
            y+=h;
            int first=index;
            while(index<rows.Count)
            {
                var cells=Cells(rows[index]);
                h=RowHeight(cells);
                if(y+h>height-68)break;
                DrawRow(canvas,cells,y,h,index%2==0?Brushes.White:alternate);
                y+=h;
                index++;
            }
            if(index==first) throw TooLarge();
            canvas.DrawRectangle(line,null,new Rect(Margin,height-50,available,1));
            var footer=Text(sinhala?$"පේළි {first+1} - {index}":$"Rows {first+1} - {index}",available,11.5,muted);
            canvas.DrawText(footer,new Point(Margin,height-39));
            var number=Text((sinhala?"පිටුව ":"Page ")+(pages.Count+1),available,11.5,accent,true);
            number.TextAlignment=TextAlignment.Right;
            canvas.DrawText(number,new Point(Margin,height-39));
        }
        var bitmap=new RenderTargetBitmap(pixelsWide,pixelsHigh,Dpi,Dpi,PixelFormats.Pbgra32);
        bitmap.Render(page);
        var rgb=new FormatConvertedBitmap(bitmap,PixelFormats.Rgb24,null,0);
        int stride=pixelsWide*3;
        byte[] raw=GC.AllocateUninitializedArray<byte>(stride*pixelsHigh);
        rgb.CopyPixels(raw,stride,0);
        using var packed=new MemoryStream();
        using(var zip=new ZLibStream(packed,CompressionLevel.Fastest,true))zip.Write(raw);
        Array.Clear(raw);
        return packed.ToArray();
    }

    void Ascii(string text)=>output.Write(Encoding.ASCII.GetBytes(text));
    void Begin(int id)
    {
        if(id==offsets.Count) offsets.Add(output.Position);else offsets[id]=output.Position;
        Ascii($"{id} 0 obj\n");
    }
    int Write()
    {
        CultureInfo.CurrentCulture=CultureInfo.InvariantCulture;
        Ascii("%PDF-1.4\n%");
        output.Write([0xE2,0xE3,0xCF,0xD3,0x0A]);
        Begin(1);Ascii("<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        int index=0;
        while(index<rows.Count)
        {
            if(pages.Count>=MaxPages || output.Position>256L*1024*1024)throw TooLarge();
            var image=RenderPage(ref index);
            int id=offsets.Count;
            pages.Add(id);
            Begin(id);
            Ascii($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {widthPt} {heightPt}] /Resources << /XObject << /Image1 {id+1} 0 R >> >> /Contents {id+2} 0 R >>\nendobj\n");
            Begin(id+1);
            Ascii($"<< /Type /XObject /Subtype /Image /Width {pixelsWide} /Height {pixelsHigh} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /FlateDecode /Length {image.Length} >>\nstream\n");
            output.Write(image);
            Ascii("\nendstream\nendobj\n");
            Begin(id+2);
            var draw=$"q {widthPt} 0 0 {heightPt} 0 0 cm /Image1 Do Q\n";
            Ascii($"<< /Length {draw.Length} >>\nstream\n{draw}endstream\nendobj\n");
        }
        Begin(2);
        Ascii($"<< /Type /Pages /Count {pages.Count} /Kids [{string.Join(" ",pages.Select(id=>$"{id} 0 R"))}] >>\nendobj\n");
        long xref=output.Position;
        Ascii($"xref\n0 {offsets.Count}\n0000000000 65535 f \n");
        foreach(var offset in offsets.Skip(1))Ascii($"{offset:0000000000} 00000 n \n");
        Ascii($"trailer\n<< /Size {offsets.Count} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return pages.Count;
    }
}
