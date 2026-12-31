namespace Hebe.Updates;

/// <summary>What Hebe knows about a mod in Penumbra, from its meta.json. <see cref="Folder"/> is Penumbra's exact folder name.</summary>
public sealed record InstalledMod(string Folder, string Name, string Author, string Version, string Website)
{
    /// <summary>Set for a mod of Solona's that Heliosphere installed and still keeps.</summary>
    public HeliosphereCopy? Heliosphere { get; init; }
}
