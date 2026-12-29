namespace Pixapillars.Passes;

/// <summary>What passes are called in a file. The names are those that Blender uses, as far as it has any.</summary>
public static class PassNames
{
    public const string Depth = "Depth.Z";
    public const string Normal = "Normal";
    public const string Light = "Light";
    public const string BaseColor = "BaseColor";
    public const string Objects = "CryptoObject";
    public const string Groups = "CryptoGroup";

    /// <summary>How far away it is where there is nothing. Blender takes the same number.</summary>
    public const float Nothing = 1e10f;
    private const int Longest = 40;

    /// <summary>Gives each a name of its own by counting those that are the same.</summary>
    public static IReadOnlyList<string> Different(IEnumerable<string> names)
    {
        var taken = new HashSet<string>(StringComparer.Ordinal);
        return names.Select(name =>
        {
            var next = name;
            for (var number = 2; !taken.Add(next); number++)
            {
                next = $"{name} {number}";
            }

            return next;
        }).ToArray();
    }

    /// <summary>A name for a mask. Programs list masks with commas between them and quotes around them, and couldn't find a name that has those.</summary>
    public static string ForMask(string name)
    {
        var letters = string.Join(' ', string.Concat(name.Select(letter => letter is ',' or '"' || char.IsControl(letter) ? ' ' : letter)).Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return letters.Length == 0 ? "Unnamed" : letters;
    }

    /// <summary>A name that can be part of a channel's: points divide these into parts.</summary>
    public static string Plain(string name)
    {
        var letters = string.Concat(name.Select(letter => char.IsLetterOrDigit(letter) && letter < 128 ? letter : ' '));
        letters = string.Join(' ', letters.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return letters.Length == 0 ? "Unnamed" : letters[..Math.Min(letters.Length, Longest)].Trim();
    }
}
