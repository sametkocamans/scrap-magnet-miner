using Game.Ore;
using UnityEngine;

namespace Game.Workers
{
    public enum WorkerState
    {
        ToOre,
        Collecting,
        ToGrinder,
        Unloading,
    }

    /// <summary>
    /// One hired NPC: walks to the patch, fills its back, walks to the grinder, empties it, repeats.
    ///
    /// No Rigidbody, no NavMeshAgent and no collider. The route is two points on flat ground, so a
    /// MoveTowards is not an approximation of pathfinding here - it *is* the path, and it costs
    /// nothing with a dozen of these on a phone. Give the level real obstacles and this is the one
    /// class that has to change.
    /// </summary>
    [DisallowMultipleComponent]
    public class WorkerAgent : MonoBehaviour
    {
        [Tooltip("Holds only the placeholder mesh. Drop the rigged model here - no scripts below.")]
        [SerializeField] Transform _visualRoot;

        [SerializeField] WorkerCarry _carry;

        [Header("Animation (optional until the real model arrives)")]
        [Tooltip("Leave empty for the placeholder. Assign the model's Animator once it exists.")]
        [SerializeField] Animator _animator;

        [SerializeField] string _speedParameter = "Speed";
        [SerializeField] string _carryingParameter = "Carrying";

        [Tooltip("Seconds to smooth the Speed parameter. The state machine snaps 0 -> MoveSpeed in " +
                 "one frame, which pops the locomotion blend tree.")]
        [SerializeField] float _speedDamping = 0.1f;

        WorkerStation _station;
        WorkerData _data;
        int _index;

        WorkerState _state = WorkerState.ToOre;
        float _timer;

        int _speedHash;
        int _carryingHash;
        bool _hasSpeedParameter;
        bool _hasCarryingParameter;

        public WorkerState State => _state;

        void Awake()
        {
            if (_carry == null) _carry = GetComponent<WorkerCarry>();

            _hasSpeedParameter = !string.IsNullOrEmpty(_speedParameter);
            _hasCarryingParameter = !string.IsNullOrEmpty(_carryingParameter);

            if (_hasSpeedParameter) _speedHash = Animator.StringToHash(_speedParameter);
            if (_hasCarryingParameter) _carryingHash = Animator.StringToHash(_carryingParameter);
        }

        /// <summary>Called by the station right after spawning. Nothing runs before this.</summary>
        public void Configure(WorkerStation station, WorkerData data, int index, int level)
        {
            _station = station;
            _data = data;
            _index = index;

            if (_carry != null) _carry.Configure(data != null ? data.GetCarryCapacity(level) : 1);

            _state = WorkerState.ToOre;
            _timer = 0f;
        }

        /// <summary>
        /// Resizes the backpack of a worker already on its round, after the crew's level was bought.
        ///
        /// Deliberately not a second <see cref="Configure"/> call: that resets the state machine, so
        /// a worker halfway to the grinder with a full load would turn around and walk back to the
        /// patch it has nothing left to take from. The capacity is the only thing a level changes,
        /// and raising it mid-round is safe - the carry only ever compares its count against it.
        /// </summary>
        public void ApplyLevel(int level)
        {
            if (_carry == null || _data == null) return;
            _carry.Configure(_data.GetCarryCapacity(level));
        }

        void Update()
        {
            if (_station == null || _data == null || _carry == null) return;

            switch (_state)
            {
                case WorkerState.ToOre:
                    if (MoveTowardsFlat(_station.GetMinePosition(_index)))
                    {
                        _state = WorkerState.Collecting;
                        _timer = 0f;
                    }
                    break;

                case WorkerState.Collecting:
                    TickCollecting();
                    break;

                case WorkerState.ToGrinder:
                    if (MoveTowardsFlat(_station.GetUnloadPosition(_index)))
                    {
                        _state = WorkerState.Unloading;
                        _timer = 0f;
                    }
                    break;

                case WorkerState.Unloading:
                    TickUnloading();
                    break;
            }
        }

        void TickCollecting()
        {
            if (_carry.IsFull)
            {
                _state = WorkerState.ToGrinder;
                return;
            }

            PushAnimator(0f);

            _timer -= Time.deltaTime;
            if (_timer > 0f) return;

            _timer = _data.CollectInterval;

            var node = _station.Node;
            if (node == null) return;

            // Reserve before taking: a failed take must give the slot straight back, otherwise an
            // empty patch would slowly starve the worker of its own capacity.
            if (!_carry.TryReserveSlot(out int predictedIndex)) return;

            if (!node.TryTakeNearest(transform.position, out var ore))
            {
                _carry.ReleaseSlot();
                return;
            }

            ore.AttractTo(
                _carry.CarryPoint,
                _carry.GetSlotLocalPosition(predictedIndex),
                _carry.GetSlotLocalRotation(predictedIndex),
                _data.AttractDuration,
                OnOreArrived,
                OnOreAborted);
        }

        void TickUnloading()
        {
            PushAnimator(0f);

            if (_carry.IsEmpty)
            {
                _state = WorkerState.ToOre;
                return;
            }

            _timer -= Time.deltaTime;
            if (_timer > 0f) return;

            _timer = _data.DeliverInterval;

            var grinder = _station.Grinder;
            if (grinder == null) return;

            if (_carry.TryPopTop(out var ore)) grinder.Deliver(ore);
        }

        void OnOreArrived(OreItem item)
        {
            _carry.ConfirmSlot(item);
            if (_carry.IsFull) _state = WorkerState.ToGrinder;
        }

        void OnOreAborted(OreItem item) => _carry.ReleaseSlot();

        /// <summary>Walks on the XZ plane only; the worker keeps whatever height it was placed at.</summary>
        bool MoveTowardsFlat(Vector3 target)
        {
            var position = transform.position;
            target.y = position.y;

            var toTarget = target - position;
            float distance = toTarget.magnitude;

            if (distance <= _data.ArriveDistance)
            {
                PushAnimator(0f);
                return true;
            }

            float step = _data.MoveSpeed * Time.deltaTime;
            transform.position = Vector3.MoveTowards(position, target, step);

            if (distance > 0.001f)
            {
                var look = Quaternion.LookRotation(toTarget / distance, Vector3.up);
                transform.rotation = Quaternion.Slerp(
                    transform.rotation, look, 1f - Mathf.Exp(-_data.TurnSpeed * Time.deltaTime));
            }

            PushAnimator(_data.MoveSpeed);
            return false;
        }

        void PushAnimator(float speed)
        {
            if (_animator == null) return;

            if (_hasSpeedParameter) _animator.SetFloat(_speedHash, speed, _speedDamping, Time.deltaTime);
            if (_hasCarryingParameter) _animator.SetBool(_carryingHash, !_carry.IsEmpty);
        }
    }
}
