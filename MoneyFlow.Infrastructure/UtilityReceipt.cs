using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using MoneyFlow.Application;

namespace MoneyFlow.Infrastructure;

public record ReceiptFields(string Merchant, long? Total)
{
    public static ReceiptFields Parse(string text)
    {
        var lines = text.Split(['\n', '\r'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var amounts = new HashSet<long>();
        foreach (var line in lines)
        {
            var match = Regex.Match(line,
                @"^(?:(?:grand |net )?total(?: amount)?|amount due|මුළු මුදල|එකතුව)\s*[:=-]?\s*(?:Rs\.?|LKR)?\s*([0-9,]+(?:\.[0-9]{1,2})?)\s*$",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (!match.Success) continue;
            try { amounts.Add(Finance.Parse(match.Groups[1].Value)); }
            catch (ArgumentException) { /* Unclear OCR result. Leave manual entry available. */ }
        }
        string merchant = lines.FirstOrDefault() ?? "";
        return new(merchant[..Math.Min(merchant.Length, 100)], amounts.Count == 1 ? amounts.Single() : null);
    }
}

/// <summary>Optional local Tesseract 5. No shell, downloads, arbitrary executable paths or receipt file arguments.</summary>
public static class ReceiptReader
{
    static string Home => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Tesseract-OCR");
    static string Exe => Path.Combine(Home, "tesseract.exe");
    static string Models => Path.Combine(Home, "tessdata");
    static bool Trusted(string path) => Path.IsPathFullyQualified(path) && (Directory.Exists(path) || File.Exists(path))
        && !File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);
    public static bool Available => OperatingSystem.IsWindows() && Trusted(Home) && Trusted(Exe)
        && Trusted(Models) && Trusted(Path.Combine(Models, "eng.traineddata"));

    public static async Task<string> ReadAsync(byte[] png, bool sinhala, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        if (!Available) throw new InvalidOperationException("Tesseract OCR with English data is unavailable.");
        if (png.Length > 32 * 1024 * 1024 || !png.AsSpan().StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
            throw new InvalidDataException("Supply a PNG under 32 MB.");
        string language = sinhala && Trusted(Path.Combine(Models, "sin.traineddata")) ? "eng+sin" : "eng";
        var options = new ProcessStartInfo
        {
            FileName = Exe, WorkingDirectory = Home, UseShellExecute = false, CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden, RedirectStandardInput = true, RedirectStandardOutput = true,
            RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8,
            ArgumentList = { "stdin", "stdout", "--tessdata-dir", Models, "-l", language, "--psm", "6" }
        };
        options.Environment["OMP_THREAD_LIMIT"] = "2";
        options.Environment["PATH"] = Home + ";" + Environment.SystemDirectory;
        options.Environment.Remove("TESSDATA_PREFIX");
        using var process = Process.Start(options) ?? throw new InvalidOperationException("Cannot start OCR.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var diagnostics = process.StandardError.BaseStream.CopyToAsync(Stream.Null, timeout.Token);
            await process.StandardInput.BaseStream.WriteAsync(png, timeout.Token);
            process.StandardInput.Close();
            await process.WaitForExitAsync(timeout.Token);
            await diagnostics;
            if (process.ExitCode != 0) throw new InvalidOperationException("The local recognition engine could not read this image.");
            string text = await output;
            return text[..Math.Min(text.Length, 16_384)].Trim();
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            throw new TimeoutException("Recognition exceeded 30 seconds. Try cropping the receipt.");
        }
        finally { if (!process.HasExited) process.Kill(entireProcessTree: true); }
    }
}
