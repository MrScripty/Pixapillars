using Godot;
using Pixapillars.Grading;

namespace Pixapillars.App;

/// <summary>
/// Keeps the color tables of the grades in view, baked by Crispen. While a
/// slider moves, grades are asked for faster than they can be baked; then
/// only the newest are, so the picture follows with little delay.
/// </summary>
public sealed class Grader : IDisposable
{
    private const int Kept = 48;
    private readonly CrispenClient? _crispen;
    private readonly CancellationToken _closing;
    private readonly string _folder;
    private readonly Dictionary<Grade, ImageTexture3D> _tables = [];
    private readonly Queue<Grade> _byAge = new();
    private HashSet<Grade> _inView = [];
    private HashSet<Grade> _aside = [];
    private Queue<Grade> _wanted = new();
    private readonly Queue<Grade> _asides = new();
    private bool _isBaking;

    public Grader(string? program, CancellationToken closing)
    {
        _closing = closing;
        _folder = Path.Combine(Path.GetTempPath(), $"pixapillars-{Guid.NewGuid():N}");
        _crispen = program is null ? null : new CrispenClient(program, _folder);
        Problem = program is null ? "Crispen wasn't found" : null;
    }

    /// <summary>A table arrived, or something went wrong.</summary>
    public event Action? Changed;

    /// <summary>Whether there is a Crispen to work with.</summary>
    public bool IsAvailable => _crispen is not null;

    /// <summary>Why the last grade couldn't be shown, or null.</summary>
    public string? Problem { get; private set; }

    /// <summary>The table for a grade's colors, or null while it isn't baked.</summary>
    public ImageTexture3D? Find(Grade grade) => _tables.GetValueOrDefault(grade.Colors);

    /// <summary>Whether a surface with this grade looks as it should.</summary>
    public bool IsReady(Grade grade) => grade.Colors.IsNeutral || _tables.ContainsKey(grade.Colors);

    /// <summary>Starts Crispen ahead of the first grade, since that takes a moment.</summary>
    public void Prepare()
    {
        if (!_isBaking && _crispen is not null)
        {
            _wanted.Enqueue(Grade.Neutral);
            _ = BakeAsync(_crispen);
        }
    }

    /// <summary>Says which grades are in view now. Ones asked for earlier are dropped if they haven't been started.</summary>
    public void Want(IEnumerable<Grade> grades)
    {
        _inView = grades.Select(grade => grade.Colors).Where(grade => !grade.IsNeutral).ToHashSet();
        _wanted = new Queue<Grade>(_inView.Where(grade => !_tables.ContainsKey(grade)));
        if (!_isBaking && _crispen is not null && _wanted.Count > 0)
        {
            _ = BakeAsync(_crispen);
        }
    }

    /// <summary>Asks for the tables of a picture that is made aside, after those in view. They stay until another picture's are wanted.</summary>
    public void WantAside(IEnumerable<Grade> grades)
    {
        _aside = grades.Select(grade => grade.Colors).ToHashSet();
        foreach (var grade in _aside.Where(grade => !IsReady(grade) && !_asides.Contains(grade)).ToArray())
        {
            _asides.Enqueue(grade);
        }

        if (!_isBaking && _crispen is not null && _asides.Count > 0)
        {
            _ = BakeAsync(_crispen);
        }
    }

    /// <summary>Grades an EXR image with sRGB values at full quality, with everything a table can't hold.</summary>
    public async Task FinishAsync(byte[] picture, Grade grade, string target, CancellationToken cancellationToken)
    {
        if (_crispen is null)
        {
            throw new CrispenException(Problem!);
        }

        Directory.CreateDirectory(_folder);
        var source = Path.Combine(_folder, "render.exr");
        await File.WriteAllBytesAsync(source, picture, cancellationToken);
        try
        {
            await _crispen.FinishAsync(source, grade, target, cancellationToken);
        }
        finally
        {
            File.Delete(source);
        }
    }

    public void Dispose()
    {
        _crispen?.Dispose();
        try
        {
            if (Directory.Exists(_folder))
            {
                Directory.Delete(_folder, recursive: true);
            }
        }
        catch (IOException)
        {
            // Crispen may still be writing. The system clears its temporary folder.
        }
    }

    private async Task BakeAsync(CrispenClient crispen)
    {
        _isBaking = true;
        Problem = null;
        try
        {
            while (_wanted.TryDequeue(out var grade) || _asides.TryDequeue(out grade))
            {
                var table = await crispen.BakeAsync(grade, _closing);
                if (_tables.TryAdd(grade, ToTexture(table)))
                {
                    _byAge.Enqueue(grade);
                    ForgetOldest();
                }

                Problem = null;
                Changed?.Invoke();
            }
        }
        catch (OperationCanceledException)
        {
            // The app is closing.
        }
        catch (Exception error) when (error is CrispenException or IOException or UnauthorizedAccessException)
        {
            _wanted.Clear();
            _asides.Clear();
            Problem = error.Message;
            Changed?.Invoke();
        }
        finally
        {
            _isBaking = false;
        }
    }

    /// <summary>Tables in view stay, however old they are.</summary>
    private void ForgetOldest()
    {
        for (var tries = _byAge.Count; _byAge.Count > Kept && tries > 0; tries--)
        {
            var oldest = _byAge.Dequeue();
            if (_inView.Contains(oldest) || _aside.Contains(oldest))
            {
                _byAge.Enqueue(oldest);
            }
            else
            {
                _tables.Remove(oldest);
            }
        }
    }

    private static ImageTexture3D ToTexture(ColorTable table)
    {
        var size = table.Size;
        var layers = new Godot.Collections.Array<Image>();
        var values = table.Values;
        for (var blue = 0; blue < size; blue++)
        {
            var pixels = new Half[size * size * 4];
            for (var at = 0; at < size * size; at++)
            {
                var from = ((blue * size * size) + at) * 3;
                (pixels[at * 4], pixels[(at * 4) + 1], pixels[(at * 4) + 2], pixels[(at * 4) + 3]) =
                    ((Half)values[from], (Half)values[from + 1], (Half)values[from + 2], Half.One);
            }

            var bytes = System.Runtime.InteropServices.MemoryMarshal.AsBytes<Half>(pixels).ToArray();
            layers.Add(Image.CreateFromData(size, size, false, Image.Format.Rgbah, bytes));
        }

        var texture = new ImageTexture3D();
        texture.Create(Image.Format.Rgbah, size, size, size, false, layers);
        return texture;
    }
}
