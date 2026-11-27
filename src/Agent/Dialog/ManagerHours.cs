namespace Agent.Dialog;

/// <summary>
/// Working hours of the managers, configuration <c>Agent:ManagerHours</c> (T-545: organizers 27.11 — managers answer only
/// in working hours). Outside them a handoff tells the client when the answer comes and offers to leave an e-mail.
/// </summary>
public sealed class ManagerHours
{
    /// <summary>Working days, Monday = 1 … Sunday = 7: «1-5» or «1,2,3,4,5». Empty — no hours, managers are always «on».</summary>
    public string Days { get; set; } = "";

    public TimeOnly From { get; set; } = new(9, 0);

    public TimeOnly To { get; set; } = new(18, 0);

    /// <summary>Offset of the managers' time from UTC. ponytail: fixed offset, enough for Moscow (no DST); a TZ id if needed.</summary>
    public TimeSpan UtcOffset { get; set; } = TimeSpan.FromHours(3);

    /// <summary>The hours as the client reads them: «по будням с 9:00 до 18:00 по Москве».</summary>
    public string Label { get; set; } = "";

    public bool IsOpen(DateTimeOffset now)
    {
        var days = ParseDays(Days);
        if (days.Count == 0)
        {
            return true;
        }

        var local = now.ToOffset(UtcOffset);
        var day = local.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)local.DayOfWeek;
        var time = TimeOnly.FromTimeSpan(local.TimeOfDay);
        return days.Contains(day) && time >= From && time < To;
    }

    /// <summary>What the client reads after a handoff outside the hours; null in working hours.</summary>
    public string? AfterHoursNote(DateTimeOffset now) => IsOpen(now)
        ? null
        : $"Сейчас нерабочее время: менеджеры отвечают {Label}. Ответ придёт сюда, в этот чат, в начале рабочего дня. " +
          "Если удобнее получить ответ на почту, напишите ваш e-mail — менеджер увидит его в обращении.";

    private static HashSet<int> ParseDays(string days)
    {
        var result = new HashSet<int>();
        foreach (var part in days.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var range = part.Split('-', StringSplitOptions.TrimEntries);
            if (range.Length == 2 && int.TryParse(range[0], out var a) && int.TryParse(range[1], out var b))
            {
                for (var d = a; d <= b; d++)
                {
                    result.Add(d);
                }
            }
            else if (int.TryParse(part, out var d))
            {
                result.Add(d);
            }
        }

        return result;
    }
}
