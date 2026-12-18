using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace LeveMammet;

/// <summary>
/// Puts the retired-materials list into Allagan Tools. Off unless <see cref="Configuration.AllaganListSync"/> is on.
/// Allagan Tools saves its config when it unloads, so the list can't be written while it runs: this unloads it for a
/// moment (/xldisableplugintemp), waits until its config file has stopped changing (Dalamud says "not loaded" as soon
/// as unloading starts, and Allagan Tools saves during shutdown), writes the curated list, loads it again
/// (/xlenableplugintemp), then checks Allagan Tools has the list and its other lists.
/// Once the unload command is sent, every way out (done, timed out, failed, any exception, this plugin unloading) goes
/// through <see cref="LoadAgain"/>. <see cref="Tick"/> must run logged in or not, so a logout can't stall it.
/// The config before each write is kept as InventoryTools.backup-(date-time).json in Leve Mammet's config folder.
/// </summary>
public sealed class AllaganSync
{
    private const string InternalName = "InventoryTools";
    private const int BackupsKept = 5;
    private enum Step { Idle, Unloading, Loading, Checking }

    /// <summary>After Dalamud says it's unloaded: wait at least this long, and until the config is this quiet.</summary>
    private static readonly TimeSpan SettleMin = TimeSpan.FromSeconds(5), Quiet = TimeSpan.FromSeconds(2);

    private DateTime? unloadedAt;
    private DateTime writtenAt;

    private Step step;
    private DateTime since;
    private List<RetiredItem> items = new();
    private List<string> otherLists = new();
    private string name = "Allagan Tools";

    /// <summary>We asked Dalamud to unload Allagan Tools and haven't asked for it back yet.</summary>
    private bool owesLoad;
    private bool askedTwice;

    public bool Busy => step != Step.Idle;
    public string Status { get; private set; } = "";
    public bool Failed { get; private set; }

    private static string ConfigPath =>
        Path.Combine(Directory.GetParent(Plugin.PluginInterface.GetPluginConfigDirectory())!.FullName, "InventoryTools.json");

    private static string BackupDir => Plugin.PluginInterface.GetPluginConfigDirectory();

    /// <summary>The backup of the latest successful write, or "".</summary>
    private string BackupPath { get; set; } = "";

    private static Dalamud.Plugin.IExposedPlugin? Find() =>
        Plugin.PluginInterface.InstalledPlugins.FirstOrDefault(p => p.InternalName == InternalName);

    public void Start(List<RetiredItem> list)
    {
        if (Busy)
            return;
        Failed = false;
        if (!Plugin.ClientState.IsLoggedIn)
        {
            Fail("Log in first.");
            return;
        }
        if (list.Count == 0)
        {
            Fail("Nothing to list.");
            return;
        }
        var at = Find();
        if (at == null || !File.Exists(ConfigPath))
        {
            Fail("Allagan Tools isn't installed (no InventoryTools.json).");
            return;
        }
        // "Not loaded" also covers "still loading" and "still unloading", when Allagan Tools may be saving.
        if (!at.IsLoaded)
        {
            Fail("Allagan Tools isn't running. Turn it on in /xlplugins, then try again.");
            return;
        }
        items = list;
        name = at.Name;
        BackupPath = "";
        askedTwice = false;
        if (!Plugin.CommandManager.ProcessCommand($"/xldisableplugintemp \"{name}\""))
        {
            Fail("Dalamud didn't take the command to unload Allagan Tools.");
            return;
        }
        owesLoad = true;
        step = Step.Unloading;
        since = DateTime.UtcNow;
        unloadedAt = null;
        Status = "Unloading Allagan Tools...";
    }

    /// <summary>Call every frame, logged in or not.</summary>
    public void Tick()
    {
        if (step == Step.Idle)
            return;
        try
        {
            Advance();
        }
        catch (Exception e)
        {
            Plugin.Log.Error(e, "Leve Mammet: the Allagan Tools update failed");
            Stop($"The Allagan Tools update failed ({e.Message}).{BackupNote}");
        }
    }

    /// <summary>This plugin is unloading: write nothing more, and make sure Allagan Tools comes back.</summary>
    public void Abort()
    {
        step = Step.Idle;
        LoadAgain();
    }

