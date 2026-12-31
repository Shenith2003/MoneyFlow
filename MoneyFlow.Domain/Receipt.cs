namespace MoneyFlow.Domain;

public sealed record Receipt(string Name,byte[] Content)
{
    public const int MaximumBytes=16*1024*1024;
    public static readonly string[] Extensions=[".jpg",".jpeg",".png",".webp",".pdf",".csv",".xlsx"];
    public void Validate()
    {
        Rules.Require(Name.Length is >0 and <=200 && Name==Path.GetFileName(Name)
            && !Name.Contains('\\') && !Name.Contains(':') && !Name.Any(char.IsControl)
            && Name.IndexOfAny(Path.GetInvalidFileNameChars())<0 && Extensions.Contains(Path.GetExtension(Name),StringComparer.OrdinalIgnoreCase),
            "Choose a receipt image, PDF, CSV or Excel workbook.");
        Rules.Require(Content.Length is >0 and <=MaximumBytes,"Choose a non-empty attachment up to 16 MB.");
    }
}
