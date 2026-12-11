using Game.Core;
using Game.Economy;
using Game.Ore;
using Game.Player;
using Game.Progression;
using PrimeTween;
using UnityEngine;

namespace Game.Buildings
{
    /// <summary>
    /// Drains the player's stack while they stand in its zone, converting each lump into coins.
    ///
    /// Payment happens on arrival at the intake, and an ore in flight has already left the stack -
    /// so walking away mid-flight still pays out. That is deliberate; it feels generous rather
    /// than punishing.
    ///
    /// Every lump also banks one unit of its material in <see cref="ResourceService"/>. The coins
    /// keep the arcade loop instant; the material is what a processing plant several levels later
    /// will consume, which is what stops an early mine from ever becoming irrelevant. One lump is
    /// exactly one unit on purpose - it makes a recipe reading "20 Iron" mean twenty lumps, with
    /// no conversion rate for anyone to reason about.
    ///
    /// The player's half of the feed is also where <see cref="ComboService"/> is driven from. This
    /// machine is the only thing that can tell a hauled stack from a worker's lump, so it owns the
    /// boundaries of a delivery run: one opens on the first lump to pop and closes when the stack
    /// runs dry or the player steps out.
    /// </summary>
    public class GrinderMachine : MonoBehaviour
    {
        [SerializeField] PlayerTriggerZone _zone;

        [Tooltip("Holds only placeholder meshes. Drop the real machine model here.")]
        [SerializeField] Transform _visualRoot;

        [SerializeField] Transform _intakePoint;

        [Header("Timing")]
        [Tooltip(
            "How long a lump takes to fly from the stack to the intake. Purely visual - payment " +
            "happens on arrival, and the drain is paced by PlayerStats.GrindInterval instead.")]
        [SerializeField] float _flightDuration = 0.25f;

        EconomyManager _economy;
        ResourceService _resources;
        OrePoolService _pool;
        ComboService _combo;
        PlayerContext _player;
        float _timer;

        /// <summary>True while a hauled stack is draining into the machine.</summary>
        bool _runActive;

        /// <summary>
        /// Streak multiplier locked in when the current run opened. Deliberately not cleared when
        /// the run ends: a lump already in flight has left the stack and will still be paid for
        /// (that generosity is the documented behaviour above), and it has to be paid at the rate
        /// its own run earned. The next BeginRun overwrites it.
        /// </summary>
        double _runMultiplier = 1d;

        // Cached because the arrival callback is handed to a tween on every lump, and a method group
        // converted at the call site allocates a delegate each time - several a second per worker.
        System.Action<OreItem> _onPlayerArrived;
        System.Action<OreItem> _onWorkerArrived;

        /// <summary>
        /// The authored scale of <see cref="_visualRoot"/>, captured before anything animates it.
        /// A punch is a relative animation, so this is the value it has to be measured against.
        /// </summary>
        Vector3 _visualScale = Vector3.one;

        /// <summary>Where anything being fed in should aim. Workers walk to this.</summary>
        public Transform IntakePoint => _intakePoint != null ? _intakePoint : transform;

        void Awake()
        {
            if (_zone == null) _zone = GetComponentInChildren<PlayerTriggerZone>();
            if (_intakePoint == null) _intakePoint = transform;
            if (_visualRoot != null) _visualScale = _visualRoot.localScale;

            _onPlayerArrived = ore => Consume(ore, byPlayer: true);
            _onWorkerArrived = ore => Consume(ore, byPlayer: false);
        }

        void OnEnable()
        {
            if (_zone == null) return;
            _zone.PlayerEntered += OnPlayerEntered;
            _zone.PlayerExited += OnPlayerExited;
        }

        void OnDisable()
        {
            if (_zone == null) return;
            _zone.PlayerEntered -= OnPlayerEntered;
            _zone.PlayerExited -= OnPlayerExited;
        }

        void Start()
        {
            Services.TryGet(out _economy);
            Services.TryGet(out _resources);
            Services.TryGet(out _pool);
            Services.TryGet(out _combo);
        }

