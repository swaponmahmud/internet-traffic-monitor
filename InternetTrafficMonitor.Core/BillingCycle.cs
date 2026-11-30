namespace InternetTrafficMonitor.Core;

public static class BillingCycle
{
    public static DateOnly Start(DateOnly today, int day)
    {
        var month = new DateOnly(today.Year, today.Month, 1);
        int days = DateTime.DaysInMonth(month.Year, month.Month);
        if (today.Day < Math.Min(day, days) && month > DateOnly.MinValue)
            month = month.AddMonths(-1);
        return month.AddDays(Math.Min(day, DateTime.DaysInMonth(month.Year, month.Month)) - 1);
    }

    public static int AlertLevel(long bytes, decimal limitGb)
    {
        if (limitGb <= 0)
            return 0;
        decimal ratio = bytes / (limitGb * 1_000_000_000m);
        return ratio >= 1 ? 100 : ratio >= 0.8m ? 80 : 0;
    }
}
