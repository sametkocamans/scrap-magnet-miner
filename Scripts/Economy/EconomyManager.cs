using System;
using Game.Core;
using Game.Iap;
using Game.Progression;
using Game.Save;
using UnityEngine;
using UnityEngine.Serialization;

namespace Game.Economy
{
    /// <summary>
    /// Owns the player's currency. Every mutation goes through AddCoins/TrySpendCoins so a save
    /// system can be bolted on later without touching a single call site.
    ///
    /// The wallet is a double, not an int. An exponential upgrade curve leaves int behind well
    /// before the game is meant to end, and passive income arrives in fractions of a coin per
    /// frame - an int wallet would silently round every one of them to nothing. Rounding is a
    /// display concern and belongs in the UI, never here.
    /// </summary>
    public class EconomyManager : ServiceBehaviour<EconomyManager>
    {
        /// <summary>
        /// Absorbs floating point drift so a purchase the player can visibly afford never fails by
        /// a fraction of a coin. Scaled by the price, because doubles lose absolute precision as
        /// numbers grow.
        /// </summary>
        const double SpendTolerance = 1e-9;

        [FormerlySerializedAs("_startingCoins")]
        [SerializeField] int _startingWallet;

        PrestigeService _prestige;
        IapService _iap;

        public double Wallet { get; private set; }

        /// <summary>
        /// Every coin ever earned. Only ever goes up - spending does not touch it, and nothing in
        /// the game resets it. This is the leaderboard score; ascension is paid in Singularity, not
        /// from here. It is multiplied by <see cref="CoinMultiplier"/> exactly like Wallet is.
        /// </summary>
        public double LifetimeEarned { get; private set; }

        /// <summary>
        /// Every permanent coin bonus the player has, 1 when they have none: completed ascensions,
        /// and anything bought from the store that pays forever.
        ///
        /// Read fresh on every gain rather than cached at load. An ascension changes it mid-session
        /// and so does a purchase - or a restore, which can hand one back on a phone that has never
        /// seen it - and a field seeded once in Start would keep paying the old rate until the app
        /// restarted.
        ///
        /// The two multiply rather than add. Added, the one bought with money would be worth less
        /// the further the player had already ascended, which is exactly backwards; multiplied, each
        /// is worth the same proportion of whatever the other has already built up. This is also the
        /// single place either of them is applied - see <see cref="AddCoins"/>.
        /// </summary>
        public double CoinMultiplier
        {
            get
            {
                if (_prestige == null) Services.TryGet(out _prestige);
                if (_iap == null) Services.TryGet(out _iap);

                double multiplier = _prestige != null ? _prestige.CoinMultiplier : 1d;
                if (_iap != null) multiplier *= _iap.CoinMultiplier;

                return multiplier;
            }
        }

        /// <summary>
        /// False until the file has been read. Nothing may be written back to the save before this
        /// flips - see <see cref="Persist"/>.
        /// </summary>
        bool _loaded;

        protected override void Awake()
        {
            base.Awake();
            Wallet = Math.Max(0, _startingWallet);

            // Awake, not Start, and that is load-bearing. Anything that pays the player before this
            // has run would push a wallet of zero back through Persist and over the real one - and
            // there is such a caller: DailyService banks yesterday's unclaimed quests from
            // OnApplicationPause, which Unity raises before any Start at all. Reading here closes
            // the window instead of asking every future payer to know about it.
            //
            // Safe to read this early because SaveService is [DefaultExecutionOrder(-90)] and loads
            // the file in its own Awake, so it has both registered and parsed by the time an
            // unordered component's Awake runs.
            if (!Services.TryGet<SaveService>(out var save)) return;

            Wallet = Math.Max(0d, save.Data.Wallet);
            LifetimeEarned = Math.Max(Wallet, save.Data.LifetimeEarned);
            _loaded = true;
        }

        void Start() => GameEvents.RaiseCoinsChanged(Wallet, 0d); // seed the HUD

        public void AddCoins(double amount)
        {
            if (!(amount > 0d)) return; // also rejects NaN, which would poison the wallet forever

            amount *= CoinMultiplier;

            Wallet += amount;
            LifetimeEarned += amount;

            Persist();
            GameEvents.RaiseCoinsChanged(Wallet, amount);
        }

        /// <summary>
        /// What AddCoins would actually bank for a raw amount, without banking it. Anything that
        /// quotes a payout before making it - the offline welcome screen above all - must ask here
        /// rather than multiply on its own, or the number on screen and the number in the wallet
        /// drift apart.
        /// </summary>
        public double PreviewGain(double raw) => raw > 0d ? raw * CoinMultiplier : 0d;

        public bool CanAfford(double amount) => amount > 0d && Wallet >= amount - Tolerance(amount);

        public bool TrySpendCoins(double amount)
        {
            if (!CanAfford(amount)) return false;

            Wallet = Math.Max(0d, Wallet - amount);

            Persist();
            GameEvents.RaiseCoinsChanged(Wallet, -amount);
            return true;
        }

        static double Tolerance(double amount) => Math.Abs(amount) * SpendTolerance;

        /// <summary>
        /// Only flags the save as dirty; SaveService debounces the actual write, which matters when
        /// a full stack pushes a coin change through here several times a second.
        ///
        /// Refuses to write anything before <see cref="Awake"/> has read the file. Without that
        /// guard a single coin paid too early replaces a loaded wallet and, worse, a loaded
        /// LifetimeEarned - which nothing in the game can rebuild, because it is the one number that
        /// is never derived from anything else. A belt to Awake's braces: the load already happens
        /// as early as it can, and this makes the failure impossible rather than merely unlikely.
        /// </summary>
        void Persist()
        {
            if (!_loaded) return;
            if (!Services.TryGet<SaveService>(out var save)) return;

            save.Data.Wallet = Wallet;
            save.Data.LifetimeEarned = LifetimeEarned;
            save.MarkDirty();
        }
    }
}