        void Update()
        {
            if (_player == null || _economy == null || _pool == null) return;

            _timer -= Time.deltaTime;
            if (_timer > 0f) return;

            var stack = _player.Stack;
            if (stack == null) return;

            // The drain rate is an upgradable player stat, so it is read here rather than serialized
            // on the machine: this same intake exists once per level, and three copies of the number
            // would be three places for a purchase to fail to apply. Bailing on a missing Stats is
            // the same call PlayerMover makes - the player cannot walk either, and PlayerContext has
            // already logged why.
            var stats = _player.Stats;
            if (stats == null) return;

            // Opened before the pop so the streak sees the load the player actually walked in with.
            if (!_runActive && !stack.IsEmpty) BeginRun(stack);

            if (!stack.TryPopTop(out var ore))
            {
                // Ran dry - that is a completed delivery, which is what a streak counts.
                FinishRun(drained: true);
                return;
            }

            _timer = stats.GrindInterval;
            Send(ore, _onPlayerArrived);
        }

        void BeginRun(StackController stack)
        {
            _runActive = true;
            _runMultiplier = _combo != null ? _combo.BeginRun(stack.UsedWeight, stack.Capacity) : 1d;
        }

        void FinishRun(bool drained)
        {
            if (!_runActive) return;

            _runActive = false;
            _combo?.EndRun(drained);
        }

        /// <summary>
        /// Feeds one loose lump in and pays for it. This is the entry point for anything that is not
        /// the player - workers hold no PlayerContext and never trip the trigger zone, so routing
        /// them through the player path would mean pretending to be a player.
        ///
        /// Not gated by the consume interval on purpose: that interval paces the drain of a single
        /// stack, while several workers arriving at once should all be served.
        /// </summary>
        public void Deliver(OreItem ore) => Send(ore, _onWorkerArrived);

        void Send(OreItem ore, System.Action<OreItem> onArrived)
        {
            if (ore == null) return;

            ore.DeliverTo(IntakePoint, _flightDuration, onArrived);
            PunchVisual();
        }

        void OnPlayerEntered(PlayerContext player)
        {
            _player = player;
            _timer = 0f; // start consuming on the very next frame
        }

        void OnPlayerExited(PlayerContext player)
        {
            if (_player != player) return;

            _player = null;
            // Not drained: they left carrying something, so no delivery finished here.
            FinishRun(drained: false);
        }

        /// <summary>
        /// Pays for one arrived lump. <paramref name="byPlayer"/> separates the two feeds: the
        /// player emptying their own stack, and a worker walking one in. They pay identically -
        /// which is why one method serves both - but they are not the same event to a listener that
        /// wants evidence somebody is actually playing, and a full crew keeps this machine running
        /// at several lumps a second with the phone face down on a table.
        ///
        /// It is also what the streak multiplier is gated on. Only the player's half is paid at the
        /// combo rate; a worker's lump is worth exactly its base value however hot the streak is,
        /// which is what keeps the bonus a reward for playing rather than a raise on idle income.
        /// The material is one unit either way - the premium is in coins only, like a factory's
        /// manual press.
        /// </summary>
        void Consume(OreItem ore, bool byPlayer)
        {
            if (ore == null) return;

            var data = ore.Data;
            _pool.Return(ore);

            if (data == null || _economy == null) return;

            double coins = byPlayer ? data.BaseValue * _runMultiplier : data.BaseValue;

            _economy.AddCoins(coins);
            if (_resources != null) _resources.Add(data, 1d);

            GameEvents.RaiseOreProcessed(data, coins);
            if (byPlayer) GameEvents.RaiseOreDeliveredByPlayer(data);
        }

        /// <summary>
        /// A punch is relative: PrimeTween reads localScale when the tween starts and writes
        /// startValue + offset every frame, landing back on startValue only if it is allowed to
        /// finish. Killing one mid-swing leaves that offset baked into the transform, and the next
        /// punch then treats the wrong scale as its rest pose.
        ///
        /// That matters here more than anywhere else in the game because nothing else fires this
        /// often: a hauled stack pops a lump every 0.1s and a full crew walks more in on top of
        /// that, all faster than the 0.18s punch can finish. The error is signed, so it compounds
        /// as a random walk - a long drain eventually pushed localScale.y through zero, at which
        /// point the mesh inverted and grew downward through the floor.
        ///
        /// Same guard every other repeated punch in the project uses (the payment pads, the
        /// processing stations): let the running one finish rather than restarting it. The explicit
        /// reset is the belt to that braces - if a punch ever dies some other way, the next one
        /// still starts from the authored scale instead of inheriting the damage.
        /// </summary>
        void PunchVisual()
        {
            if (_visualRoot == null) return;
            if (Tween.GetTweensCount(_visualRoot) > 0) return;

            _visualRoot.localScale = _visualScale;
            Tween.PunchScale(_visualRoot, new Vector3(0.04f, 0.06f, 0.04f), 0.18f);
        }
    }
}
