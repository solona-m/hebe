using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using Hebe.Sources;
using Hebe.Updates;

namespace Hebe.Gui;

/// <summary>
/// What Hebe draws inside Penumbra: a line on a mod's page and a section in the settings. It only shows finished views
/// and queues clicks, so it never waits for a file, the network or Penumbra. Every scope closes itself, also after an
/// error, and the "Hebe" ID keeps its buttons apart from other plugins'.
/// </summary>
public sealed class PenumbraPanels(Updater updater, Action<string> openPage, Action<string> openMod)
{
    private static readonly (string Text, UpdateMode? Mode)[] ModChoices =
        [("Use the setting for solona.art mods", null), ("Automatic", UpdateMode.Automatic), ("Notify only", UpdateMode.NotifyOnly), ("Never", UpdateMode.Never)];

    public void DrawMod(string folder)
    {
        if (updater.ViewOf(folder) is not { } v) return;
        using var id = ImRaii.PushId("Hebe");
        Wrapped(v.Text);
        if (v.CanUpdate && ImGui.Button("Update")) updater.Update(v.Folder);
        if (v.CanReinstall)
        {
            if (ImGui.Button("Reinstall")) updater.Update(v.Folder);
            if (ImGui.IsItemHovered()) Tip("Downloads this mod again and replaces its folder. Changes you made to its files are lost; your options stay.");
        }
        if (v.AsksAuthor)
        {
            if (ImGui.Button("Yes, update it")) updater.AcceptAuthor(v.Folder);
            ImGui.SameLine();
            if (ImGui.Button("No, leave it alone")) updater.Refuse(v.Folder);
        }
        foreach (var offer in v.Suggestions)
        {
            using var one = ImRaii.PushId(offer.Key);
            if (ImGui.Button("Yes")) updater.Confirm(v.Folder, offer.Key);
            ImGui.SameLine();
            ImGui.TextUnformatted($"{offer.DisplayName} {offer.Version}");
            if (offer.Page is { } about)
            {
                ImGui.SameLine();
                if (ImGui.SmallButton("See its page")) openPage(about);
            }
        }
        if (v.Suggestions.Count > 0 && ImGui.Button("No")) updater.Refuse(v.Folder);
        if (v.CanAskAgain && ImGui.Button("Ask me again")) updater.AskAgain(v.Folder);
        if (v.Page is { } page && ImGui.Button("Open its page")) openPage(page);
        if (!v.HasChoice) return;
        ImGui.SetNextItemWidth(ImGui.GetFontSize() * 18);
        using var combo = ImRaii.Combo("Updates", ModChoices.First(c => c.Mode == v.Choice).Text);
        if (!combo) return;
        foreach (var (text, mode) in ModChoices)
            if (ImGui.Selectable(text, mode == v.Choice)) updater.Choose(v.Folder, mode);
    }

    public void DrawSettings()
    {
        var s = updater.Settings;
        using var id = ImRaii.PushId("Hebe");
        ImGui.SetNextItemWidth(ImGui.GetFontSize() * 12);
        using (var combo = ImRaii.Combo($"{s.SourceName} mods", s.Mode == UpdateMode.Automatic ? "Automatic" : "Notify only"))
            if (combo)
            {
                if (ImGui.Selectable("Automatic", s.Mode == UpdateMode.Automatic)) updater.ChooseForSource(UpdateMode.Automatic);
                if (ImGui.Selectable("Notify only", s.Mode == UpdateMode.NotifyOnly)) updater.ChooseForSource(UpdateMode.NotifyOnly);
            }
        Wrapped("An update replaces the mod's folder, so changes you made to its files are lost. Your options stay.");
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

    private static void Tip(string text)
    {
        using var tip = ImRaii.Tooltip();
        ImGui.TextUnformatted(text);
    }
}
