using Pixapillars.Models;

namespace Pixapillars.Services;

public sealed class AppStateService
{
    private readonly List<PromptPage> _pages = new();
    private readonly List<ImageGroup> _groups = new();
    private readonly List<ImageRecord> _images = new();
    private readonly List<GenerationJob> _jobs = new();
    private readonly List<SessionHandle> _sessions = new();
    private readonly List<PageGenerationSettings> _pageGenerationSettings = new();
    private string? _currentPageId;
    private string? _currentGroupFilterId;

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
            _pageGenerationSettings.ToArray(),
            _currentPageId,
            _currentGroupFilterId,
            DateTimeOffset.UtcNow);
    }

    public void Restore(AppStateDocument? document)
    {
        _pages.Clear();
        _groups.Clear();
        _images.Clear();
        _jobs.Clear();
        _sessions.Clear();
        _pageGenerationSettings.Clear();

        if (document != null)
        {
            _pages.AddRange(document.Pages);
            _groups.AddRange(document.Groups);
            _images.AddRange(document.Images.Select(NormalizeImageRecord));
            _jobs.AddRange(document.Jobs);
            _sessions.AddRange(document.Sessions);
            _pageGenerationSettings.AddRange((document.PageGenerationSettings ?? Array.Empty<PageGenerationSettings>())
                .Select(NormalizeGenerationSettings));
            _currentPageId = document.CurrentPageId;
            _currentGroupFilterId = document.CurrentGroupFilterId;
        }

        if (!string.IsNullOrWhiteSpace(_currentGroupFilterId)
            && _groups.All(group => !string.Equals(group.Id, _currentGroupFilterId, StringComparison.Ordinal)))
        {
            _currentGroupFilterId = null;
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
        _pageGenerationSettings.Add(CreateDefaultGenerationSettings(page.Id));
        _currentPageId = page.Id;
        PublishSnapshot();
        return page;
    }

    public PromptPage? UpdatePagePrompt(string pageId, string prompt)
    {
        var existingIndex = _pages.FindIndex(page => string.Equals(page.Id, pageId, StringComparison.Ordinal));
        if (existingIndex < 0)
        {
            return null;
        }

        var currentPage = _pages[existingIndex];
        var updatedPage = currentPage with
        {
            Prompt = prompt,
            UpdatedAt = DateTimeOffset.UtcNow,
        };

        _pages[existingIndex] = updatedPage;
        PublishSnapshot();
        return updatedPage;
    }

    public bool SelectPage(string pageId)
    {
        if (_pages.All(page => !string.Equals(page.Id, pageId, StringComparison.Ordinal)))
        {
            return false;
        }

        _currentPageId = pageId;
        PublishSnapshot();
        return true;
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

    public bool SelectGroupFilter(string? groupId)
    {
        if (string.IsNullOrWhiteSpace(groupId))
        {
            _currentGroupFilterId = null;
            PublishSnapshot();
            return true;
        }

        if (_groups.All(group => !string.Equals(group.Id, groupId, StringComparison.Ordinal)))
        {
            return false;
        }

        _currentGroupFilterId = groupId;
        PublishSnapshot();
        return true;
    }

    public ImageRecord UpsertImage(ImageRecord image)
    {
        var normalizedImage = NormalizeImageRecord(image);
        var existingIndex = _images.FindIndex(candidate => candidate.Id == image.Id);
        if (existingIndex >= 0)
        {
            _images[existingIndex] = normalizedImage;
        }
        else
        {
            _images.Add(normalizedImage);
        }

        PublishSnapshot();
        return normalizedImage;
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

    public bool ToggleImageGroupMembership(string imageId, string groupId)
    {
        if (string.IsNullOrWhiteSpace(groupId))
        {
            return false;
        }

        if (_groups.All(group => !string.Equals(group.Id, groupId, StringComparison.Ordinal)))
        {
            return false;
        }

        var existingIndex = _images.FindIndex(candidate => candidate.Id == imageId);
        if (existingIndex < 0)
        {
            return false;
        }

        var current = _images[existingIndex];
        var nextGroupIds = current.GroupIds
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        if (nextGroupIds.Contains(groupId, StringComparer.Ordinal))
        {
            nextGroupIds.RemoveAll(id => string.Equals(id, groupId, StringComparison.Ordinal));
        }
        else
        {
            nextGroupIds.Add(groupId);
        }

        _images[existingIndex] = current with
        {
            GroupIds = nextGroupIds
                .OrderBy(id => id, StringComparer.Ordinal)
                .ToArray(),
        };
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

    public int CancelActiveJobsForPage(string pageId, string statusMessage)
    {
        var cancelledCount = 0;
        var updatedAt = DateTimeOffset.UtcNow;
        for (var index = 0; index < _jobs.Count; index++)
        {
            var job = _jobs[index];
            if (!string.Equals(job.PageId, pageId, StringComparison.Ordinal)
                || IsTerminalGenerationJob(job.State))
            {
                continue;
            }

            _jobs[index] = job with
            {
                State = GenerationJobState.Cancelled,
                StatusMessage = statusMessage,
                UpdatedAt = updatedAt,
            };
            cancelledCount++;
        }

        if (cancelledCount > 0)
        {
            PublishSnapshot();
        }

        return cancelledCount;
    }

    public PageGenerationSettings UpsertGenerationSettings(PageGenerationSettings settings)
    {
        var normalizedSettings = NormalizeGenerationSettings(settings);
        var existingIndex = _pageGenerationSettings.FindIndex(
            candidate => string.Equals(candidate.PageId, normalizedSettings.PageId, StringComparison.Ordinal));
        if (existingIndex >= 0)
        {
            _pageGenerationSettings[existingIndex] = normalizedSettings;
        }
        else
        {
            _pageGenerationSettings.Add(normalizedSettings);
        }

        PublishSnapshot();
        return normalizedSettings;
    }

    public GenerationJob? GetLatestJobForPage(string pageId)
    {
        return _jobs
            .Where(job => string.Equals(job.PageId, pageId, StringComparison.Ordinal))
            .OrderByDescending(job => job.CreatedAt)
            .FirstOrDefault();
    }

    public IReadOnlyList<GenerationJob> GetJobsForPage(string pageId)
    {
        return _jobs
            .Where(job => string.Equals(job.PageId, pageId, StringComparison.Ordinal))
            .OrderByDescending(job => job.CreatedAt)
            .ToArray();
    }

    public IReadOnlyList<GenerationJob> GetJobsForSession(string sessionId)
    {
        return _jobs
            .Where(job => string.Equals(job.SessionId, sessionId, StringComparison.Ordinal))
            .OrderByDescending(job => job.CreatedAt)
            .ToArray();
    }

    public IReadOnlyList<ImageRecord> GetImagesForPage(string pageId)
    {
        return _images
            .Where(image => string.Equals(image.PageId, pageId, StringComparison.Ordinal))
            .OrderBy(image => image.CreatedAt)
            .ToArray();
    }

    public PromptPage? GetPage(string pageId)
    {
        return _pages.FirstOrDefault(page => string.Equals(page.Id, pageId, StringComparison.Ordinal));
    }

    public ImageGroup? GetGroup(string groupId)
    {
        return _groups.FirstOrDefault(group => string.Equals(group.Id, groupId, StringComparison.Ordinal));
    }

    public ImageRecord? GetImage(string imageId)
    {
        return _images.FirstOrDefault(image => string.Equals(image.Id, imageId, StringComparison.Ordinal));
    }

    public PromptPage? GetCurrentPage()
    {
        return _currentPageId == null ? null : GetPage(_currentPageId);
    }

    public PageGenerationSettings GetGenerationSettingsForPage(string pageId)
    {
        var existing = _pageGenerationSettings.FirstOrDefault(
            settings => string.Equals(settings.PageId, pageId, StringComparison.Ordinal));
        return existing == null
            ? CreateDefaultGenerationSettings(pageId)
            : NormalizeGenerationSettings(existing);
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
            _jobs
                .OrderByDescending(job => job.CreatedAt)
                .ToArray(),
            _sessions
                .OrderByDescending(session => session.CreatedAt)
                .ToArray(),
            _pageGenerationSettings
                .OrderBy(settings => settings.PageId, StringComparer.Ordinal)
                .ToArray(),
            _currentPageId,
            _currentGroupFilterId,
            DateTimeOffset.UtcNow);
    }

    private void PublishSnapshot()
    {
        SnapshotChanged?.Invoke(CreateSnapshot());
    }

    private static ImageRecord NormalizeImageRecord(ImageRecord image)
    {
        return image with
        {
            GroupIds = image.GroupIds?
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Distinct(StringComparer.Ordinal)
                .OrderBy(id => id, StringComparer.Ordinal)
                .ToArray() ?? Array.Empty<string>(),
        };
    }

    private static bool IsTerminalGenerationJob(GenerationJobState state)
    {
        return state is GenerationJobState.Completed or GenerationJobState.Failed or GenerationJobState.Cancelled;
    }

    private static PageGenerationSettings CreateDefaultGenerationSettings(string pageId)
    {
        return new PageGenerationSettings(
            pageId,
            SeedMode.Randomize,
            BaseSeed: 0,
            NextSeedOffset: 0,
            DateTimeOffset.UtcNow);
    }

    private static PageGenerationSettings NormalizeGenerationSettings(PageGenerationSettings settings)
    {
        return settings with
        {
            SeedMode = Enum.IsDefined(settings.SeedMode) ? settings.SeedMode : SeedMode.Auto,
            BaseSeed = Math.Max(0, settings.BaseSeed),
            NextSeedOffset = Math.Max(0, settings.NextSeedOffset),
        };
    }
}
