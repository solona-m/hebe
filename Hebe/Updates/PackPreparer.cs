using Hebe.Core;
using Hebe.Penumbra;

namespace Hebe.Updates;

/// <summary>A pack that is unpacked, checked and ready in .hebe.</summary>
/// <param name="Groups">Read only for a copy from Heliosphere.</param>
public sealed record PreparedPack(PackMeta Meta, IReadOnlyList<ModGroup> Groups);

/// <summary>Downloads, unpacks and checks a pack, while the installed mod stays untouched. Not on the game thread.</summary>
public sealed class PackPreparer(UpdateSources sources, IPenumbra penumbra, Func<string, long> freeSpace, Action<string> log)
{
    /// <summary>Neither a pack nor a problem: it was stopped.</summary>
    public async Task<(PreparedPack? Pack, UpdateProblem? Problem)> Prepare(Workspace ws, InstalledMod mod, Offer offer, IProgress<double> progress, CancellationToken stop)
    {
        string folder = mod.Folder, file = ws.Tmp(folder) + ".pmp";
        try
        {
            ws.Create();
            if (!ws.ToTrash(ws.Tmp(folder)) || !ws.ToTrash(ws.New(folder))) throw new UpdateException(UpdateProblem.Disk, "leftovers are in use");
            if (freeSpace(ws.ModRoot) < offer.Size) throw new UpdateException(UpdateProblem.NoSpace);
            await sources.Of(offer.Source)!.Download(offer, file, progress, stop).ConfigureAwait(false);
            var meta = new PackUnpacker(_ => freeSpace(ws.ModRoot), penumbra.Supports).Unpack(file, ws.Tmp(folder), stop);
            File.Delete(file);
            IReadOnlyList<ModGroup> groups = [];
            if (mod.Heliosphere != null)
            {
                // matched by name alone, so the pack itself must lead back to the same mod; and the player must be told of every loss
                if (sources.Match(new InstalledMod(folder, meta.Name, meta.Author, meta.Version, meta.Website), null) is not MatchResult.Found same || same.Offer.Key != offer.Key || same.Offer.Source != offer.Source)
                    throw new UpdateException(UpdateProblem.BadPack, "it leads to another mod");
                groups = ModGroups.OfPack(ws.Tmp(folder)) ?? throw new UpdateException(UpdateProblem.BadPack, "its options can't be read");
            }
            // proves nothing (a virus scanner, say) holds the new files, while the installed mod is still untouched
            if (!Workspace.Move(ws.Tmp(folder), ws.New(folder))) throw new UpdateException(UpdateProblem.Disk, "the unpacked files are in use");
            return (new PreparedPack(meta, groups), null);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { return (null, null); }
        catch (Exception e) when (e is UpdateException or IOException or UnauthorizedAccessException)
        {
            log($"{folder}: {e.Message}");
            return (null, (e as UpdateException)?.Problem ?? UpdateProblem.Disk);
        }
    }
}
