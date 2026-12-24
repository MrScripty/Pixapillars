namespace Pixapillars.Pumas;

/// <summary>
/// Asks again while Pumas says it can't take a request yet. An outcome that may
/// already have happened is never asked for a second time.
/// </summary>
public sealed class Patience(Action<PumasFailure, TimeSpan> waiting, Func<TimeSpan, CancellationToken, Task>? delay = null)
{
    /// <summary>Attempts at one request that Pumas keeps turning away, about ten minutes.</summary>
    public const int MaxAttempts = 24;

    /// <summary>A model that is restarting is missing for a few seconds; one that was unloaded stays away.</summary>
    public const int MaxAttemptsWithoutModel = 5;

    private static readonly TimeSpan MaxDelay = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan MaxRetryAfter = TimeSpan.FromMinutes(2);
    private readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? Task.Delay;

    public async Task<PumasOutcome> AskAsync(Func<Task<PumasOutcome>> request, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            var outcome = await request();
            if (outcome is not PumasFailure failure || !CanRetry(failure, attempt))
            {
                return outcome;
            }

            var backoff = TimeSpan.FromSeconds(Math.Min(MaxDelay.TotalSeconds, Math.Pow(2, attempt)));
            var wait = failure.RetryAfter is { } asked && asked > backoff && asked <= MaxRetryAfter ? asked : backoff;
            waiting(failure, wait);
            await _delay(wait, cancellationToken);
        }
    }

    private static bool CanRetry(PumasFailure failure, int attempt) =>
        failure.IsTemporary ? attempt < MaxAttempts : failure.ModelIsGone && attempt < MaxAttemptsWithoutModel;
}
