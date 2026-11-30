using System.Text.Json;
using Microsoft.Win32;

namespace InternetTrafficMonitor.Core;

public sealed record WebsiteSchedule(Guid Id, string Owner, int Days, int StartMinutes, int EndMinutes)
{
    public static bool IsValid(int days, int startMinutes, int endMinutes) =>
        days is > 0 and <= 127 && startMinutes is >= 0 and < 1440 && endMinutes is >= 0 and < 1440 &&
        startMinutes != endMinutes;

    public bool IsActive(DateTime local)
    {
        int minute = local.Hour * 60 + local.Minute;
        int weekday = (int)local.DayOfWeek;
        bool selectedToday = (Days & (1 << weekday)) != 0;
        if (StartMinutes < EndMinutes)
            return selectedToday && minute >= StartMinutes && minute < EndMinutes;
        bool selectedYesterday = (Days & (1 << ((weekday + 6) % 7))) != 0;
        return (selectedToday && minute >= StartMinutes) || (selectedYesterday && minute < EndMinutes);
    }

    public static WebsiteSchedule? Read()
    {
        if (Registry.GetValue(WebsiteFilter.StatePath, "WebsiteSchedule", null) is not string saved)
            return null;
        var schedule = JsonSerializer.Deserialize<WebsiteSchedule>(saved, JsonSerializerOptions.Web);
        return schedule is not null && schedule.Id != Guid.Empty && !string.IsNullOrEmpty(schedule.Owner) &&
            IsValid(schedule.Days, schedule.StartMinutes, schedule.EndMinutes) ? schedule : null;
    }

    public string ReadStatus()
    {
        string prefix = Id.ToString("N") + "|";
        return Registry.GetValue(WebsiteFilter.StatePath, "WebsiteScheduleStatus", null) is string value &&
            value.StartsWith(prefix, StringComparison.Ordinal) ? value[prefix.Length..] : "Waiting for the Windows service.";
    }

    public void SetStatus(string status)
    {
        string value = Id.ToString("N") + "|" + status;
        if (!Equals(Registry.GetValue(WebsiteFilter.StatePath, "WebsiteScheduleStatus", null), value))
            Registry.SetValue(WebsiteFilter.StatePath, "WebsiteScheduleStatus", value);
    }

    public static Task<WebsiteFilterResult> ChangeAsync(int days = 0, int startMinutes = 0, int endMinutes = 0) =>
        days == 0 ? WebsiteFilter.ChangeAsync("schedule-clear") :
        IsValid(days, startMinutes, endMinutes)
            ? WebsiteFilter.ChangeAsync("schedule-set", schedule: new { days, startMinutes, endMinutes })
            : Task.FromResult(WebsiteFilterResult.Failed);
}
