using System;
using System.Collections.Generic;
using Game.Config;
using Game.Core;
using Game.Economy;
using Game.Save;
using UnityEngine;

namespace Game.Workers
{
    /// <summary>
    /// One line of the welcome-back breakdown: how much of an ore the crews mined while away.
    /// A struct because the list is rebuilt once per launch and read by one screen.
    /// </summary>
    public readonly struct OfflineYield
    {
        public readonly OreData Ore;
        public readonly double Units;

        public OfflineYield(OreData ore, double units)
        {
            Ore = ore;
            Units = units;
        }
    }

    /// <summary>
    /// Owns how many workers exist everywhere, and pays for the ones nobody is watching.
    ///
    /// A zone is paid one of two ways, never both. With its <see cref="WorkerStation"/> loaded the
    /// NPCs earn by physically delivering ore; with the level unloaded - another level, the menu, or
    /// the app closed - the same crew earns <see cref="WorkerData.GetRatePerSecond"/> instead. The
    /// station announces which mode it is in, so the two can never overlap and pay twice.
    ///
    /// Both paths pay in coins *and* in material. A visible crew banks material by walking it into
    /// the grinder; an away crew banks the same amount analytically. If only one path did it, a
    /// player standing in the level and a player who left it would feed the factory chain at wildly
    /// different rates for the same crew.
    ///
    /// Execution order is after the default so this Start runs after EconomyManager has loaded the
    /// wallet from disk; claiming offline income before that would be overwritten a moment later.
    /// </summary>
    [DefaultExecutionOrder(50)]
    public class WorkerService : ServiceBehaviour<WorkerService>
    {
        [SerializeField] GameConfig _config;

        [Header("Away income (other level loaded, app running)")]
        [Tooltip("Multiplier on the rate of zones the player is not currently standing in.")]
        [Range(0f, 1f)]
        [SerializeField] float _awayEfficiency = 1f;

        [Tooltip("Seconds between banking away income. Never per frame - that would stall the save debounce.")]
        [SerializeField] float _payoutInterval = 1f;

        [Header("Offline income (app closed)")]
        [Range(0f, 1f)]
        [SerializeField] float _offlineEfficiency = 0.5f;

        [SerializeField] float _offlineCapHours = 2f;

        [Tooltip("Turn off once a welcome-back screen exists to claim it explicitly.")]
        [SerializeField] bool _autoClaimOffline;

        readonly HashSet<string> _activeStations = new();

        /// <summary>
        /// What each crew mined during the absence, for the welcome-back screen to itemise.
        /// Filled once during Start and never cleared: the screen may open a frame or two later,
        /// and re-reading the save at that point would find the window already stamped shut.
        /// </summary>
        readonly List<OfflineYield> _offlineYield = new();

        SaveService _save;
        EconomyManager _economy;
        ResourceService _resources;
        float _payoutTimer;
        double _awayAccumulator;

        /// <summary>
        /// Material earned since the last payout, one slot per entry of <see cref="Zones"/>.
        /// A plain array rather than a dictionary: this is touched every frame, and the zone list
        /// is fixed by the config for the whole session.
        /// </summary>
        double[] _awayUnits = Array.Empty<double>();

        /// <summary>
        /// Set once the crews have banked their share of the absence, cleared when it is announced.
        /// </summary>
        bool _offlineAnnouncePending;

        /// <summary>Offline earnings already banked in the save but not yet added to the wallet.</summary>
        public double PendingOfflineCoins => _save != null ? _save.Data.PendingOfflineCoins : 0d;

        /// <summary>
        /// The absence this launch actually paid for, already capped and clamped.
        ///
        /// Cached rather than recomputed on demand: resolving the payout stamps the save with "now",
        /// so by the time a welcome screen asks, the window it wants to report is gone.
        /// </summary>
        public double LastOfflineSeconds { get; private set; }

        /// <summary>Per-ore breakdown of <see cref="LastOfflineSeconds"/>. Empty when nothing was mined.</summary>
        public IReadOnlyList<OfflineYield> LastOfflineYield => _offlineYield;

        public IReadOnlyList<WorkerData> Zones =>
            _config != null ? _config.WorkerZones : Array.Empty<WorkerData>();

        void Start()
        {
            Services.TryGet(out _save);
            Services.TryGet(out _economy);
            Services.TryGet(out _resources);

            // Seed every listener with the counts read from disk; stations spawn their bodies here.
            var zones = Zones;
            _awayUnits = new double[zones.Count];

            for (int i = 0; i < zones.Count; i++)
            {
                var zone = zones[i];
                if (zone == null) continue;
                GameEvents.RaiseWorkersChanged(zone.ZoneId, GetCount(zone));
            }

            ResolveOfflineIncome();
        }

