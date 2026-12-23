using System.Diagnostics.Metrics;
using TaskService.Database;

namespace TaskService;

public sealed class WorkerJobMetrics
{
    private readonly Counter<long> attempts;
    private readonly Histogram<double> firstAttemptDelay;

    public WorkerJobMetrics(IMeterFactory meters)
    {
        var meter = meters.Create(ReleaseGate.MeterName);
        attempts = meter.CreateCounter<long>("taskservice.worker.attempts", "{attempt}");
        firstAttemptDelay = meter.CreateHistogram<double>("taskservice.worker.first_attempt_delay", "s");
    }

    internal void Record(Outbox job, DateTimeOffset initiallyDue, DateTimeOffset started, bool quarantined = false)
    {
        // Callers select a fixed job kind in SQL. Never attach job, user or tenant identifiers.
        var queue = new KeyValuePair<string, object?>("queue", job.Kind);
        if (job.Attempts == 1)
            firstAttemptDelay.Record(Math.Max(0, (started - initiallyDue).TotalSeconds), queue);
        var result = job.CompletedAt is not null ? (quarantined ? "quarantined" : "completed") :
            job.DeadAt is not null ? "dead_letter" : "retry";
        attempts.Add(1, queue, new KeyValuePair<string, object?>("outcome", result));
    }
}
