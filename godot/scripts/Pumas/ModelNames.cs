using System.Globalization;
using System.Text.RegularExpressions;

namespace Pixapillars.Pumas;

/// <summary>Turns library identifiers into names a person would use.</summary>
public static partial class ModelNames
{
    private static readonly Dictionary<string, string> Words = new(StringComparer.OrdinalIgnoreCase)
    {
        ["flux"] = "FLUX",
        ["sd"] = "SD",
        ["sdxl"] = "SDXL",
        ["xl"] = "XL",
        ["gguf"] = "GGUF",
        ["hd"] = "HD",
        ["embeddinggemma"] = "EmbeddingGemma",
        ["trellis2"] = "TRELLIS.2",
        ["trellis.2"] = "TRELLIS.2",
        ["trellis"] = "TRELLIS",
        ["d1"] = "d1",
        ["2b"] = "2B",
        ["4b"] = "4B",
        ["vl"] = "VL",
        ["ltx"] = "LTX",
        ["5b"] = "5B",
        ["14b"] = "14B",
        ["ti2v"] = "TI2V",
        ["i2v"] = "I2V",
        ["t2v"] = "T2V",
    };

    /// <summary>Whether the app is built around this model, so it is offered first.</summary>
    public static bool IsPreferred(string displayName) =>
        displayName.StartsWith("FLUX.3", StringComparison.Ordinal)
        || displayName.StartsWith("EmbeddingGemma", StringComparison.Ordinal)
        || displayName == "d1 2B";

    public static string Friendly(string identifier)
    {
        var name = identifier.Split('/')[^1];
        name = OwnerPrefix().Replace(name, string.Empty);
        name = StorageSuffix().Replace(name, string.Empty);
        name = GgufSuffix().Replace(name, string.Empty);
        name = FluxVersion().Replace(name, "flux.$1");
        var words = name.Split(['-', '_', ' '], StringSplitOptions.RemoveEmptyEntries)
            .Select(word => word.StartsWith("flux.", StringComparison.OrdinalIgnoreCase)
                ? word.ToUpperInvariant()
                : Words.TryGetValue(word, out var known)
                    ? known
                    : char.ToUpper(word[0], CultureInfo.InvariantCulture) + word[1..]);
        var friendly = string.Join(' ', words);
        return friendly.Length == 0 ? identifier : friendly;
    }

    [GeneratedRegex("^[a-z0-9_.-]+?--", RegexOptions.IgnoreCase)]
    private static partial Regex OwnerPrefix();

    [GeneratedRegex("__(files|bundle|full|revision).*$", RegexOptions.IgnoreCase)]
    private static partial Regex StorageSuffix();

    [GeneratedRegex("[-_]gguf$", RegexOptions.IgnoreCase)]
    private static partial Regex GgufSuffix();

    [GeneratedRegex(@"^flux[-_.]?(\d)(?!\d)", RegexOptions.IgnoreCase)]
    private static partial Regex FluxVersion();
}
