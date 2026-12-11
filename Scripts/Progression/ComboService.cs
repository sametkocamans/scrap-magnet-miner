using System;
using Game.Config;
using Game.Core;
using UnityEngine;

namespace Game.Progression
{
    /// <summary>
    /// The delivery streak: a coin multiplier the player earns by hauling full stacks into the
    /// Grinder back to back, and loses by wandering off.
    ///
    /// This is the one payout in the game that a crew can never trigger. Workers walk their lumps
    /// into the same machine several times a second with the phone face down, so a bonus wired to
    /// the wider <see cref="GameEvents.OreProcessed"/> would just be a flat raise on idle income.
    /// The Grinder feeds this from its player-only path, which is why the streak is evidence that
    /// somebody is actually playing rather than a number that climbs on its own.
    ///
    /// Nothing here is saved. A streak is a statement about the last thirty seconds; restoring one
    /// from disk would pay a multiplier for a session that already ended, and the window would have
    /// expired before the player finished reading the welcome screen anyway.
    ///
    /// No execution order attribute: this service does nothing in Start and only ever acts on a
    /// delivery, which cannot happen before a level is loaded and a player is standing in it.
    /// </summary>
    public class ComboService : ServiceBehaviour<ComboService>
    {
        [SerializeField] ComboConfig _config;

        /// <summary>
        /// Raised when the streak changes, and once more when its window lapses. The HUD badge is
        /// the only listener; the multiplier itself is read by the Grinder at the top of every run,
        /// never pushed.
        /// </summary>
        public event Action Changed;

        AudioService _audio;
        UpgradeService _upgrades;

        int _streak;
        float _expiresAt;

        /// <summary>
        /// Time the drone's hold on the window runs out. While it has not, the expiry is pushed
        /// forward a frame's worth every frame, which is what "frozen" means here - the streak is
        /// still on the same clock, the clock is just not running.
        ///
        /// Not saved, for the same reason the streak is not: a hold restored from disk would be
        /// holding open a window that belongs to a session which already ended.
        /// </summary>
        float _frozenUntil;

        /// <summary>
        /// True between the first lump of a delivery and the moment the stack runs dry (or the
        /// player steps out). Guards the run callbacks against being entered twice.
        /// </summary>
        bool _runActive;

        /// <summary>
        /// Whether the stack has been full enough at any point during the current run. Sticky rather
        /// than sampled once, so a player who steps out of the zone halfway through and comes back
        /// still finishes the delivery they arrived loaded for.
        /// </summary>
        bool _runQualified;

        public int Streak => _streak;

        /// <summary>
        /// Seconds the streak survives a finished run, baseline plus whatever the Combo Window track
        /// has bought. Both upgradable numbers are resolved here rather than in the asset for the
        /// same reason PlayerStats exists: a purchase written back into a ScriptableObject would
        /// rewrite the designer's baseline for good.
        /// </summary>
        public float WindowSeconds =>
            _config != null ? _config.BaseWindowSeconds + Bonus(UpgradeType.ComboWindow) : 0f;

        /// <summary>
        /// Consecutive runs the streak keeps growing for. The Combo Cap track adds whole steps, so
        /// the bonus is rounded rather than floored - a track authored at 1 per level must not land
        /// on 0.9999 and quietly buy nothing.
        /// </summary>
        public int MaxSteps => _config != null
            ? Mathf.Max(1, _config.BaseMaxSteps + Mathf.RoundToInt(Bonus(UpgradeType.ComboSteps)))
            : 0;

        /// <summary>Coin multiplier the next delivery run will pay. 1 when there is no streak.</summary>
        public double Multiplier => _config != null ? _config.GetMultiplier(_streak, MaxSteps) : 1d;

        /// <summary>Ceiling of the curve, for a UI that wants to show how much is left to earn.</summary>
        public double MaxMultiplier => _config != null ? _config.GetMultiplier(MaxSteps, MaxSteps) : 1d;

        public bool IsActive => _streak > 0;

        /// <summary>
        /// True while the drone is holding the window open. Read by the HUD badge, which is the only
        /// place the player can tell a held streak from one that is simply draining slowly.
        /// </summary>
        public bool IsFrozen => _streak > 0 && Time.time < _frozenUntil;

        /// <summary>
        /// Stops the window draining for <paramref name="seconds"/>, and reports whether it took.
        ///
        /// The caller owns the cooldown, not this service. What a hold costs and how often one may be
        /// spent is a property of the thing spending it - today the drone and its two upgrade tracks -
        /// where the streak only has an opinion about whether there is a window left to hold at all.
        /// That is also why a freeze cannot start one: with no streak there is nothing to protect,
        /// and a hold banked against a future streak would be a hold the player never sees spent.
        ///
        /// Refuses to stack. A second hold landing on a live one would read to the player as a
        /// window that stopped moving indefinitely, and the recharge track exists to make the gap
        /// between two holds the thing being bought.
        /// </summary>
        public bool TryFreeze(float seconds)
        {
            if (_streak <= 0 || seconds <= 0f || IsFrozen) return false;

            _frozenUntil = Time.time + seconds;
            Changed?.Invoke();
            return true;
        }

