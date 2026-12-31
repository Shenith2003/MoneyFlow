namespace MoneyFlow.Application;

/// <summary>Category names may include subcategories separated by a spaced slash.</summary>
public static class CategoryFilter
{
    const string Separator = " / ";

    public static bool Matches(string value, string filter) =>
        value.Equals(filter, StringComparison.OrdinalIgnoreCase) ||
        value.StartsWith(filter + Separator, StringComparison.OrdinalIgnoreCase);

    public static IEnumerable<string> Labels(IEnumerable<string> categories)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var category in categories)
        {
            int index = category.IndexOf(Separator, StringComparison.Ordinal);
            while (index > 0)
            {
                var parent = category[..index];
                if (seen.Add(parent)) yield return parent;
                index = category.IndexOf(Separator, index + Separator.Length, StringComparison.Ordinal);
            }
            if (seen.Add(category)) yield return category;
        }
    }
}
