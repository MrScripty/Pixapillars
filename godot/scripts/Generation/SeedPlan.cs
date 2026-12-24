using Pixapillars.Pumas;

namespace Pixapillars.Generation;

public enum SeedMode
{
    /// <summary>A new random seed for every image.</summary>
    Random,

    /// <summary>Count up from a chosen seed, so a run can be repeated.</summary>
    Sequence,
}

public sealed class SeedPlan(SeedMode mode, uint first, NumericOption? bounds)
{
    private readonly uint _minimum = (uint)Math.Clamp(bounds?.Minimum ?? 0, 0, uint.MaxValue);
    private readonly uint _maximum = (uint)Math.Clamp(bounds?.Maximum ?? uint.MaxValue, 0, uint.MaxValue);
    private uint _next = first;

    public uint Next()
    {
        if (mode == SeedMode.Random)
        {
            return (uint)System.Random.Shared.NextInt64(_minimum, (long)_maximum + 1);
        }

        var seed = Math.Clamp(_next, _minimum, _maximum);
        _next = seed == _maximum ? _minimum : seed + 1;
        return seed;
    }
}
