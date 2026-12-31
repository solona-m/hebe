using System.Text.RegularExpressions;
using System.Numerics;
using System.Buffers.Binary;
using System.Net;
using System.Text.Json.Nodes;
using Hebe.Core;
using Hebe.Gui;
using Hebe.Sources;
using Hebe.Tests.Support;
using Xunit;

namespace Hebe.Tests;

public class PictureTests
{
    internal const string Src = "img/iris/0-480.jpg?v=0123abcd";

    internal static JsonObject Json(string src = Src, int width = 480, int height = 270) =>
        new() { ["src"] = src, ["width"] = width, ["height"] = height, ["nsfw"] = false };

    /// <summary>A JPEG up to its frame header: all that is ever read of one. <paramref name="id"/> tells two apart.</summary>
    internal static byte[] Jpeg(int width = 480, int height = 270, byte frame = 0xC0, byte id = 0)
    {
        byte[] sof = [0xFF, frame, 0, 11, 8, 0, 0, 0, 0, 1, 1, 0x11, 0];
        BinaryPrimitives.WriteUInt16BigEndian(sof.AsSpan(5), (ushort)height);
        BinaryPrimitives.WriteUInt16BigEndian(sof.AsSpan(7), (ushort)width);
        return [0xFF, 0xD8, 0xFF, 0xE0, 0, 4, id, 0, 0xFF, 0xFF, 0xC4, 0, 3, 0, .. sof, 0xFF, 0xDA, 0, 2, 9, 9];
    }

    private static Picture P(string slug = "iris", string version = "0123abcd") => Picture.Of("solona.art", slug, version, $"https://solona.art/img/{slug}/0-480.jpg?v={version}", 480, 270)!;

    /// <summary>The real class with a pretend site, clock and folder. Each frame waits for the background work, unless a reply is held.</summary>
    private sealed class World : IDisposable
    {
        public readonly TempFolder Temp = new();
        public readonly FakeHttp Http;
        public Func<HttpRequestMessage, HttpResponseMessage> Answer = _ => FakeHttp.Bytes(Jpeg());
        public DateTime Now = new(2027, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        public readonly List<string> Log = [];
        public readonly List<Task> Work = [];
        private readonly HashSet<Task> stuck = [];
        public Pictures Pictures;
        private string Root => Temp["pictures"];
        public string Folder => Path.Combine(Root, "solona.art");
        public string[] Files => Directory.Exists(Folder) ? Directory.EnumerateFiles(Folder).Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal).ToArray() : [];
        public int Asked => Http.Requests.Count;

        /// <summary>When set, background work waits here until the test runs it.</summary>
        public List<Func<Task>>? Queue;

        public World() { Http = new FakeHttp(r => Answer(r)); Pictures = Make(); }
        private Pictures Make() => new(FakeSite.OnlySolonaArt(Http), Root, () => Now, Background, Log.Add);
        private Task Background(Func<Task> work)
        {
            if (Queue != null) { Queue.Add(work); return Task.CompletedTask; }
            var t = work();
            Work.Add(t);
            return t;
        }

        public void Restart() { Pictures.Dispose(); Pictures = Make(); }

        /// <summary>Its page stays open this long, at 60 frames a second.</summary>
        public PictureLook Open(Picture p, double seconds = 1)
        {
            PictureLook look = default;
            for (int i = 0; i < seconds * 60; i++) { look = Pictures.Look(p); Settle(); Now = Now.AddSeconds(1 / 60.0); }
            return look;
        }

        /// <summary>The reply under way is held back by the test, so its task isn't waited for. Every other one is, however slow the disk.</summary>
        public Task Hold(Task until) { held = !until.IsCompleted; return until; }
        private volatile bool held;

        private void Settle()
        {
            foreach (var t in Work.Where(t => !t.IsCompleted && !stuck.Contains(t)).ToList())
            {
                Assert.True(SpinWait.SpinUntil(() => t.IsCompleted || held, 30_000), "the background work didn't end");
                if (t.IsCompleted) continue;
                stuck.Add(t);
                held = false;
            }
        }

        public void Close() => Now = Now.AddSeconds(5);
        public void Dispose() { Pictures.Dispose(); Temp.Dispose(); }
    }

    // ---- the feed

