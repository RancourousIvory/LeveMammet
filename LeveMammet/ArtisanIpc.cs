using System.Collections.Generic;
using Dalamud.Plugin.Ipc;

namespace LeveMammet;

/// <summary><see cref="IArtisanLists"/> over Dalamud IPC. Every call throws when Artisan isn't loaded.</summary>
public sealed class ArtisanIpc : IArtisanLists
{
    private readonly ICallGateSubscriber<Dictionary<int, string>> getLists =
        Plugin.PluginInterface.GetIpcSubscriber<Dictionary<int, string>>("Artisan.GetLists");
    private readonly ICallGateSubscriber<string, int> importList =
        Plugin.PluginInterface.GetIpcSubscriber<string, int>("Artisan.ImportList");

    public Dictionary<int, string> Lists() => getLists.InvokeFunc();
    public int Import(string json) => importList.InvokeFunc(json);
}
