namespace Hebe.Core;

/// <summary>What Hebe knows about a mod in Penumbra, from its meta.json. <see cref="Folder"/> is Penumbra's exact folder name.</summary>
public sealed record InstalledMod(string Folder, string Name, string Author, string Version, string Website)
{
    /// <summary>Set while Heliosphere still keeps it.</summary>
    public HeliosphereCopy? Heliosphere { get; init; }
}

/// <summary>A mod by a site's own author, as Heliosphere installed it. <see cref="MarkerSha"/> is the hash of its marker file, to notice when Heliosphere changes it.</summary>
/// <param name="Source">The site that can take it over.</param>
public sealed record HeliosphereCopy(string Source, string Id, string Name, string Version, string MarkerSha);