    [Theory] // [AC-hebe-previews-1] [AC-hebe-previews-3] an NSFW one shows like any other
    [InlineData(false)]
    [InlineData(true)]
    public void Feed_GivesTheOfferItsPicture(bool nsfw)
    {
        var mod = FeedTests.Mod("iris");
        mod["picture"] = Json();
        mod["picture"]!["nsfw"] = nsfw;
        var offer = Assert.IsType<MatchResult.Found>(FeedTests.Parse(FeedTests.Feed(mod)).Match(FeedTests.Installed("https://solona.art/mods/iris/"), null)).Offer;
        Assert.Equal("https://solona.art/" + Src, offer.Picture!.Address);
        Assert.Equal((480, 270, "iris.0123abcd.jpg"), (offer.Picture.Width, offer.Picture.Height, offer.Picture.FileName));
    }

    public static TheoryData<string> BadPictures()
    {
        var bad = new TheoryData<string> { "null", "5", "\"img/iris/0-480.jpg?v=0123abcd\"", "[]", "{}" };
        foreach (var src in new[] { "https://evil.example/a.jpg", "//evil.example/a.jpg", "img/iris/../0-480.jpg?v=0123abcd", "img/iris/0-480.png?v=0123abcd", "img/iris/0-480.jpg", "img/iris/0-480.jpg?v=0123ABCD",
                                    "img/other/0-480.jpg?v=0123abcd", Src + "\n", "/" + Src, "static/img/placeholder.png" }) bad.Add(Json(src).ToJsonString());
        foreach (var (w, h) in new[] { (0, 270), (480, 0), (-1, 270), (1025, 270), (480, 1025) }) bad.Add(Json(width: w, height: h).ToJsonString());
        void With(string key, JsonNode? value) { var p = Json(); if (value == null) p.Remove(key); else p[key] = value; bad.Add(p.ToJsonString()); }
        With("width", "480"); With("width", 480.5); With("height", null); With("src", 5); With("src", null);
        return bad;
    }

    [Theory] // [EDGE-hebe-previews-4]
    [MemberData(nameof(BadPictures))]
    public void BadPicture_CostsOnlyThePicture(string json)
    {
        var mod = FeedTests.Mod("iris");
        mod["picture"] = JsonNode.Parse(json);
        var offer = Assert.IsType<MatchResult.Found>(FeedTests.Parse(FeedTests.Feed(mod)).Match(FeedTests.Installed("https://solona.art/mods/iris/"), null)).Offer;
        Assert.Null(offer.Picture);
        Assert.Equal("1.2.0", offer.Version);
    }

    [Fact] // [AC-hebe-previews-4] [EDGE-hebe-previews-5]
    public void HiddenMod_NeverHasAPicture()
    {
        var feed = FeedTests.Feed(FeedTests.Mod("iris"));
        feed["hidden"]![0]!["picture"] = Json("img/example-mod/0-480.jpg?v=0123abcd");
        Assert.Null(Assert.IsType<MatchResult.Found>(FeedTests.Parse(feed).Match(FeedTests.Installed("https://solona.art/mods/example-mod/"), null)).Offer.Picture);
    }

    // ---- checking the bytes

    [Fact] // [EDGE-hebe-previews-8]
    public void JpegSize_ReadsOrRefuses()
    {
        Assert.Equal((480, 270), JpegSize.Read(Jpeg()));
        Assert.Equal((480, 906), JpegSize.Read(Jpeg(height: 906, frame: 0xC2)));   // progressive
        byte[] whole = Jpeg();
        int header = whole.Length - 6;   // up to the end of the frame header
        for (int n = 0; n < header; n++) Assert.Null(JpegSize.Read(whole.AsSpan(0, n)));
        Assert.NotNull(JpegSize.Read(whole.AsSpan(0, header)));
        Assert.Null(JpegSize.Read([0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10, 0, 0, 0, 13]));
        Assert.Null(JpegSize.Read([0xFF, 0xD8, 0xFF, 0xDA, 0, 2, 0, 0, 0, 0]));   // pixels before any size
        Assert.Null(JpegSize.Read([0xFF, 0xD8, 0xFF, 0xE0, 0, 0, 0, 0, 0, 0]));   // a length that goes nowhere
    }