        void Update()
        {
            if (_offlineAnnouncePending) AnnounceOfflineIncome();
            TickAwayIncome();
        }

        // --- Crew state -------------------------------------------------------------------

        public int GetCount(WorkerData data) => GetEntry(data)?.Count ?? 0;

        public int GetLevel(WorkerData data) => GetEntry(data)?.Level ?? 0;

        /// <summary>Coins already paid toward the next hire in this zone.</summary>
        public long GetPaid(WorkerData data) => GetEntry(data)?.Paid ?? 0L;

        public bool IsFull(WorkerData data) => data != null && GetCount(data) >= data.MaxCount;

        /// <summary>Price of the next worker, or -1 when the crew is full.</summary>
        public long GetHireCost(WorkerData data) => data == null ? -1L : data.GetHireCost(GetCount(data));

        /// <summary>
        /// Books part of the next worker's price. Partial payment survives walking off the pad, and
        /// the hire fires by itself the moment the total is reached.
        /// </summary>
        public void AddHirePayment(WorkerData data, long coins)
        {
            var entry = GetEntry(data);
            if (entry == null || coins <= 0L) return;

            long cost = GetHireCost(data);
            if (cost < 0L) return;

            entry.Paid = Math.Clamp(entry.Paid + coins, 0L, cost);
            if (entry.Paid >= cost) Hire(data);
            else Persist();
        }

        /// <summary>Adds a worker for free and resets the pad's progress. Also the debug/reward path.</summary>
        public void Hire(WorkerData data)
        {
            var entry = GetEntry(data);
            if (entry == null || IsFull(data)) return;

            entry.Count++;
            entry.Paid = 0;

            Persist();
            GameEvents.RaiseWorkersChanged(data.ZoneId, entry.Count);

            // Raised only here, where a body is genuinely added. The count event above is also sent
            // on load and on reset, so it cannot stand in for "the player hired someone".
            GameEvents.RaiseWorkerHired(data);
        }

        // --- Crew training ----------------------------------------------------------------

        public bool IsMaxLevel(WorkerData data) => data != null && GetLevel(data) >= data.MaxLevel;

        /// <summary>Price of the crew's next level, or -1 when it is fully trained.</summary>
        public long GetUpgradeCost(WorkerData data)
            => data == null ? -1L : data.GetUpgradeCost(GetLevel(data));

        /// <summary>
        /// Whether the next level is buyable right now. A crew with nobody in it is deliberately
        /// not: the level multiplies each worker's load, so buying it for an empty zone spends
        /// coins on nothing and there is no way to give them back.
        /// </summary>
        public bool CanUpgrade(WorkerData data)
        {
            if (data == null || GetCount(data) <= 0) return false;

            long cost = GetUpgradeCost(data);
            return cost >= 0L && Services.TryGet<EconomyManager>(out var economy) && economy.CanAfford(cost);
        }

        /// <summary>
        /// Buys the crew's next level outright. Unlike a hire there is no partial payment: hiring is
        /// paid by standing on a pad, and this is bought from a screen where a press is the whole
        /// interaction.
        /// </summary>
        public bool TryUpgrade(WorkerData data)
        {
            if (!CanUpgrade(data)) return false;
            if (!Services.TryGet<EconomyManager>(out var economy)) return false;

            var entry = GetEntry(data);
            if (entry == null) return false;

            if (!economy.TrySpendCoins(GetUpgradeCost(data))) return false;

            entry.Level++;
            Persist();

            GameEvents.RaiseWorkerLevelChanged(data, entry.Level);
            return true;
        }

        /// <summary>
        /// A station reports whether its zone has real bodies working right now. While it does, the
        /// analytic rate for that zone is switched off - the deliveries are the income.
        /// </summary>
        public void SetStationActive(string zoneId, bool active)
        {
            if (string.IsNullOrEmpty(zoneId)) return;

            if (active) _activeStations.Add(zoneId);
            else _activeStations.Remove(zoneId);
        }

        // --- Income -----------------------------------------------------------------------

        /// <summary>
        /// Coins per second across every zone. <paramref name="onlyIdleZones"/> skips zones whose
        /// station is loaded, which is what the running-game accrual needs; the offline path counts
        /// everything, because when the app is closed no station is loaded at all.
        /// </summary>
        public double GetTotalRatePerSecond(bool onlyIdleZones)
        {
            double total = 0d;
            var zones = Zones;

            for (int i = 0; i < zones.Count; i++)
            {
                var zone = zones[i];
                if (zone == null) continue;
                if (onlyIdleZones && _activeStations.Contains(zone.ZoneId)) continue;

                total += zone.GetRatePerSecond(GetCount(zone), GetLevel(zone));
            }

            return total;
        }

