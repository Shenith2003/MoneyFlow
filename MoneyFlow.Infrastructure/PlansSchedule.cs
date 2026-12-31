namespace MoneyFlow.Infrastructure;

public enum Cycle { Once, Daily, Weekly, Monthly, Quarterly, Yearly, CustomDays, Weeks52 }

public sealed record Occurrence(int Index, DateTime Due, long Amount);

/// <summary>
/// Date-only schedules in local calendar time. Every month is anchored to the
/// original day (31 Jan → 28 Feb → 31 Mar). A schedule never writes a journal.
/// </summary>
public sealed record Schedule(DateTime Start, long Amount, Cycle Cycle = Cycle.Once,
    DateTime? End = null, int Interval = 1, long Increase = 0)
{
    public Schedule Validate()
    {
        if (End?.Date < Start.Date) throw new ArgumentException("The end date precedes the first due date.");
        if (Amount <= 0 || Increase < 0 || Interval is < 1 or > 3650 || !Enum.IsDefined(Cycle))
            throw new ArgumentException("Enter a positive amount, non-negative increase and a valid interval.");
        return this;
    }

    public IEnumerable<Occurrence> Until(DateTime through)
    {
        Validate();
        var limit = End is { } stop && stop < through ? stop.Date : through.Date;
        var first = Start.Date;
        if (first > limit) yield break;
        int months = Cycle switch { Cycle.Monthly => 1, Cycle.Quarterly => 3, Cycle.Yearly => 12, _ => 0 };
        int days = Cycle switch { Cycle.Weekly or Cycle.Weeks52 => 7, Cycle.CustomDays => Interval, _ => 1 };
        int last = months == 0 ? (limit - first).Days / days
            : ((limit.Year - first.Year) * 12 + limit.Month - first.Month) / months;
        if (Cycle == Cycle.Once) last = 0;
        if (Cycle == Cycle.Weeks52) last = Math.Min(51, last);
        for (int i = 0; i <= last; i++)
        {
            var date = months == 0 ? first.AddDays(i * days) : first.AddMonths(i * months);
            if (date > limit) yield break;
            yield return new(i, date, checked(Amount + i * (Cycle == Cycle.Weeks52 ? Amount : Increase)));
        }
    }

    // A normalized run rate. It is never added to spending.
    public decimal AnnualRate => Cycle switch
    {
        Cycle.Yearly => Amount,
        Cycle.Quarterly => Amount * 4m,
        Cycle.Monthly => Amount * 12m,
        Cycle.Weekly => Amount * 52m,
        Cycle.Daily => Amount * 365m,
        Cycle.CustomDays => Amount * 365m / Interval,
        _ => 0
    };
}

public record SavingsCheck(DateTime Start, DateTime End, long Expected, long Actual, bool Complete)
{
    public string Status => Actual >= Expected ? "Met" : Complete ? "Missed" : "Open";
}

public record SavingsProgress(IReadOnlyList<SavingsCheck> Periods, decimal DailyAverage,
    int Streak, DateTime? Forecast)
{
    public long Expected => Periods.Sum(p => p.Expected);
    public long Actual => Periods.Sum(p => p.Actual);
    public int Missed => Periods.Count(p => p.Status == "Missed");

    public static SavingsProgress Calculate(Schedule schedule, DateTime through,
        IEnumerable<(DateTime Date, long Amount)> contributions, long? remaining)
    {
        var today = through.Date;
        var end = schedule.End?.Date is { } stop && stop < today ? stop : today;
        if (schedule.Cycle == Cycle.Weeks52 && (end - schedule.Start.Date).Days > 363)
            end = schedule.Start.Date.AddDays(363);
        var dates = schedule.Until(end).ToArray();
        var actual = contributions.Where(c => c.Date.Date >= schedule.Start.Date && c.Date.Date <= end)
            .OrderBy(c => c.Date).ToArray();
        int streak = 0, n = 0;
        var checks = new List<SavingsCheck>(dates.Length);
        for (int i = 0; i < dates.Length; i++)
        {
            long total = 0;
            var finish = i < dates.Length - 1 ? dates[i + 1].Due.AddDays(-1) : end;
            while (n < actual.Length && actual[n].Date.Date <= finish) total = checked(total + actual[n++].Amount);
            checks.Add(new(dates[i].Due, finish, dates[i].Amount, total, finish < today));
            if (total >= dates[i].Amount) streak++;
            else if (finish < today) streak = 0;
        }
        decimal average = (decimal)actual.Sum(c => c.Amount) / Math.Max(1, (end - schedule.Start.Date).Days + 1);
        return new(checks, average, streak, Estimate(today, average, remaining));
    }

    public static DateTime? Estimate(DateTime today, decimal average, decimal? remaining)
    {
        if (remaining is null) return null;
        if (remaining <= 0) return today.Date;
        if (average <= 0) return null;
        var days = decimal.Ceiling(remaining.Value / average);
        return days > (DateTime.MaxValue.Date - today.Date).Days ? null : today.Date.AddDays((int)days);
    }
}