    [Theory] // [AC-hebe-previews-10] [EDGE-hebe-previews-7] [EDGE-hebe-previews-8]
    [InlineData("png")]
    [InlineData("cut")]
    [InlineData("zero")]
    [InlineData("tall")]
    [InlineData("heavy")]
    public void BadBytes_AreNeverSavedOrShown(string how)
    {
        using var w = new World();
        w.Answer = _ => FakeHttp.Bytes(how switch
        {
            "png" => [0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10],
            "cut" => Jpeg()[..15],
            "zero" => Jpeg(width: 0),
            "tall" => Jpeg(height: 1025),
            _ => [.. Jpeg(), .. new byte[Picture.MaxBytes]],
        });
        Assert.Equal(PictureKind.None, w.Open(P()).Kind);
        Assert.Empty(w.Files);
        Assert.Single(w.Log);
    }

    // ---- fetching and keeping

    [Fact] // [AC-hebe-previews-1]
    public void OpenPage_ShowsThePicture()
    {
        using var w = new World();
        Assert.Equal(new PictureLook(PictureKind.Space, 480, 270), w.Pictures.Look(P()));   // its room is kept free meanwhile
        var look = w.Open(P());
        Assert.Equal((PictureKind.Ready, 480, 270), (look.Kind, look.Width, look.Height));
        Assert.Equal(Jpeg(), File.ReadAllBytes(look.Path!));
        Assert.Equal(["iris.0123abcd.jpg"], w.Files);
        Assert.Equal(["https://solona.art/" + Src], w.Http.Addresses);
    }

    [Fact] // [AC-hebe-previews-5]
    public void PagingThrough_FetchesNothing_ReopeningUsesTheFile()
    {
        using var w = new World();
        for (int i = 0; i < 50; i++) w.Open(P("mod-" + i), 0.35);
        Assert.Equal(0, w.Asked);
        Assert.Equal(PictureKind.Ready, w.Open(P()).Kind);
        Assert.Equal(1, w.Asked);
        w.Close();
        w.Pictures.Look(P());
        Assert.Equal(PictureKind.Ready, w.Pictures.Look(P()).Kind);   // at once, without the wait
        w.Restart();
        Assert.Equal(PictureKind.Ready, w.Open(P()).Kind);
        Assert.Equal(1, w.Asked);
    }

    [Fact] // [AC-hebe-previews-8]
    public void Cache_KeepsOneFilePerMod()
    {
        using var w = new World();
        w.Open(P());
        w.Open(P("iris-2"));
        File.WriteAllText(Path.Combine(w.Folder, "iris.old.new"), "");
        File.SetLastWriteTimeUtc(Path.Combine(w.Folder, "iris.old.new"), DateTime.UtcNow.AddDays(-2));
        File.WriteAllText(Path.Combine(w.Folder, "iris.other-game.new"), "");
        w.Open(P(version: "89abcdef"));
        Assert.Equal(["iris-2.0123abcd.jpg", "iris.89abcdef.jpg", "iris.other-game.new"], w.Files);
    }

    [Fact] // [EDGE-hebe-previews-14]
    public void OldAddressNewPicture_UsesTheRealSize()
    {
        using var w = new World { Answer = _ => FakeHttp.Bytes(Jpeg(300, 400)) };
        var look = w.Open(P());
        Assert.Equal((300, 400), (look.Width, look.Height));
    }

    [Theory] // [EDGE-hebe-previews-9] [AC-hebe-previews-10]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public void Failure_TriedAgainAfterTenMinutes(HttpStatusCode code)
    {
        using var w = new World { Answer = _ => new HttpResponseMessage(code) };
        Assert.Equal(PictureKind.None, w.Open(P(), 30).Kind);
        w.Close();
        w.Open(P(), 30);
        Assert.Equal(1, w.Asked);
        Assert.Single(w.Log);
        w.Answer = _ => FakeHttp.Bytes(Jpeg());
        w.Now = w.Now.AddMinutes(10);
        Assert.Equal(PictureKind.Ready, w.Open(P()).Kind);
        Assert.Equal(2, w.Asked);
    }

