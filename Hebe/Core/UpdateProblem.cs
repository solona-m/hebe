namespace Hebe.Core;

/// <summary>Why an update didn't happen. The player sees <see cref="UpdateProblems.Text"/>.</summary>
public enum UpdateProblem { Network, NotFound, Mismatch, UnsafeAddress, UnsafePack, BadPack, NeedsNewerPenumbra, NoSpace, Disk, FolderInUse, PenumbraRefused, PenumbraSilent }

public sealed class UpdateException(UpdateProblem problem, string? detail = null, Exception? inner = null)
    : Exception(detail == null ? problem.ToString() : $"{problem}: {detail}", inner)
{
    public UpdateProblem Problem { get; } = problem;
}

/// <summary>The feed is of a later schema: change nothing, and say Hebe needs an update.</summary>
public sealed class NewerSchemaException : Exception;

public static class UpdateProblems
{
    /// <param name="site">The site's name, as the player knows it.</param>
    public static string Text(UpdateProblem p, string site) => p switch
    {
        UpdateProblem.Network => $"{site} couldn't be reached",
        UpdateProblem.NotFound => $"the file isn't on {site} right now",
        UpdateProblem.Mismatch => $"the download didn't match what {site} announced",
        UpdateProblem.UnsafeAddress => $"the download led somewhere other than {site}",
        UpdateProblem.UnsafePack => "the mod file holds something Hebe won't unpack",
        UpdateProblem.BadPack => "the mod file is damaged",
        UpdateProblem.NeedsNewerPenumbra => "it needs a newer Penumbra",
        UpdateProblem.NoSpace => "there isn't enough disk space",
        UpdateProblem.Disk => "a file couldn't be written",
        UpdateProblem.FolderInUse => "the mod's folder is in use",
        UpdateProblem.PenumbraRefused => "Penumbra couldn't load the new version, so the old one is back",
        UpdateProblem.PenumbraSilent => "Penumbra didn't answer, so the old version is back",
        _ => "something went wrong",
    };

    /// <summary>Whether the same file would fail the same way: it is then tried once a day, not at every check.</summary>
    public static bool IsAboutTheFile(UpdateProblem p) => p is not (UpdateProblem.Network or UpdateProblem.NoSpace or UpdateProblem.Disk or UpdateProblem.FolderInUse or UpdateProblem.PenumbraSilent);
}
