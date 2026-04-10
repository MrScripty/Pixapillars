namespace Pixapillars.Models;

public sealed record PromptPage(
    string Id,
    string Prompt,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record ImageRecord(
    string Id,
    string PageId,
    string LocalPath,
    string ThumbnailPath,
    int? Seed,
    bool IsHearted,
    IReadOnlyList<string> GroupIds,
    DateTimeOffset CreatedAt);

public sealed record PageGenerationSettings(
    string PageId,
    SeedMode SeedMode,
    int BaseSeed,
    int NextSeedOffset,
    DateTimeOffset UpdatedAt);

public sealed record ImageGroup(
    string Id,
    string Name,
    DateTimeOffset CreatedAt);

public sealed record GenerationJob(
    string Id,
    string PageId,
    string SessionId,
    string? RunId,
    string Prompt,
    GenerationJobState State,
    string? StatusMessage,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record SessionHandle(
    string SessionId,
    string WorkflowId,
    bool KeepAlive,
    DateTimeOffset CreatedAt);

public sealed record AppSnapshot(
    IReadOnlyList<PromptPage> Pages,
    IReadOnlyList<ImageGroup> Groups,
    IReadOnlyList<ImageRecord> Images,
    IReadOnlyList<GenerationJob> Jobs,
    IReadOnlyList<SessionHandle> Sessions,
    IReadOnlyList<PageGenerationSettings> PageGenerationSettings,
    string? CurrentPageId,
    string? CurrentGroupFilterId,
    DateTimeOffset GeneratedAt);

public sealed record AppStateDocument(
    IReadOnlyList<PromptPage> Pages,
    IReadOnlyList<ImageGroup> Groups,
    IReadOnlyList<ImageRecord> Images,
    IReadOnlyList<GenerationJob> Jobs,
    IReadOnlyList<SessionHandle> Sessions,
    IReadOnlyList<PageGenerationSettings> PageGenerationSettings,
    string? CurrentPageId,
    string? CurrentGroupFilterId,
    DateTimeOffset SavedAt);

public sealed record GenerationSubmissionResult(
    bool Success,
    string Message,
    GenerationJob? Job);

public enum GenerationJobState
{
    Queued = 0,
    Running = 1,
    Completed = 2,
    Failed = 3,
    Cancelled = 4,
}

public enum FeedGenerationState
{
    Idle = 0,
    Filling = 1,
    Cancelling = 2,
    Cancelled = 3,
    Failed = 4,
}

public enum SeedMode
{
    Auto = 0,
    Fixed = 1,
    Randomize = 2,
}