    [Theory] // [EDGE-hebe-previews-10]
    [InlineData(true)]
    [InlineData(false)]
    public void OpeningAnother_CancelsTheFirst_ALateResultIsIgnored(bool obeysCancel)
    {
        using var w = new World();
        var hold = new TaskCompletionSource();
        CancellationToken first = default;
        w.Http.Before = (r, ct) =>
        {
            if (!r.RequestUri!.AbsolutePath.Contains("/iris/")) return Task.CompletedTask;
            first = ct;
            return w.Hold(obeysCancel ? hold.Task.WaitAsync(ct) : hold.Task);
        };
        Assert.Equal(PictureKind.Space, w.Open(P()).Kind);
        w.Answer = r => FakeHttp.Bytes(r.RequestUri!.AbsolutePath.Contains("/iris/") ? Jpeg(100, 100) : Jpeg(200, 200));
        Assert.Equal(200, w.Open(P("sawyer")).Width);
        Assert.True(first.IsCancellationRequested);
        hold.SetResult();
        Assert.True(Task.WaitAll([.. w.Work], 5000));
        var look = w.Open(P("sawyer"), 0.1);
        Assert.Equal((PictureKind.Ready, 200), (look.Kind, look.Width));
        Assert.DoesNotContain(w.Files, f => f.EndsWith(".new"));
        Assert.Empty(w.Log);
    }

    [Fact] // [EDGE-hebe-previews-10]
    public void LateResult_IsIgnored_AndLookNeverDoesTheWork()
    {
        using var w = new World();
        w.Open(P());
        w.Close();
        w.Queue = [];
        Assert.Equal(PictureKind.Space, w.Pictures.Look(P()).Kind);   // its file is there, but only the background may read it
        var sawyer = w.Pictures.Look(P("sawyer"));
        Assert.Equal(PictureKind.Space, sawyer.Kind);
        Assert.Equal(2, w.Queue.Count);
        w.Queue[0]().Wait();   // finds the first one's file, too late
        Assert.Equal(sawyer, w.Pictures.Look(P("sawyer")));
    }

