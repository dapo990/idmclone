using System.Text.Json.Serialization;

namespace IdmClone.Core.Models;

public sealed class DownloadQueue
{
    public const string MainQueueName = "Main Download Queue";

    public string Name { get; set; } = MainQueueName;
    public bool IsSystemQueue { get; set; }
    public int MaxConcurrentDownloads { get; set; } = 3;

    public bool StartAtEnabled { get; set; }
    public string StartTime { get; set; } = "02:00";
    public bool StartOnceOnDate { get; set; }
    public string? StartDate { get; set; }
    public List<int> RepeatDaysOfWeek { get; set; } = new() { 0, 1, 2, 3, 4, 5, 6 };

    public bool StopAtEnabled { get; set; }
    public string StopTime { get; set; } = "06:00";

    public CompletionPowerAction CompletionAction { get; set; } = CompletionPowerAction.None;
    public bool ForcePowerAction { get; set; }

    public List<string> OrderedItemIds { get; set; } = new();

    [JsonIgnore]
    public DateTime? LastTriggeredStartMinute { get; set; }

    [JsonIgnore]
    public DateTime? LastTriggeredStopMinute { get; set; }

    public DownloadQueue Clone() => new()
    {
        Name = Name,
        IsSystemQueue = IsSystemQueue,
        MaxConcurrentDownloads = MaxConcurrentDownloads,
        StartAtEnabled = StartAtEnabled,
        StartTime = StartTime,
        StartOnceOnDate = StartOnceOnDate,
        StartDate = StartDate,
        RepeatDaysOfWeek = new List<int>(RepeatDaysOfWeek),
        StopAtEnabled = StopAtEnabled,
        StopTime = StopTime,
        CompletionAction = CompletionAction,
        ForcePowerAction = ForcePowerAction,
        OrderedItemIds = new List<string>(OrderedItemIds),
        LastTriggeredStartMinute = LastTriggeredStartMinute,
        LastTriggeredStopMinute = LastTriggeredStopMinute
    };
}