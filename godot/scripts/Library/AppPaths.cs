namespace Pixapillars.Library;

public sealed record AppPaths(string Root)
{
    public const string RootVariable = "PIXAPILLARS_STATE_ROOT";

    public string Gallery => Path.Combine(Root, "gallery");

    public string Projects => Path.Combine(Gallery, "projects");

    /// <summary>Statuses, versions and notes, in a folder for each project.</summary>
    public string Tracking => Path.Combine(Gallery, "tracking");

    /// <summary>Copies of projects' files for other programs.</summary>
    public string Exports => Path.Combine(Gallery, "exports");

    /// <summary>Finished pictures of scenes.</summary>
    public string Renders => Path.Combine(Gallery, "renders");

    /// <summary>Panoramas that light scenes.</summary>
    public string Surrounds => Path.Combine(Gallery, "surrounds");

    /// <summary>Images that materials made of nodes use.</summary>
    public string Textures => Path.Combine(Gallery, "textures");

    /// <summary>Materials made of nodes that were kept to use again, in any project.</summary>
    public string Materials => Path.Combine(Gallery, "materials");

    /// <summary>Still pictures of shots.</summary>
    public string Boards => Path.Combine(Gallery, "boards");

    /// <summary>Videos of shots, each in a folder with its pictures.</summary>
    public string Clips => Path.Combine(Gallery, "clips");

    /// <summary>Sounds that play with shots.</summary>
    public string Sounds => Path.Combine(Gallery, "sounds");

    /// <summary>What is known about USD files that were opened, and the materials and images of their models.</summary>
    public string Usd => Path.Combine(Gallery, "usd");

    public string Preferences => Path.Combine(Root, "preferences.json");

    public static AppPaths Create()
    {
        var configured = Environment.GetEnvironmentVariable(RootVariable);
        var root = string.IsNullOrWhiteSpace(configured)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Pixapillars")
            : Path.GetFullPath(configured);
        Directory.CreateDirectory(root);
        return new AppPaths(root);
    }
}
