using System;
using Game.Config;
using Game.Player;
using Game.Workers;
using UnityEngine;

namespace Game.Core
{
    /// <summary>
    /// Cross-system signals as plain typed C# events.
    ///
    /// Not ScriptableObject event channels: their subscriber lists survive exiting play mode in
    /// the Editor, so a listener from the previous session throws on the next run. Not a generic
    /// EventBus either: publishing a boxed payload per event is exactly the GC churn to avoid when
    /// dozens of ore per second pass through a grinder.
    ///
    /// Only signals that cross a system boundary belong here - anything inside one prefab
    /// (magnet to stack) uses a direct reference.
    /// </summary>
    public static class GameEvents
    {
        /// <summary>current carried, capacity</summary>
        public static event Action<int, int> PlayerStackChanged;

        /// <summary>
        /// new total, delta (delta lets UI animate a "+5" pop-up). Double because the wallet is:
        /// the late-game curve leaves int behind entirely, and worker income arrives in fractions.
        /// </summary>
        public static event Action<double, double> CoinsChanged;

        /// <summary>
        /// ore type, coins earned. Every lump the Grinder eats, whoever brought it - a full crew
        /// keeps this firing several times a second with nobody touching the phone.
        /// </summary>
        public static event Action<OreData, double> OreProcessed;

        /// <summary>
        /// A lump the player carried in themselves. The narrower half of
        /// <see cref="OreProcessed"/>, and the only one that is evidence of somebody playing:
        /// workers deliver through the same machine, so a counter fed by the wider event ticks over
        /// on its own while the app sits on a table.
        /// </summary>
        public static event Action<OreData> OreDeliveredByPlayer;

        public static event Action<PlayerContext> PlayerSpawned;
        public static event Action<PlayerContext> PlayerDespawned;

        /// <summary>upgrade bought, its new level</summary>
        public static event Action<UpgradeData, int> UpgradePurchased;

        /// <summary>
        /// An effective player stat changed (upgrade bought, save loaded). Anything caching a stat -
        /// the stack's capacity readout above all - refreshes here rather than polling every frame.
        /// </summary>
        public static event Action PlayerStatsChanged;

        /// <summary>id of the area that just opened</summary>
        public static event Action<string> AreaUnlocked;

        /// <summary>zone id, new worker count. Fires on hire and on load.</summary>
        public static event Action<string, int> WorkersChanged;

        /// <summary>
        /// A worker was just hired, and only that. <see cref="WorkersChanged"/> cannot answer this
        /// question: it also fires for every zone when the save loads and again when progress is
        /// reset, so anything counting hires through it credits a whole crew on launch.
        /// </summary>
        public static event Action<WorkerData> WorkerHired;

        /// <summary>
        /// A crew's level was raised, and its new level. Separate from <see cref="WorkersChanged"/>
        /// for the same reason <see cref="WorkerHired"/> is: that one also fires on load and on
        /// reset, and a station rebuilding its bodies on it would respawn the whole crew whenever
        /// the save is read. The level only ever changes through a purchase.
        /// </summary>
        public static event Action<WorkerData, int> WorkerLevelChanged;

        /// <summary>
        /// resource id, new stockpile total. Fires far more often than coins do - every lump ground
        /// raises one - so listeners repaint on a timer rather than per event.
        /// </summary>
        public static event Action<string, double> ResourcesChanged;

        /// <summary>factory id, new level. Fires on upgrade and on load.</summary>
        public static event Action<string, int> FactoryLevelChanged;

        /// <summary>
        /// The player pressed CRAFT and a cycle ran by hand. Deliberately not raised by the factory
        /// service's background cycles: the two produce the same goods, but only this one is
        /// evidence that somebody walked over to the machine.
        /// </summary>
        public static event Action<ICraftRecipe> CraftCompleted;

        /// <summary>
        /// Coins earned while the app was closed, already banked in the save but not yet added to
        /// the wallet. A welcome-back screen listens here; nothing else needs to.
        /// </summary>
        public static event Action<double> OfflineIncomeReady;

