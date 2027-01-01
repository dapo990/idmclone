using IdmClone.Core.Models;

namespace IdmClone.Core.Manager;

public static class QueueScheduleEvaluator
{
    public static bool TryParseTime(string? hhmm, out int hour, out int minute)
    {
        hour = 0;
        minute = 0;
        if (string.IsNullOrWhiteSpace(hhmm))
            return false;

        var parts = hhmm.Trim().Split(':');
        if (parts.Length != 2)
            return false;

        if (!int.TryParse(parts[0], out hour) || !int.TryParse(parts[1], out minute))
            return false;

        return hour is >= 0 and <= 23 && minute is >= 0 and <= 59;
    }

    public static bool ShouldTriggerStart(DownloadQueue queue, DateTime localNow)
    {
        if (!queue.StartAtEnabled)
            return false;

        if (!TryParseTime(queue.StartTime, out int hour, out int minute))
            return false;

        if (localNow.Hour != hour || localNow.Minute != minute)
            return false;

        var minuteKey = new DateTime(localNow.Year, localNow.Month, localNow.Day, localNow.Hour, localNow.Minute, 0);
        if (queue.LastTriggeredStartMinute == minuteKey)
            return false;

        if (queue.StartOnceOnDate)
        {
            if (!DateOnly.TryParse(queue.StartDate, out var targetDate))
                return false;
            return targetDate == DateOnly.FromDateTime(localNow);
        }

        return queue.RepeatDaysOfWeek.Contains((int)localNow.DayOfWeek);
    }

    public static bool ShouldTriggerStop(DownloadQueue queue, DateTime localNow)
    {
        if (!queue.StopAtEnabled)
            return false;

        if (!TryParseTime(queue.StopTime, out int hour, out int minute))
            return false;

        if (localNow.Hour != hour || localNow.Minute != minute)
            return false;

        var minuteKey = new DateTime(localNow.Year, localNow.Month, localNow.Day, localNow.Hour, localNow.Minute, 0);
        return queue.LastTriggeredStopMinute != minuteKey;
    }
}