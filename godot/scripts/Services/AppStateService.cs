using Pixapillars.Models;

namespace Pixapillars.Services;

public sealed class AppStateService
{
    private readonly List<PromptPage> _pages = new();
    private readonly List<ImageGroup> _groups = new();
    private readonly List<ImageRecord> _images = new();
    private readonly List<GenerationJob> _jobs = new();
    private readonly List<SessionHandle> _sessions = new();

    public event Action<AppSnapshot>? SnapshotChanged;

    public AppSnapshot CurrentSnapshot => CreateSnapshot();

    public AppStateDocument ExportDocument()
    {
        return new AppStateDocument(
            _pages.ToArray(),
            _groups.ToArray(),
            _images.ToArray(),
            _jobs.ToArray(),
            _sessions.ToArray(),
            DateTimeOffset.UtcNow);
    }

    public void Restore(AppStateDocument? document)
    {
        _pages.Clear();
        _groups.Clear();
        _images.Clear();
        _jobs.Clear();
        _sessions.Clear();

        if (document != null)
        {
            _pages.AddRange(document.Pages);
            _groups.AddRange(document.Groups);
            _images.AddRange(document.Images);
            _jobs.AddRange(document.Jobs);
            _sessions.AddRange(document.Sessions);
        }

        PublishSnapshot();
    }

    public PromptPage CreatePage(string prompt)
    {
        var page = new PromptPage(
            Guid.NewGuid().ToString("N"),
            prompt,
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow);

        _pages.Add(page);
        PublishSnapshot();
        return page;
    }

    public ImageGroup CreateGroup(string name)
    {
        var group = new ImageGroup(
            Guid.NewGuid().ToString("N"),
            name,
            DateTimeOffset.UtcNow);

        _groups.Add(group);
        PublishSnapshot();
        return group;
    }

    public ImageRecord UpsertImage(ImageRecord image)
    {
        var existingIndex = _images.FindIndex(candidate => candidate.Id == image.Id);
        if (existingIndex >= 0)
        {
            _images[existingIndex] = image;
        }
        else
        {
            _images.Add(image);
        }

        PublishSnapshot();
        return image;
    }

    public bool SetHearted(string imageId, bool isHearted)
    {
        var existingIndex = _images.FindIndex(candidate => candidate.Id == imageId);
        if (existingIndex < 0)
        {
            return false;
        }

        var current = _images[existingIndex];
        _images[existingIndex] = current with { IsHearted = isHearted };
        PublishSnapshot();
        return true;
    }

    public SessionHandle UpsertSession(SessionHandle session)
    {
        var existingIndex = _sessions.FindIndex(candidate => candidate.SessionId == session.SessionId);
        if (existingIndex >= 0)
        {
            _sessions[existingIndex] = session;
        }
        else
        {
            _sessions.Add(session);
        }

        PublishSnapshot();
        return session;
    }

    public bool RemoveSession(string sessionId)
    {
        var removed = _sessions.RemoveAll(candidate => candidate.SessionId == sessionId) > 0;
        if (removed)
        {
            PublishSnapshot();
        }

        return removed;
    }

    public GenerationJob UpsertJob(GenerationJob job)
    {
        var existingIndex = _jobs.FindIndex(candidate => candidate.Id == job.Id);
        if (existingIndex >= 0)
        {
            _jobs[existingIndex] = job;
        }
        else
        {
            _jobs.Add(job);
        }

        PublishSnapshot();
        return job;
    }

    public GenerationJob? GetLatestJobForPage(string pageId)
    {
        return _jobs
            .Where(job => string.Equals(job.PageId, pageId, StringComparison.Ordinal))
            .OrderByDescending(job => job.CreatedAt)
            .FirstOrDefault();
    }

    public PromptPage? GetPage(string pageId)
    {
        return _pages.FirstOrDefault(page => string.Equals(page.Id, pageId, StringComparison.Ordinal));
    }

    private AppSnapshot CreateSnapshot()
    {
        return new AppSnapshot(
            _pages
                .OrderBy(page => page.CreatedAt)
                .ToArray(),
            _groups
                .OrderBy(group => group.Name, StringComparer.Ordinal)
                .ToArray(),
            _images
                .OrderBy(image => image.CreatedAt)
                .ToArray(),
            DateTimeOffset.UtcNow);
    }

    private void PublishSnapshot()
    {
        SnapshotChanged?.Invoke(CreateSnapshot());
    }
}
