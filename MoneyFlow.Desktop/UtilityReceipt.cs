using Microsoft.Win32;
using MoneyFlow.Application;
using MoneyFlow.Domain;
using MoneyFlow.Infrastructure;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MoneyFlow.Desktop;

public partial class MainWindow
{
    void ReadReceipt()
    {
        if (Private) { Info("Show balances before reviewing receipts."); return; }
        var accounts = Accounts().Where(a => a.Currency == Currency && a.Spendable && !a.Physical).ToList();
        if (accounts.Count == 0) { Info("Add an active cash or bank account for this currency."); return; }
        var open = new OpenFileDialog { Filter = Tr("JPEG and PNG receipts", "JPEG සහ PNG රිසිට්පත්") + "|*.jpg;*.jpeg;*.png" };
        if (open.ShowDialog(Host) != true) return;
        string path = open.FileName;
        if (new Uri(path).IsUnc || new DriveInfo(Path.GetPathRoot(path)!).DriveType == DriveType.Network)
            throw new ArgumentException("Choose an image on a local drive.");
        var image = UtilityWork("Preparing receipt…", () =>
        {
            using var file = File.OpenRead(path);
            if (file.Length > 16 * 1024 * 1024) throw new InvalidDataException("Choose a receipt below 16 MB.");
            var decoder = BitmapDecoder.Create(file, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            if (decoder is not JpegBitmapDecoder and not PngBitmapDecoder)
                throw new InvalidDataException("Choose a JPEG or PNG receipt.");
            var source = decoder.Frames.First();
            if ((long)source.PixelWidth * source.PixelHeight > 24_000_000) throw new InvalidDataException("Resize this receipt below 24 megapixels.");
            using var stream = File.OpenRead(path);
            var pixels = new BitmapImage();
            pixels.BeginInit();
            pixels.CacheOption = BitmapCacheOption.OnLoad;
            pixels.StreamSource = stream;
            if (source.PixelWidth > source.PixelHeight) pixels.DecodePixelWidth = Math.Min(source.PixelWidth, 2800);
            else pixels.DecodePixelHeight = Math.Min(source.PixelHeight, 2800);
            pixels.EndInit();
            pixels.Freeze();
            return pixels;
        });
        var name = Box();
        var amount = Box();
        var profiles = Db.Profiles().ToDictionary(x => x.Id, x => x.Name);
        var selected = Pick(accounts.Select(a => $"{a.Name} · {profiles[a.ProfileId]}"));
        var when = Day();
        var results = Box();
        results.Height = 140;
        results.IsReadOnly = true;
        results.TextWrapping = TextWrapping.Wrap;
        results.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        var controls = Stack(Field("Paid from", selected), Field("Merchant", name), Field($"{Local("Total")} · {Currency}", amount), Field("Date", when));
        if (ReceiptReader.Available)
        {
            Append(controls, [Row(Btn("Read with local OCR", () =>
            {
                bool useSinhala = Sinhala;
                var text = UtilityWork("Reading receipt locally…", () =>
                {
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(new FormatConvertedBitmap(image, PixelFormats.Gray8, null, 0)));
                    using var png = new MemoryStream();
                    encoder.Save(png);
                    return ReceiptReader.ReadAsync(png.ToArray(), useSinhala).GetAwaiter().GetResult();
                });
                results.Text = text.Length == 0 ? Local("No text recognized.") : text;
                var fields = ReceiptFields.Parse(text);
                if (name.Text == "") name.Text = fields.Merchant;
                if (amount.Text == "" && fields.Total.HasValue) amount.Text = Finance.Units(fields.Total.Value);
            })), results], 10, 0);
        }
        var preview = new Image { Source = image, Stretch = Stretch.Uniform, MaxHeight = 490 };
        Posting? draft = null;
        if (Dialog(Local("Review receipt"), Stack(Pair(preview, controls),
            Txt(Tr("Verify the merchant, amount, account and date. A copy of the image will be attached when you post the expense.",
                "වෙළෙන්දා, මුදල, ගිණුම හා දිනය තහවුරු කරන්න. වියදම සටහන් කරන විට රූපයේ පිටපතක් අමුණනු ලැබේ."), 13, Muted)), () =>
        {
            var account = accounts[selected.SelectedIndex];
            draft = new Posting(Kind.Expense, account.Id, Amount(amount),
                when.SelectedDate ?? throw new ArgumentException("Choose a date."),
                Category: Categorizer.Suggest(name.Text, false), Party: name.Text.Trim(), Attachment: Path.GetFileName(path))
                { NewReceipt = ReadChosenReceipt(path) };
        }, "Review expense", 800)) EditTransaction(draft!);
    }
}