    [Theory] // [EDGE-hebe-previews-9]
    [InlineData(false)]
    [InlineData(true)]
    public void FailureWhileThePageIsClosed_StillWaits(bool anotherOpenedMeanwhile)
    {
        using var w = new World { Answer = _ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) };
        var hold = new TaskCompletionSource();
        w.Http.Before = (_, _) => w.Hold(hold.Task);
        w.Open(P(), 0.5);
        hold.SetResult();
        Assert.True(Task.WaitAll([.. w.Work], 5000));
        w.Close();
        if (anotherOpenedMeanwhile) w.Pictures.Look(P("sawyer"));
        w.Close();
        Assert.Equal(PictureKind.None, w.Open(P(), 5).Kind);
        Assert.Equal(1, w.Asked);
        w.Now = w.Now.AddMinutes(10);
        w.Open(P());
        Assert.Equal(2, w.Asked);
    }

    [Fact] // [EDGE-hebe-previews-9] the ten minutes count from the failure, not from when it was noticed
    public void FailureLongAgo_IsTriedAtOnce()
    {
        using var w = new World { Answer = _ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) };
        var hold = new TaskCompletionSource();
        w.Http.Before = (_, _) => w.Hold(hold.Task);
        w.Open(P(), 0.5);
        hold.SetResult();
        Assert.True(Task.WaitAll([.. w.Work], 5000));
        w.Now = w.Now.AddMinutes(11);
        w.Answer = _ => FakeHttp.Bytes(Jpeg());
        Assert.Equal(PictureKind.Ready, w.Open(P()).Kind);
    }

    [Theory] // [EDGE-hebe-previews-11]
    [InlineData(false)]
    [InlineData(true)]
    public void DamagedOrMissingFile_IsFetchedAgain(bool missing)
    {
        using var w = new World();
        string file = w.Open(P()).Path!;
        foreach (var restart in new[] { false, true })
        {
            int before = w.Asked;
            if (missing) File.Delete(file); else File.WriteAllText(file, "not a picture");
            if (restart) w.Restart(); else w.Close();
            Assert.Equal(PictureKind.Ready, w.Open(P()).Kind);
            Assert.Equal(before + 1, w.Asked);
            Assert.Equal(Jpeg(), File.ReadAllBytes(file));
        }
        Assert.Empty(w.Log);
    }

    [Fact] // [EDGE-hebe-previews-12]
    public void Broken_RemovesTheFile_AndWaits()
    {
        using var w = new World();
        w.Open(P());
        w.Pictures.Broken(P());
        Assert.Empty(w.Files);
        Assert.Equal(PictureKind.None, w.Open(P(), 5).Kind);
        Assert.Equal(1, w.Asked);
        w.Now = w.Now.AddMinutes(10);
        Assert.Equal(PictureKind.Ready, w.Open(P()).Kind);
        // the panel must call it, and only for a load that failed, not for one still under way
        Assert.Contains("if (error != null) pictures.Broken(p);", Repo.Read("Hebe/Gui/PenumbraPanels.cs"));
    }

    [Fact] // [EDGE-sources-19]
    public void OldFiles_MoveToTheirSite()
    {
        using var w = new World();
        string root = Path.GetDirectoryName(w.Folder)!;
        w.Pictures.Tidy("solona.art");   // nothing there yet
        Directory.CreateDirectory(root);
        File.WriteAllBytes(Path.Combine(root, "iris.0123abcd.jpg"), Jpeg());
        File.WriteAllBytes(Path.Combine(root, "rose.0123abcd.jpg"), Jpeg());
        using (new FileStream(Path.Combine(root, "rose.0123abcd.jpg"), FileMode.Open, FileAccess.Read, FileShare.None)) w.Pictures.Tidy("solona.art");
        Assert.Equal(["iris.0123abcd.jpg"], w.Files);
        Assert.Equal(PictureKind.Ready, w.Open(P()).Kind);
        Assert.Equal(0, w.Asked);
        Assert.Equal(PictureKind.Ready, w.Open(P("rose")).Kind);   // couldn't be moved, so it is fetched
        Assert.Equal(1, w.Asked);
    }

    [Fact] // [EDGE-hebe-previews-13]
    public void FolderInUse_UsesWhatIsThere_OrNothing()
    {
        using var w = new World();
        File.WriteAllText(w.Temp["pictures"], "a file where the folder should be");
        Assert.Equal(PictureKind.None, w.Open(P(), 5).Kind);
        Assert.Single(w.Log);

        using var two = new World();
        Directory.CreateDirectory(two.Folder);
        string file = Path.Combine(two.Folder, P().FileName);
        FileStream? other = null;
        // the other game client saves it while this one is still fetching, and has it open
        two.Http.Before = (_, _) => { File.WriteAllBytes(file, Jpeg(id: 7)); other = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read); return Task.CompletedTask; };
        try { Assert.Equal(PictureKind.Ready, two.Open(P()).Kind); }
        finally { other?.Dispose(); }
        Assert.Equal(["iris.0123abcd.jpg"], two.Files);
        Assert.Empty(two.Log);
    }

    [Fact] // [EDGE-hebe-previews-24]
    public void FailedDelete_IsIgnored()
    {
        using var w = new World();
        using (new FileStream(w.Open(P()).Path!, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.Equal(PictureKind.Ready, w.Open(P(version: "89abcdef")).Kind);
        Assert.Equal(["iris.0123abcd.jpg", "iris.89abcdef.jpg"], w.Files);
        w.Open(P(version: "11111111"));
        Assert.Equal(["iris.11111111.jpg"], w.Files);   // the leftover goes with the next one
        Assert.Empty(w.Log);
    }

    [Fact] // [EDGE-hebe-previews-19]
    public void Dispose_StopsTheLoad()
    {
        using var w = new World();
        CancellationToken seen = default;
        w.Http.Before = (_, ct) => { seen = ct; return w.Hold(Task.Delay(Timeout.Infinite, ct)); };
        w.Open(P());
        w.Pictures.Dispose();
        Assert.True(seen.IsCancellationRequested);
        Assert.True(Task.WaitAll([.. w.Work], 5000));
        Assert.Equal(PictureKind.None, w.Open(P()).Kind);
        Assert.Equal(1, w.Asked);
        Assert.Empty(w.Log);
        Assert.Matches(@"penumbra\.Dispose\(\);\s+updater\.Dispose\(\);\s+pictures\.Dispose\(\);\s+sources\.Dispose\(\);", Repo.Read("Hebe/Plugin.cs"));
    }

    // ---- the drawn size

    [Theory] // [EDGE-hebe-previews-17]
    [InlineData(480, 270, 800, 480, 270)]
    [InlineData(480, 906, 800, 190.7f, 360)]   // 18 lines of 20
    [InlineData(480, 270, 254, 240, 135)]      // a narrow panel, less the scrollbar
    [InlineData(1024, 100, 2000, 480, 46.875f)]
    [InlineData(20, 10, 800, 20, 10)]          // never blown up
    public void Fit_KeepsShape(int width, int height, float available, float expectWidth, float expectHeight)
    {
        var (size, _) = PictureFit.Fit(width, height, available, 14, false, 1, 20);
        Assert.Equal(expectWidth, size.X, 0.1f);
        Assert.Equal(expectHeight, size.Y, 0.1f);
    }

    [Theory] // [EDGE-hebe-previews-17]
    [InlineData(1, 1024, 0)]
    [InlineData(1024, 1, 0)]
    [InlineData(480, 270, -50)]
    public void Fit_NeverZero(int width, int height, float available)
    {
        var (size, room) = PictureFit.Fit(width, height, available, 14, false, 1, 20);
        Assert.True(size.X >= 1 && size.Y >= 1 && room >= 1);
    }

    [Fact] // [EDGE-hebe-previews-23]
    public void Fit_SameSizeWithOrWithoutScrollbar()
    {
        for (float panel = 50; panel < 700; panel += 7)
            Assert.Equal(PictureFit.Fit(480, 270, panel, 14, false, 1, 20), PictureFit.Fit(480, 270, panel - 14, 14, true, 1, 20));
    }

    [Fact] // [AC-update-ribbon-4] [EDGE-update-ribbon-9]
    public void Tag_InsideThePicture_OrNone()
    {
        var text = new Vector2(100, 20);   // so the tag is 120 by 28
        foreach (float w in new float[] { 1, 60, 119, 120, 121, 480 })
            foreach (float h in new float[] { 1, 20, 27, 28, 29, 360 })
            {
                var tag = PictureFit.Tag(new Vector2(w, h), text);
                Assert.Equal(w >= 120 && h >= 28, tag != null);
                if (tag is not var (from, to, at)) continue;
                Assert.Equal((w, 0f), (to.X, from.Y));   // in the top right corner
                Assert.Equal(new Vector2(120, 28), to - from);
                Assert.True(from.X >= 0 && to.Y <= h);
                Assert.Equal(from + new Vector2(10, 4), at);
            }
    }

    [Fact] // [AC-update-ribbon-4] [EDGE-update-ribbon-10]
    public void Tag_GrowsWithTheText()
    {
        var one = PictureFit.Tag(new Vector2(480, 360), new Vector2(100, 20))!.Value;
        var two = PictureFit.Tag(new Vector2(960, 720), new Vector2(200, 40))!.Value;
        Assert.Equal((one.From * 2, one.To * 2, one.Text * 2), two);
    }

    [Fact] // [AC-update-ribbon-6]
    public void Tag_Readable_OnAnyPicture()
    {
        static double Light(Vector4 c)
        {
            static double One(float v) => v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
            return 0.2126 * One(c.X) + 0.7152 * One(c.Y) + 0.0722 * One(c.Z);
        }
        Assert.Equal((1f, 1f), (PictureFit.TagBack.W, PictureFit.TagText.W));   // nothing of the picture shows through
        double a = Light(PictureFit.TagBack), b = Light(PictureFit.TagText);
        Assert.True((Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05) >= 4.5);
    }

    [Fact] // [AC-update-ribbon-4] [AC-update-ribbon-5] [AC-update-ribbon-6] [EDGE-update-ribbon-11]
    public void Tag_DrawnOverTheImageOnly()
    {
        string panels = Repo.Read("Hebe/Gui/PenumbraPanels.cs").ReplaceLineEndings("\n");
        Assert.Equal(2, Regex.Count(panels, @"\bDrawTag\("));   // itself and one call
        Assert.Matches(@"ImGui\.Image\(texture\.Handle, size\);\s*if \(updater\.ViewOf\(folder\) is \{ UpdateWaiting: true \}\) DrawTag\(size\);\s*return;", panels);
        string body = Regex.Match(panels, @"void DrawTag\(.*?\n    \}", RegexOptions.Singleline).Value;
        Assert.Contains("GetWindowDrawList", body);
        Assert.DoesNotMatch("SetCursor|Dummy|SameLine|Button|IsItem|Selectable|TextUnformatted", body);   // takes no room and no clicks
    }
}
