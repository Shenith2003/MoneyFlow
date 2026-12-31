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
        var (image,receipt) = UtilityWork("Preparing receipt…", () =>
        {
            // Decode, recognize and store exactly the bytes the user reviewed.
            var original=ReadChosenReceipt(path);
            using var file=new MemoryStream(original.Content,writable:false);
            var decoder = BitmapDecoder.Create(file, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            if (decoder is not JpegBitmapDecoder and not PngBitmapDecoder)
                throw new InvalidDataException("Choose a JPEG or PNG receipt.");
            var source = decoder.Frames.First();
            if ((long)source.PixelWidth * source.PixelHeight > 24_000_000) throw new InvalidDataException("Resize this receipt below 24 megapixels.");
            using var stream = new MemoryStream(original.Content,writable:false);
            var pixels = new BitmapImage();
            pixels.BeginInit();
            pixels.CacheOption = BitmapCacheOption.OnLoad;
            pixels.StreamSource = stream;
            if (source.PixelWidth > source.PixelHeight) pixels.DecodePixelWidth = Math.Min(source.PixelWidth, 2800);
            else pixels.DecodePixelHeight = Math.Min(source.PixelHeight, 2800);
            pixels.EndInit();
            pixels.Freeze();
            return (pixels,original);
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
        if (OfflineOcr.Available)
        {
            CancellationTokenSource? active = null;
            Button read = null!;
            async void ReadOrCancel()
            {
                if (active != null) { active.Cancel(); return; }
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                active = timeout;
                try
                {
                    bool useSinhala = Sinhala;
                    read.Content = Tr("Cancel reading", "කියවීම නවත්වන්න");
                    results.Text = Local("Reading receipt locally…");
                    var text = await Task.Run(() => OfflineOcr.ReadAsync(image, useSinhala, timeout.Token));
                    timeout.Token.ThrowIfCancellationRequested();
                    if (!read.IsLoaded || Private) return;
                    results.Text = text.Length == 0
                        ? Tr("No text recognized. Enter the details manually.", "පෙළ හඳුනාගත නොහැකි විය. විස්තර අතින් ඇතුළත් කරන්න.")
                        : text;
                    var fields = ReceiptFields.Parse(text);
                    if (name.Text == "") name.Text = fields.Merchant;
                    if (amount.Text == "" && fields.Total.HasValue) amount.Text = Finance.Units(fields.Total.Value);
                }
                catch (OperationCanceledException)
                {
                    results.Text = Tr("Reading stopped. Enter the details manually or try again.",
                        "කියවීම නවත්වා ඇත. විස්තර අතින් ඇතුළත් කරන්න හෝ නැවත උත්සාහ කරන්න.");
                }
                catch (Exception)
                {
                    // Keep manual review available if an optional local recognition engine fails.
                    results.Text = Tr("Could not read this image. Enter the details manually.",
                        "රූපය කියවීමට නොහැකි විය. විස්තර අතින් ඇතුළත් කරන්න.");
                }
                finally
                {
                    active = null;
                    read.Content = Local("Read with local OCR");
                }
            }
            read = Btn("Read with local OCR", ReadOrCancel);
            read.Unloaded += (_, _) => active?.Cancel();
            Append(controls, [Row(read), results], 10, 0);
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
                Category: Categorizer.Suggest(name.Text, false), Party: name.Text.Trim(), Attachment: receipt.Name)
                { NewReceipt = receipt };
        }, "Review expense", 800)) EditTransaction(draft!);
    }
}