        /// <summary>
        /// New ascension count, raised the moment the purchase lands. The HUD's multiplier badge
        /// and the prestige screen repaint here; nothing else needs to, because the reset itself
        /// writes through the services that already raise their own change events.
        /// </summary>
        public static event Action<int> PrestigePerformed;

        /// <summary>
        /// The player picked a different language and the table behind it has already been swapped -
        /// a listener that fires here can read <see cref="Localization.LocalizationService"/>
        /// straight away.
        ///
        /// Carries nothing, like <see cref="PlayerStatsChanged"/>: every listener repaints from the
        /// same one service, so a payload would only be the thing they all already have a reference
        /// to. Note that a disabled screen never sees this - unsubscribing in OnDisable is the
        /// project's rule - which is why LocalizedText also refreshes in OnEnable rather than only
        /// subscribing there.
        /// </summary>
        public static event Action LanguageChanged;

        internal static void RaisePlayerStackChanged(int current, int capacity)
            => PlayerStackChanged?.Invoke(current, capacity);

        internal static void RaiseCoinsChanged(double newTotal, double delta)
            => CoinsChanged?.Invoke(newTotal, delta);

        internal static void RaiseOreProcessed(OreData data, double coinsEarned)
            => OreProcessed?.Invoke(data, coinsEarned);

        internal static void RaiseOreDeliveredByPlayer(OreData data)
            => OreDeliveredByPlayer?.Invoke(data);

        internal static void RaisePlayerSpawned(PlayerContext player)
            => PlayerSpawned?.Invoke(player);

        internal static void RaisePlayerDespawned(PlayerContext player)
            => PlayerDespawned?.Invoke(player);

        internal static void RaiseUpgradePurchased(UpgradeData data, int newLevel)
            => UpgradePurchased?.Invoke(data, newLevel);

        internal static void RaisePlayerStatsChanged()
            => PlayerStatsChanged?.Invoke();

        internal static void RaiseAreaUnlocked(string areaId)
            => AreaUnlocked?.Invoke(areaId);

        internal static void RaiseWorkersChanged(string zoneId, int count)
            => WorkersChanged?.Invoke(zoneId, count);

        internal static void RaiseWorkerHired(WorkerData data)
            => WorkerHired?.Invoke(data);

        internal static void RaiseWorkerLevelChanged(WorkerData data, int newLevel)
            => WorkerLevelChanged?.Invoke(data, newLevel);

        internal static void RaiseResourcesChanged(string resourceId, double newTotal)
            => ResourcesChanged?.Invoke(resourceId, newTotal);

        internal static void RaiseFactoryLevelChanged(string factoryId, int newLevel)
            => FactoryLevelChanged?.Invoke(factoryId, newLevel);

        internal static void RaiseCraftCompleted(ICraftRecipe recipe)
            => CraftCompleted?.Invoke(recipe);

        internal static void RaiseOfflineIncomeReady(double amount)
            => OfflineIncomeReady?.Invoke(amount);

        internal static void RaisePrestigePerformed(int count)
            => PrestigePerformed?.Invoke(count);

        internal static void RaiseLanguageChanged()
            => LanguageChanged?.Invoke();

        /// <summary>
        /// Wipes every subscriber before a play session. Without this, Enter Play Mode with domain
        /// reload disabled keeps last run's listeners attached and events fire twice.
        /// </summary>
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            PlayerStackChanged = null;
            CoinsChanged = null;
            OreProcessed = null;
            OreDeliveredByPlayer = null;
            PlayerSpawned = null;
            PlayerDespawned = null;
            UpgradePurchased = null;
            PlayerStatsChanged = null;
            AreaUnlocked = null;
            WorkersChanged = null;
            WorkerHired = null;
            WorkerLevelChanged = null;
            ResourcesChanged = null;
            FactoryLevelChanged = null;
            CraftCompleted = null;
            OfflineIncomeReady = null;
            PrestigePerformed = null;
            LanguageChanged = null;
        }
    }
}