        /// <summary>
        /// Resolved lazily and cached, exactly as PlayerStats does it: this service registers in its
        /// own Awake and may be asked for a multiplier before UpgradeService has read the save, and a
        /// missing service has to degrade to the baseline curve rather than to an error.
        /// </summary>
        float Bonus(UpgradeType type)
        {
            if (_upgrades == null) Services.TryGet(out _upgrades);
            return _upgrades != null ? _upgrades.GetTotalBonus(type) : 0f;
        }

        protected override void Awake()
        {
            base.Awake();

            // Loud rather than silent: with no config the curve caps at zero steps, so every streak
            // is clamped straight back to nothing and the whole feature degrades into "the Grinder
            // pays base value" - which looks exactly like it working.
            if (_config == null) Debug.LogError("[ComboService] ComboConfig is not assigned.", this);
        }

        /// <summary>
        /// How much of the window is left, 1 right after a delivery and 0 when it lapses. Drives the
        /// draining bar on the HUD badge - the only reason the player can tell an expiring streak
        /// from a fresh one.
        /// </summary>
        public float RemainingFraction
        {
            get
            {
                if (_streak <= 0 || _config == null) return 0f;

                // The upgraded window, not the baseline: the bar has to drain over the same span the
                // streak actually lives for, or a bought Combo Window empties the badge early and
                // reads as the upgrade doing nothing.
                return Mathf.Clamp01((_expiresAt - Time.time) / Mathf.Max(1f, WindowSeconds));
            }
        }

        void Update()
        {
            if (_streak <= 0) return;

            // Held open by the drone: push the deadline along by exactly the time that passed, so the
            // window neither drains nor grows. Adding the elapsed frame rather than parking the
            // expiry at a fixed point is what keeps RemainingFraction - and the bar drawn from it -
            // sitting still instead of jumping when the hold ends.
            if (Time.time < _frozenUntil)
            {
                _expiresAt += Time.deltaTime;
                return;
            }

            if (Time.time < _expiresAt) return;

            // Lapsed. Any run already under way keeps the multiplier it locked in - the player has
            // earned that haul - but nothing about it can extend a window that is already gone.
            _streak = 0;
            _frozenUntil = 0f;
            Changed?.Invoke();
        }

        /// <summary>
        /// Opens a delivery run and returns the multiplier every lump in it will pay. Called by the
        /// Grinder with the stack as it stood before the first lump popped.
        ///
        /// The multiplier is locked here rather than read per lump on purpose: a stack drains in
        /// tenths of a second, and a streak that expired mid-drain would otherwise pay the first
        /// half of a haul at one rate and the second half at another for no reason the player could
        /// see.
        /// </summary>
        public double BeginRun(int usedWeight, int capacity)
        {
            if (!_runActive)
            {
                _runActive = true;
                _runQualified = false;
            }

            if (_config != null && capacity > 0
                && (float)usedWeight / capacity >= _config.MinFillFraction)
                _runQualified = true;

            return Multiplier;
        }

        /// <summary>
        /// Closes a delivery run. <paramref name="drained"/> separates the two ways one ends: the
        /// stack running dry, which is a delivery and either extends or breaks the streak, and the
        /// player walking out with ore still on their back, which is neither - they have not
        /// delivered anything yet, and punishing a step over the trigger edge would teach the player
        /// to distrust the zone rather than to haul full loads.
        /// </summary>
        public void EndRun(bool drained)
        {
            if (!_runActive) return;
            _runActive = false;

            if (!drained) return;

            int previous = _streak;

            // A finished delivery ends any hold, whichever way it went. The window is about to be
            // rebuilt from scratch or thrown away, and a freeze left running would carry over to
            // protect a window it was never spent on.
            _frozenUntil = 0f;

            if (_runQualified)
            {
                _streak = Mathf.Min(_streak + 1, MaxSteps);
                _expiresAt = Time.time + WindowSeconds;

                // Only on a step that actually raised the multiplier - once capped, the streak still
                // renews its window every run and a ping on each of those would be a metronome.
                if (_streak > previous) PlayStreakSound();
            }
            else
            {
                _streak = 0;
            }

            _runQualified = false;
            if (_streak != previous) Changed?.Invoke();
        }

        /// <summary>
        /// Direct call rather than a GameEvents subscription in AudioService: <see cref="Changed"/>
        /// also fires when a streak lapses, and the sound belongs to exactly one of those two edges.
        /// Same reasoning as the magnet pull and the portal, which are wired the same way.
        /// </summary>
        void PlayStreakSound()
        {
            if (_audio == null) Services.TryGet(out _audio);
            _audio?.Play(SfxId.Coin);
        }
    }
}
