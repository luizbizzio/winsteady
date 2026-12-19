using WinSteady.Core;

namespace WinSteady.Windows;

// Shared data contract only. The design build never links the worker or its storage.
public static partial class Running
{
    public record Activity(Job Job, int? Percent, DateTimeOffset Updated, DateTimeOffset? Started = null,
        DateTimeOffset? LastProgress = null)
    {
        public bool ProgressOverdue(DateTimeOffset now) =>
            (LastProgress ?? Started) is { } last && now - last >= TimeSpan.FromMinutes(15);
    }
}
