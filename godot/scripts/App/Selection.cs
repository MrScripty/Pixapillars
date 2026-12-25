using Pixapillars.Library;

namespace Pixapillars.App;

/// <summary>
/// The images the user picked to do something with. Images that a filter hides
/// stay picked but aren't touched, so nothing happens to what can't be seen.
/// Belongs to <see cref="Studio"/>, which empties it when something else is opened.
/// </summary>
public sealed class Selection(Studio studio)
{
    private readonly HashSet<string> _ids = new(StringComparer.Ordinal);
    private string? _anchor;

    public event Action? Changed;

    /// <summary>The picked images that are shown, in the order they are seen.</summary>
    public IReadOnlyList<GalleryImage> Images => _ids.Count == 0
        ? []
        : studio.Sorting.Shown.Where(image => _ids.Contains(image.Id)).Reverse().ToArray();

    public bool IsActive => _ids.Count > 0 && studio.Sorting.Shown.Any(image => _ids.Contains(image.Id));

    public bool Contains(string imageId) => _ids.Contains(imageId);

    public void Toggle(string imageId)
    {
        if (!_ids.Remove(imageId))
        {
            _ids.Add(imageId);
        }

        _anchor = imageId;
        Announce();
    }

    /// <summary>Picks everything between the last picked image and this one.</summary>
    public void ExtendTo(string imageId)
    {
        var shown = studio.Sorting.Shown;
        var to = IndexOf(imageId);
        var from = IndexOf(_anchor);
        from = from < 0 ? to : from;
        for (var index = Math.Min(from, to); index >= 0 && index <= Math.Max(from, to); index++)
        {
            _ids.Add(shown[index].Id);
        }

        _anchor = imageId;
        Announce();

        int IndexOf(string? id)
        {
            for (var index = 0; index < shown.Count; index++)
            {
                if (shown[index].Id == id)
                {
                    return index;
                }
            }

            return -1;
        }
    }

    public void PickAll()
    {
        _ids.UnionWith(studio.Sorting.Shown.Select(image => image.Id));
        Announce();
    }

    public void Clear()
    {
        if (_ids.Count > 0)
        {
            _ids.Clear();
            _anchor = null;
            Announce();
        }
    }

    private void Announce()
    {
        // The panel counts what the next run would work on.
        studio.Announce();
        Changed?.Invoke();
    }
}
