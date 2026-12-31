using Hebe.Core;
using Hebe.Updates;

namespace Hebe.Gui;

public enum PictureKind
{
    /// <summary>Nothing to show.</summary>
    None,
    /// <summary>On its way: keep its room free.</summary>
    Space,
    Ready,
}

public readonly record struct PictureLook(PictureKind Kind, int Width = 0, int Height = 0, string? Path = null);

/// <summary>
/// The picture of the mod whose page is open. It is fetched once the page has been open for a moment, checked, and kept
/// in Hebe's own folder, one file per mod and one folder per site. The public methods belong to the game thread and never wait; background work
/// hands over one finished result, which counts only while its page is still open.
/// </summary>
public sealed partial class Pictures(UpdateSources sources, string folder, Func<DateTime> now, Func<Func<Task>, Task> background, Action<string> log) : IDisposable
{
    public static readonly TimeSpan OpenFor = TimeSpan.FromSeconds(0.4), TryAgain = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan Closed = TimeSpan.FromSeconds(1);

    private abstract record Result
    {
        public sealed record Ready(int Width, int Height, string Path) : Result;
        public sealed record NotSaved : Result;
        public sealed record Failed(DateTime At) : Result;
    }

    private sealed class Load(Picture picture, DateTime opened)
    {
        public readonly Picture Picture = picture;
        public readonly DateTime Opened = opened;
        public readonly CancellationTokenSource Stop = new();
        public bool Fetching;
        public volatile Result? Result;
    }

    private readonly Dictionary<string, DateTime> failed = new(StringComparer.Ordinal);
    private Load? current;
    private DateTime lastLook;
    private bool disposed;

    /// <summary>Every frame while the mod's page is open.</summary>
    public PictureLook Look(Picture p)
    {
        if (disposed) return default;
        var t = now();
        if (current?.Picture.Address != p.Address || t - lastLook > Closed) Drop();   // just opened
        lastLook = t;
        if (failed.TryGetValue(p.Address, out var next))
        {
            if (t < next && next - t <= TryAgain) return default;
            failed.Remove(p.Address);
        }
        if (current == null)
        {
            current = new Load(p, t);
            Start(current, Saved);
        }
        var load = current;
        switch (load.Result)
        {
            case Result.Ready r: return new PictureLook(PictureKind.Ready, r.Width, r.Height, r.Path);
            case Result.Failed:
                Drop();
                return default;
            case Result.NotSaved when !load.Fetching && t - load.Opened >= OpenFor:
                (load.Fetching, load.Result) = (true, null);
                Start(load, Fetch);
                break;
        }
        return new PictureLook(PictureKind.Space, p.Width, p.Height);
    }

    /// <summary>The file passed the checks but couldn't be decoded. Without an error it is still loading.</summary>
    public void Broken(Picture p, Exception? error)
    {
        if (disposed || error == null) return;
        log($"{p.Slug}: its picture can't be shown");
        Drop();
        failed[p.Address] = now() + TryAgain;
        string file = PathOf(p);
        _ = background(() => { Delete(file); return Task.CompletedTask; });
    }

    /// <summary>Moves what older versions kept beside the sites' folders. A file that can't be moved is fetched again.</summary>
    public void Tidy(string site) => _ = background(() =>
    {
        try
        {
            if (!Directory.Exists(folder)) return Task.CompletedTask;
            string to = Path.Combine(folder, site);
            foreach (var file in Directory.EnumerateFiles(folder, "*.jpg").ToList())
            {
                Directory.CreateDirectory(to);
                try { File.Move(file, Path.Combine(to, Path.GetFileName(file)), true); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Delete(file); }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log($"Old pictures: {e.Message}"); }
        return Task.CompletedTask;
    });

    public void Dispose()
    {
        disposed = true;
        Drop();
    }

    /// <summary>A failure counts even if it came while the page was closed and nobody looked.</summary>
    private void Drop()
    {
        if (current is { Result: Result.Failed f }) failed[current.Picture.Address] = f.At + TryAgain;
        current?.Stop.Cancel();
        current = null;
    }

    private string PathOf(Picture p) => Path.Combine(FolderOf(p), p.FileName);
    private string FolderOf(Picture p) => Path.Combine(folder, p.Source);

    private void Start(Load load, Func<Picture, CancellationToken, Task<Result>> work)
    {
        var stop = load.Stop.Token;
        _ = background(async () =>
        {
            try { load.Result = await work(load.Picture, stop).ConfigureAwait(false); }
            catch (Exception) when (stop.IsCancellationRequested) { }
            catch (Exception e)
            {
                log($"{load.Picture.Slug}: no picture: {e.Message}");
                load.Result = new Result.Failed(now());
            }
        });
    }

    // ---- in the background

    private Task<Result> Saved(Picture p, CancellationToken ct) => Task.FromResult(Check(PathOf(p)) ?? new Result.NotSaved());

    private async Task<Result> Fetch(Picture p, CancellationToken ct)
    {
        var site = sources.Of(p.Source) ?? throw new InvalidOperationException("no such site");
        var data = await site.FetchPicture(p, ct).ConfigureAwait(false);
        if (data.Length > Picture.MaxBytes) throw new InvalidDataException("too large");
        if (JpegSize.Read(data) is not var (width, height) || !Picture.Fits(width, height)) throw new InvalidDataException("not a picture Hebe can show");
        string into = FolderOf(p), file = PathOf(p), fresh = Path.Combine(into, $"{p.Slug}.{Guid.NewGuid():N}.new");
        try
        {
            Directory.CreateDirectory(into);
            await File.WriteAllBytesAsync(fresh, data, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();   // an overtaken load must not remove a newer picture
            File.Move(fresh, file, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Delete(fresh);
            return Check(file) ?? throw new IOException("it can't be saved", e);   // another game client may have been first
        }
        catch (OperationCanceledException) { Delete(fresh); throw; }
        foreach (var old in Directory.EnumerateFiles(into, p.Slug + ".*.jpg"))
            if (!old.EndsWith(p.FileName, StringComparison.OrdinalIgnoreCase)) Delete(old);
        foreach (var left in Directory.EnumerateFiles(into, p.Slug + ".*.new"))
            if (File.GetLastWriteTimeUtc(left) < DateTime.UtcNow.AddDays(-1)) Delete(left);
        return new Result.Ready(width, height, file);
    }

    /// <summary>Null when there is no such file, or not one that can be shown.</summary>
    private static Result? Check(string file)
    {
        try
        {
            using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (fs.Length > Picture.MaxBytes) return null;
            var data = new byte[fs.Length];
            fs.ReadExactly(data);
            return JpegSize.Read(data) is var (width, height) && Picture.Fits(width, height) ? new Result.Ready(width, height, file) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>A file in use stays; it is tried again with the mod's next picture.</summary>
    private static void Delete(string file)
    {
        try { File.Delete(file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