    private void Advance()
    {
        var loaded = Find()?.IsLoaded ?? false;
        var now = DateTime.UtcNow;
        var waited = (now - since).TotalSeconds;
        switch (step)
        {
            case Step.Unloading when loaded:
                if (waited > 30)
                    Stop("Allagan Tools didn't unload within 30 s (is it in a plugin collection?). Nothing was written.");
                break;

            case Step.Unloading:
                unloadedAt ??= now;
                if (now - unloadedAt < SettleMin || now - File.GetLastWriteTimeUtc(ConfigPath) < Quiet)
                {
                    if ((now - unloadedAt.Value).TotalSeconds < 30)
                        Status = "Waiting for Allagan Tools to finish saving...";
                    else
                        Stop("Allagan Tools kept writing its config for 30 s after unloading. Nothing was written.");
                    break;
                }
                Write();
                LoadAgain();
                step = Step.Loading;
                since = now;
                break;

            case Step.Loading when loaded:
                step = Step.Checking;
                since = now;
                break;

            case Step.Loading:
                if (waited > 60)
                    Stop($"{Status} But Allagan Tools didn't load again within a minute: turn it on in /xlplugins.");
                else if (waited > 20 && !askedTwice)
                {
                    askedTwice = true;
                    owesLoad = true;
                    LoadAgain();
                }
                break;

            case Step.Checking:
                // Allagan Tools re-saves its config a few seconds after loading. Wait for that save (or 30 s), then the
                // list must be there with every item id it was given.
                var resaved = File.GetLastWriteTimeUtc(ConfigPath) > writtenAt.AddSeconds(1);
                if (resaved || waited >= 30)
                    Check(resaved);
                break;
        }
    }

    private void Write()
    {
        otherLists = AllaganFilter.OtherListNames(ConfigPath);
        var backup = Path.Combine(BackupDir, $"InventoryTools.backup-{DateTime.Now:yyyyMMdd-HHmmss}.json");
        var how = AllaganFilter.WriteCuratedList(ConfigPath, backup, items);
        BackupPath = backup;
        writtenAt = File.GetLastWriteTimeUtc(ConfigPath);
        Status = $"{(how == "added" ? "Added" : "Updated")} \"{AllaganFilter.ListName}\" in Allagan Tools: {items.Count} items, " +
                 $"{items.Sum(i => i.Held):N0} held, at {DateTime.Now:HH:mm}.";
        Plugin.Log.Information("Leve Mammet: " + Status);
        try
        {
            foreach (var old in Directory.GetFiles(BackupDir, "InventoryTools.backup*.json").OrderByDescending(f => f).Skip(BackupsKept))
                File.Delete(old);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Plugin.Log.Warning(e, "Leve Mammet: couldn't delete an old Allagan Tools backup");
        }
    }

    private void Check(bool resaved)
    {
        var saved = AllaganFilter.SavedItems(ConfigPath);
        var lost = otherLists.Except(AllaganFilter.OtherListNames(ConfigPath)).ToList();
        var expected = items.Select(i => i.ItemId).ToHashSet();
        if (lost.Count > 0)
            Stop($"Allagan Tools lost {lost.Count} of its other lists ({string.Join(", ", lost.Take(3))}).{BackupNote}");
        else if (saved == null)
            Stop($"Allagan Tools dropped the list after loading.{BackupNote}");
        else if (!expected.SetEquals(saved))
            Stop($"Allagan Tools kept the list but read {saved.Count(expected.Contains)} of {expected.Count} items.{BackupNote}");
        else
        {
            step = Step.Idle;
            Status += resaved ? " Allagan Tools loaded and saved it." : " It's in the config (Allagan Tools hasn't re-saved yet).";
            Plugin.Log.Information("Leve Mammet: " + Status);
        }
    }

    private string BackupNote => BackupPath.Length > 0 ? $" Your previous config is at {BackupPath}." : " Nothing was written.";

    /// <summary>Ends the update with a problem, with Allagan Tools on its way back.</summary>
    private void Stop(string message)
    {
        step = Step.Idle;
        LoadAgain();
        Fail(message);
    }

    private void LoadAgain()
    {
        if (!owesLoad)
            return;
        owesLoad = false;
        if (!Plugin.CommandManager.ProcessCommand($"/xlenableplugintemp \"{name}\""))
            Plugin.Log.Warning("Leve Mammet: Dalamud didn't take the command to load Allagan Tools again; turn it on in /xlplugins");
    }

    private void Fail(string message)
    {
        Failed = true;
        Status = message;
        Plugin.Log.Warning("Leve Mammet: " + message);
    }
}
