using Game.Config;
using Game.Core;
using Game.Economy;
using Game.Save;
using UnityEngine;

namespace Game.Progression
{
    /// <summary>
    /// Ascension: spend Singularity, keep a permanent coin multiplier. Nothing is reset.
    ///
    /// This deliberately is not the genre's usual rebirth. A wipe-and-restart loop was built first
    /// and thrown out: a tycoon whose whole appeal is a line that only goes up cannot ask the player
    /// to delete nine unlocked zones, every crew and every factory level for a number they have to
    /// take on faith. What is left is the half that was actually worth having - a purchase priced in
    /// the one currency no factory eats, paying a multiplier that never expires.
    ///
    /// Because nothing is destroyed, the whole reset-and-reload machinery this used to need is gone
    /// with it: no wallet zeroing, no area wipe, no scene reload, and no "resetting" flag for
    /// EconomyManager to drop coins against. An ascension is a single spend plus a counter.
    ///
    /// No execution order attribute. Every ordered service in this game earns it by needing something
    /// ready in its own Start; this one does nothing in Start at all and only acts on a button press
    /// deep into a session, by which point every Awake has long since run.
    /// </summary>
    public class PrestigeService : ServiceBehaviour<PrestigeService>
    {
        [SerializeField] PrestigeConfig _config;

        SaveService _save;
        ResourceService _resources;

        /// <summary>
        /// Completed ascensions. Pulls the save lazily rather than caching it in Start: the HUD badge
        /// and EconomyManager both read the multiplier derived from this on their own schedule, and a
        /// reader that arrives before this service has resolved SaveService would otherwise be told
        /// zero - a silently missing multiplier rather than a visible error.
        /// </summary>
        public int PrestigeCount
        {
            get
            {
                if (_save == null) Services.TryGet(out _save);
                return _save != null ? _save.Data.PrestigeCount : 0;
            }
        }

        /// <summary>Permanent coin multiplier from completed ascensions. 1 when there have been none.</summary>
        public double CoinMultiplier => _config != null ? _config.GetMultiplier(PrestigeCount) : 1d;

        /// <summary>What the multiplier becomes after the next ascension.</summary>
        public double NextMultiplier => _config != null ? _config.GetMultiplier(PrestigeCount + 1) : 1d;

        /// <summary>Singularity price of the next ascension, or -1 if the config is not set up.</summary>
        public int NextCost => _config != null ? _config.GetCost(PrestigeCount) : -1;

        /// <summary>What it is paid in, so a screen can name and icon it without its own config reference.</summary>
        public OreData Currency => _config != null ? _config.Currency : null;

        public string CurrencyId => _config != null ? _config.CurrencyId : null;

        public bool CanAscend
        {
            get
            {
                if (_config == null || _config.CurrencyId == null) return false;
                if (!ResolveServices()) return false;

                return _resources.CanAfford(_config.CurrencyId, NextCost);
            }
        }

        /// <summary>
        /// Spends the currency and raises the permanent multiplier by one step. Returns false without
        /// changing anything if the player cannot afford it. Synchronous on purpose: there is no
        /// scene to reload and no state to unwind, so there is nothing for a caller to await.
        /// </summary>
        public bool TryAscend()
        {
            if (_config == null || _config.CurrencyId == null)
            {
                Debug.LogError("[PrestigeService] PrestigeConfig or its currency is not assigned.", this);
                return false;
            }

            if (!ResolveServices()) return false;

            int cost = _config.GetCost(_save.Data.PrestigeCount);
            if (!_resources.TrySpend(_config.CurrencyId, cost)) return false;

            _save.Data.PrestigeCount++;

            // Immediate write rather than the debounced MarkDirty: this is the single most expensive
            // purchase in the game, and a crash in the debounce window would take it back while
            // leaving the Singularity spent.
            _save.StampAndWrite();

            GameEvents.RaisePrestigePerformed(_save.Data.PrestigeCount);
            return true;
        }

        bool ResolveServices()
        {
            if (_save == null) Services.TryGet(out _save);
            if (_resources == null) Services.TryGet(out _resources);

            return _save != null && _resources != null;
        }
    }
}
