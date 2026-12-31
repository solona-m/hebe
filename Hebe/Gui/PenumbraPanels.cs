using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Plugin.Services;
using Hebe.Core;
using Hebe.Updates;

namespace Hebe.Gui;

/// <summary>
/// What Hebe draws inside Penumbra: a picture, tagged while an update waits, and a line on a mod's page, and a section in the settings. It only shows finished views
/// and queues clicks, so it never waits for a file, the network or Penumbra. Every scope closes itself, also after an
/// error, and the "Hebe" ID keeps its buttons apart from other plugins'.
/// </summary>
public sealed class PenumbraPanels(Updater updater, Pictures pictures, ITextureProvider textures, Action<string> openPage, Action<string> openMod)
{
    private static (string Text, UpdateMode? Mode)[] ModChoices(string site) =>
        [($"Use the setting for {site} mods", null), ("Automatic", UpdateMode.Automatic), ("Notify only", UpdateMode.NotifyOnly), ("Never", UpdateMode.Never)];

    /// <summary>Above the tabs. Dalamud loads the file off the game thread, and lets the texture go once it isn't drawn.</summary>
    public void DrawPicture(string folder)
    {
        if (updater.PictureOf(folder) is not { } p) return;
        using var id = ImRaii.PushId("Hebe");
        var look = pictures.Look(p);
        if (look.Kind == PictureKind.None) return;
        var (size, width) = PictureFit.Fit(look.Width, look.Height, ImGui.GetContentRegionAvail().X, ImGui.GetStyle().ScrollbarSize, ImGui.GetScrollMaxY() > 0,
                                           ImGuiHelpers.GlobalScale, ImGui.GetTextLineHeight());
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + Math.Max(0, (width - size.X) / 2));
        if (look.Path is { } path)
        {
            if (textures.GetFromFileAbsolute(path).TryGetWrap(out var texture, out var error))
            {
                ImGui.Image(texture.Handle, size);
                if (updater.ViewOf(folder) is { UpdateWaiting: true }) DrawTag(size);
                return;
            }
            if (error != null) pictures.Broken(p);
        }
        ImGui.Dummy(size);
    }

    /// <summary>Painted over the picture just drawn. It is no item of its own, so it takes no room and no clicks.</summary>
    private static void DrawTag(System.Numerics.Vector2 picture)
    {
        const string text = "Update available";
        if (PictureFit.Tag(picture, ImGui.CalcTextSize(text)) is not var (from, to, at)) return;
        var corner = ImGui.GetItemRectMin();
        var list = ImGui.GetWindowDrawList();
        list.AddRectFilled(corner + from, corner + to, ImGui.GetColorU32(PictureFit.TagBack));
        list.AddText(corner + at, ImGui.GetColorU32(PictureFit.TagText), text);
    }

    public void DrawMod(string folder)
    {
        if (updater.ViewOf(folder) is not { } v) return;
        using var id = ImRaii.PushId("Hebe");
        Wrapped(v.Text);
        if (v.CanUpdate && PurpleButton("Update")) updater.Update(v.Folder);
        if (v.CanMove)
        {
            if (ImGui.Button($"Get this from {v.SourceName}")) updater.Move(v.Folder, v.Missing);
            if (ImGui.IsItemHovered())
                Tip($"Replaces the mod's folder with the one from {v.SourceName}. Changes you made to its files are lost; {(v.Missing.Count > 0 ? "the options named above go to the new version's default" : "your options stay")}.\n"
                    + $"It then updates from {v.SourceName}, not from Heliosphere.");
        }
        if (v.CanReinstall)
        {
            if (ImGui.Button("Reinstall")) updater.Update(v.Folder);
            if (ImGui.IsItemHovered()) Tip("Downloads this mod again and replaces its folder. Changes you made to its files are lost; your options stay.");
        }
        if (v.AsksAuthor)
        {
            if (ImGui.Button("Yes, update it")) updater.AcceptAuthor(v.Folder, v.Source);
            ImGui.SameLine();
            if (ImGui.Button("No, leave it alone")) updater.Refuse(v.Folder, v.Source);
        }
        foreach (var (offer, text) in v.Suggestions)
        {
            using var one = ImRaii.PushId($"{offer.Source}/{offer.Key}");
            if (ImGui.Button("Yes")) updater.Confirm(v.Folder, offer.Source, offer.Key);
            ImGui.SameLine();
            ImGui.TextUnformatted(text);
            if (offer.Page is { } about)
            {
                ImGui.SameLine();
                if (ImGui.SmallButton("See its page")) openPage(about);
            }
        }
        if (v.Suggestions.Count > 0 && ImGui.Button("No")) updater.Refuse(v.Folder, v.Source);
        if (v.CanAskAgain && ImGui.Button("Ask me again")) updater.AskAgain(v.Folder);
        if (v.Page is { } page && ImGui.Button("Open its page")) openPage(page);
        if (!v.HasChoice) return;
        var choices = ModChoices(v.SourceName);
        ImGui.SetNextItemWidth(ImGui.GetFontSize() * 18);
        using var combo = ImRaii.Combo("Updates", choices.First(c => c.Mode == v.Choice).Text);
        if (!combo) return;
        foreach (var (text, mode) in choices)
            if (ImGui.Selectable(text, mode == v.Choice)) updater.Choose(v.Folder, mode);
    }

    public void DrawSettings()
    {
        var s = updater.Settings;
        using var id = ImRaii.PushId("Hebe");
        if (s.Sites.Count == 0) { Wrapped(s.Status); return; }   // the settings aren't loaded, so there is nothing to choose
        foreach (var site in s.Sites)
        {
            using var one = ImRaii.PushId(site.Id);
            ImGui.SetNextItemWidth(ImGui.GetFontSize() * 12);
            using var combo = ImRaii.Combo($"{site.Name} mods", site.Mode == UpdateMode.Automatic ? "Automatic" : "Notify only");
            if (!combo) continue;
            if (ImGui.Selectable("Automatic", site.Mode == UpdateMode.Automatic)) updater.ChooseForSource(site.Id, UpdateMode.Automatic);
            if (ImGui.Selectable("Notify only", site.Mode == UpdateMode.NotifyOnly)) updater.ChooseForSource(site.Id, UpdateMode.NotifyOnly);
        }
        Wrapped("An update replaces the mod's folder, so changes you made to its files are lost. Your options stay.");
        bool show = s.ShowPictures;
        if (ImGui.Checkbox(s.PicturesLabel, ref show)) updater.ShowPictures(show);
        if (ImGui.IsItemHovered()) Tip(s.PicturesTip);
        using (ImRaii.Disabled(!s.CanCheck))
            if (ImGui.Button("Check now")) updater.CheckNow();
        ImGui.SameLine();
        Wrapped(s.Status);
        if (s.Questions.Count == 0) return;
        // an old library can have hundreds: closed until wanted, and never taller than ten lines
        using var tree = ImRaii.TreeNode($"Needs your answer ({s.Questions.Count})###questions");
        if (!tree) return;
        using var list = ImRaii.Child("list", new System.Numerics.Vector2(0, ImGui.GetFrameHeightWithSpacing() * Math.Min(10, s.Questions.Count) + 4));
        if (!list) return;
        foreach (var (folder, name) in s.Questions)
        {
            using var one = ImRaii.PushId(folder);
            if (ImGui.Button(name)) openMod(folder);
        }
    }

    /// <summary>Names come from mod files, so the text is never used as a format.</summary>
    private static void Wrapped(string text)
    {
        using var wrap = ImRaii.TextWrapPos(0);
        ImGui.TextUnformatted(text);
    }

    /// <summary>In the colours of the tag on the picture, a little lighter under the mouse.</summary>
    private static bool PurpleButton(string text)
    {
        using var colors = ImRaii.PushColor(ImGuiCol.Button, PictureFit.TagBack).Push(ImGuiCol.ButtonHovered, new System.Numerics.Vector4(0.541f, 0.165f, 0.541f, 1))
                                 .Push(ImGuiCol.ButtonActive, new System.Numerics.Vector4(0.329f, 0.047f, 0.376f, 1)).Push(ImGuiCol.Text, PictureFit.TagText);
        return ImGui.Button(text);
    }

    private static void Tip(string text)
    {
        using var tip = ImRaii.Tooltip();
        ImGui.TextUnformatted(text);
    }
}
