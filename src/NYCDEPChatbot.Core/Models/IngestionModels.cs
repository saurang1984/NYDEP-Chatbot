using System.Collections.Concurrent;
using System.Text.Json.Serialization;

namespace NYCDEPChatbot.Core.Models;

public enum IngestionState
{
    Idle,
    Running,
    Succeeded,
    CompletedWithErrors,
    Failed,
    Cancelled,
}

/// <summary>Summary of one ingestion run. Exposed by GET /api/admin/ingestion/status.</summary>
public sealed class IngestionRunReport
{
    public string RunId { get; init; } = Guid.NewGuid().ToString("n");
    public string Trigger { get; init; } = "manual";
    public DateTimeOffset StartedUtc { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? CompletedUtc { get; set; }
    public IngestionState State { get; set; } = IngestionState.Running;

    public int UrlsDiscovered { get; set; }
    public int PagesFetched { get; set; }
    public int DocumentsFetched { get; set; }
    public int Added { get; set; }
    public int Updated { get; set; }
    public int Unchanged { get; set; }
    public int Duplicates { get; set; }
    public int SourcesDeleted { get; set; }
    public int ChunksUploaded { get; set; }
    public int ChunksDeleted { get; set; }
    public int Skipped { get; set; }
    public int BlockedByRobots { get; set; }
    public int Failed { get; set; }
    public bool DeletionSkippedForSafety { get; set; }
    public string? FailureReason { get; set; }

    /// <summary>Canonical URLs that failed transiently in this run; their indexed content is retained.</summary>
    [JsonIgnore]
    public ConcurrentBag<string> FailedCanonicalUrls { get; } = [];

    /// <summary>Most recent errors (capped) for diagnostics. Never contains user data.</summary>
    public List<string> RecentErrors { get; } = [];

    public void AddError(string message, int cap = 50)
    {
        lock (RecentErrors)
        {
            if (RecentErrors.Count < cap)
            {
                RecentErrors.Add(message);
            }
        }
    }
}

public sealed record IngestionStatus(
    bool IsRunning,
    IngestionRunReport? CurrentRun,
    IngestionRunReport? LastCompletedRun,
    long? IndexedChunkCount,
    DateTimeOffset? NextScheduledRunUtc);