        /// <summary>
        /// Accrues coins and material for every zone nobody is standing in, and banks the lot once
        /// a second.
        ///
        /// Per zone rather than one global total, because material is not fungible: two idle zones
        /// mining different ore must land in two different stockpiles. Only the banking is batched;
        /// every AddCoins and every stockpile write marks the save dirty, and doing that per frame
        /// would reset the write debounce forever and never let the file hit the disk.
        /// </summary>
        void TickAwayIncome()
        {
            if (_economy == null) return;

            var zones = Zones;
            float delta = Time.deltaTime;

            for (int i = 0; i < zones.Count && i < _awayUnits.Length; i++)
            {
                var zone = zones[i];
                if (zone == null || _activeStations.Contains(zone.ZoneId)) continue;

                double units = zone.GetUnitsPerSecond(GetCount(zone), GetLevel(zone))
                               * _awayEfficiency * delta;
                if (units <= 0d) continue;

                _awayUnits[i] += units;
                if (zone.Ore != null) _awayAccumulator += units * zone.Ore.BaseValue;
            }

            _payoutTimer -= delta;
            if (_payoutTimer > 0f) return;

            _payoutTimer = Mathf.Max(0.1f, _payoutInterval);
            BankAwayIncome();
        }

        void BankAwayIncome()
        {
            if (_awayAccumulator > 0d)
            {
                double payout = _awayAccumulator;
                _awayAccumulator = 0d;
                _economy.AddCoins(payout);
            }

            if (_resources == null) return;

            var zones = Zones;
            for (int i = 0; i < zones.Count && i < _awayUnits.Length; i++)
            {
                if (_awayUnits[i] <= 0d) continue;

                double units = _awayUnits[i];
                _awayUnits[i] = 0d;

                if (zones[i] != null) _resources.Add(zones[i].Ore, units);
            }
        }

        /// <summary>
        /// Turns the gap since the last save into material and coins, and banks them.
        ///
        /// The payout is written to disk *before* it is handed to the wallet, so a crash between the
        /// two leaves the money waiting rather than paying twice or losing it.
        /// </summary>
        void ResolveOfflineIncome()
        {
            if (_save == null) return;

            // Read before resolving: WriteNow below stamps the save with "now", and the screen that
            // reports this window opens after that has happened.
            LastOfflineSeconds = GetOfflineSeconds(_save.Data.LastSeenUtcTicks);

            double earned = ResolveOfflineProduction(LastOfflineSeconds);
            if (earned > 0d)
            {
                _save.Data.PendingOfflineCoins += earned;
                _save.WriteNow();
            }

            _offlineAnnouncePending = true;
        }

        /// <summary>
        /// Announces the whole offline pot, on the first frame rather than at the end of Start.
        ///
        /// The crews are not the only thing that earns while the app is closed - the processing
        /// plants work through the same absence, and their service resolves in its own Start after
        /// this one. Announcing here would report a total that is about to change. Every Start has
        /// run by the first Update, so this is the earliest moment the number is final.
        /// </summary>
        void AnnounceOfflineIncome()
        {
            _offlineAnnouncePending = false;

            double pending = PendingOfflineCoins;
            if (pending <= 0d) return;

            GameEvents.RaiseOfflineIncomeReady(pending);
            if (_autoClaimOffline) ClaimOfflineIncome();
        }

        /// <summary>
        /// How many seconds of absence actually count, capped and clamped. Public so the plants can
        /// catch up over the exact same window the crews just produced material for - two different
        /// answers here would let a factory consume ore that was never mined, or leave it idle
        /// through an absence it should have worked through.
        /// </summary>
        public double GetOfflineSeconds(long lastSeenUtcTicks)
        {
            if (lastSeenUtcTicks <= 0L) return 0d; // never seen: nothing to be away from

            double seconds;
            try
            {
                seconds = (DateTime.UtcNow - new DateTime(lastSeenUtcTicks, DateTimeKind.Utc)).TotalSeconds;
            }
            catch (ArgumentOutOfRangeException)
            {
                return 0d; // a corrupt tick count must not take the boot down
            }

            // A device clock moved backwards yields a negative span. Pay nothing rather than
            // arguing with the player's system time.
            double cap = Mathf.Max(0f, _offlineCapHours) * 3600d;
            return Math.Clamp(seconds, 0d, cap);
        }

