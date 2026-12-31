using System;
using System.Collections.Generic;
using Dalamud.Plugin.Ipc;

namespace LeveMammet;

/// <summary>
/// Asks Music Mammet, every 10 seconds, which inks and blank rolls your orchestrion rolls take. Without Music Mammet
/// (or before it has counted your faded copies) there are none, and leves use everything you hold.
/// </summary>
public sealed class MusicIpc
{
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(10);
    private static readonly Dictionary<uint, int> Nothing = new();

    private readonly ICallGateSubscriber<Dictionary<uint, int>?> heldCopies =
        Plugin.PluginInterface.GetIpcSubscriber<Dictionary<uint, int>?>("MusicMammet.NeededForHeldCopies");
    private readonly ICallGateSubscriber<Dictionary<uint, int>?> everyRoll =
        Plugin.PluginInterface.GetIpcSubscriber<Dictionary<uint, int>?>("MusicMammet.NeededForEveryRoll");
    private DateTime nextAsk = DateTime.MinValue;
    private bool failed;

    /// <summary>For the rolls the copies you hold can make now.</summary>
    public IReadOnlyDictionary<uint, int> HeldCopies { get; private set; } = Nothing;

    /// <summary>For every roll from a faded copy you haven't learned.</summary>
    public IReadOnlyDictionary<uint, int> EveryRoll { get; private set; } = Nothing;

    /// <summary>Music Mammet answered, and has counted your copies.</summary>
    public bool Known { get; private set; }

    public void Reset()
    {
        (HeldCopies, EveryRoll, Known) = (Nothing, Nothing, false);
        nextAsk = DateTime.MinValue;
    }

    /// <summary>Asks when it's time to. True when an answer changed.</summary>
    public bool Poll(DateTime now)
    {
        if (now < nextAsk)
            return false;
        nextAsk = now + Every;
        Dictionary<uint, int>? held = null, every = null;
        try
        {
            if (heldCopies.HasFunction && everyRoll.HasFunction)
                (held, every) = (heldCopies.InvokeFunc(), everyRoll.InvokeFunc());
            failed = false;
        }
        catch (Exception e)
        {
            if (!failed)
                Plugin.Log.Warning($"Leve Mammet: Music Mammet didn't answer ({e.GetType().Name}: {e.Message})");
            failed = true;
        }
        var known = held != null && every != null;
        IReadOnlyDictionary<uint, int> h = known ? held! : Nothing, a = known ? every! : Nothing;
        if (known == Known && RollStock.Same(h, HeldCopies) && RollStock.Same(a, EveryRoll))
            return false;
        (HeldCopies, EveryRoll, Known) = (h, a, known);
        return true;
    }
}
