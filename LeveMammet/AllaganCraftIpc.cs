using System.Collections.Generic;
using Dalamud.Plugin.Ipc;

namespace LeveMammet;

/// <summary><see cref="IAllaganCraftLists"/> over Dalamud IPC. Every call throws when Allagan Tools isn't loaded.</summary>
public sealed class AllaganCraftIpc : IAllaganCraftLists
{
    private readonly ICallGateSubscriber<bool> isInitialized =
        Plugin.PluginInterface.GetIpcSubscriber<bool>("AllaganTools.IsInitialized");
    private readonly ICallGateSubscriber<Dictionary<string, string>> getCraftLists =
        Plugin.PluginInterface.GetIpcSubscriber<Dictionary<string, string>>("AllaganTools.GetCraftLists");
    private readonly ICallGateSubscriber<string, Dictionary<uint, uint>> getCraftItems =
        Plugin.PluginInterface.GetIpcSubscriber<string, Dictionary<uint, uint>>("AllaganTools.GetCraftItems");
    private readonly ICallGateSubscriber<string, Dictionary<uint, uint>, string> addNewCraftList =
        Plugin.PluginInterface.GetIpcSubscriber<string, Dictionary<uint, uint>, string>("AllaganTools.AddNewCraftList");

    public bool Ready() => isInitialized.InvokeFunc();
    public Dictionary<string, string> Lists() => getCraftLists.InvokeFunc();
    public Dictionary<uint, uint> Items(string key) => getCraftItems.InvokeFunc(key);
    public string Add(string name, Dictionary<uint, uint> items) => addNewCraftList.InvokeFunc(name, items);
}