        /// <summary>
        /// Turns an absence into material - banked straight into the stockpile - and returns the
        /// coins it is worth, which the caller banks separately because those wait for a claim.
        ///
        /// Material is not held pending. It has no claim screen, it cannot be spent by accident,
        /// and the plants that run a moment later need it to already be there.
        /// </summary>
        double ResolveOfflineProduction(double seconds)
        {
            _offlineYield.Clear();
            if (seconds <= 0d) return 0d;

            double coins = 0d;
            var zones = Zones;

            for (int i = 0; i < zones.Count; i++)
            {
                var zone = zones[i];
                if (zone == null) continue;

                double units = zone.GetUnitsPerSecond(GetCount(zone), GetLevel(zone))
                               * seconds * _offlineEfficiency;
                if (units <= 0d) continue;

                if (zone.Ore != null) coins += units * zone.Ore.BaseValue;
                if (_resources != null) _resources.Add(zone.Ore, units);

                AddYield(zone.Ore, units);
            }

            return coins;
        }

        /// <summary>
        /// Folds a zone's output into the breakdown. Two zones can share an ore type across levels,
        /// and listing the same material twice would read as a bug to the player.
        /// </summary>
        void AddYield(OreData ore, double units)
        {
            if (ore == null) return;

            for (int i = 0; i < _offlineYield.Count; i++)
            {
                if (_offlineYield[i].Ore != ore) continue;

                _offlineYield[i] = new OfflineYield(ore, _offlineYield[i].Units + units);
                return;
            }

            _offlineYield.Add(new OfflineYield(ore, units));
        }

        /// <summary>
        /// Moves banked offline earnings into the wallet. Safe to call when there are none.
        ///
        /// The multiplier is how a rewarded ad doubles the payout, and it is applied here rather
        /// than to the pot on disk. What the file holds is what the crews actually mined, so a crash
        /// between the ad and the wallet leaves the player their honest earnings instead of a
        /// doubled figure no ad was ever watched for. Clamped to 1 for the same reason
        /// <see cref="Game.Config.AdConfig.OfflineMultiplier"/> is: a misconfigured 0 must not be
        /// able to delete a night's income.
        ///
        /// Returns what was handed to <see cref="EconomyManager.AddCoins"/>, before the prestige
        /// bonus that method applies on top.
        /// </summary>
        public double ClaimOfflineIncome(double multiplier = 1d)
        {
            if (_save == null || _economy == null) return 0d;

            double pending = _save.Data.PendingOfflineCoins;
            if (pending <= 0d) return 0d;

            _save.Data.PendingOfflineCoins = 0d;
            _save.MarkDirty();

            double paid = pending * Math.Max(1d, multiplier);
            _economy.AddCoins(paid);
            return paid;
        }

        // --- Plumbing ---------------------------------------------------------------------

        WorkerEntry GetEntry(WorkerData data)
        {
            if (data == null || _save == null) return null;
            return _save.Data.GetOrCreateWorker(data.ZoneId);
        }

        void Persist()
        {
            if (_save != null) _save.MarkDirty();
        }

        /// <summary>
        /// Wipes every crew in memory, plus everything accrued but not yet banked. Used by the
        /// save-reset path.
        ///
        /// The accumulators matter as much as the crew list: without clearing them, an away crew's
        /// unbanked material would land in the fresh stockpile a moment later, and an outstanding
        /// offline pot would still be sitting there for the player to claim - at the new prestige
        /// multiplier - after everything else has been wiped. Deliberately does NOT touch
        /// <see cref="_activeStations"/>: that set records which stations are currently loaded, not
        /// progress, and clearing it mid-scene would make this service pay the analytic rate for a
        /// zone whose NPCs are simultaneously delivering - the exact double-pay this class exists to
        /// prevent.
        /// </summary>
        public void ResetProgress()
        {
            if (_save == null) return;

            var zones = Zones;
            _save.Data.Workers.Clear();

            _awayAccumulator = 0d;
            Array.Clear(_awayUnits, 0, _awayUnits.Length);
            _payoutTimer = 0f;

            _save.Data.PendingOfflineCoins = 0d;
            _offlineAnnouncePending = false;
            _offlineYield.Clear();
            LastOfflineSeconds = 0d;

            Persist();

            for (int i = 0; i < zones.Count; i++)
            {
                if (zones[i] != null) GameEvents.RaiseWorkersChanged(zones[i].ZoneId, 0);
            }
        }
    }
}
