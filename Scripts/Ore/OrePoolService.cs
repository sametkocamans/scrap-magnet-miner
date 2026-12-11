using System.Collections.Generic;
using Game.Config;
using Game.Core;
using Game.Utils;
using UnityEngine;

namespace Game.Ore
{
    /// <summary>
    /// One pool per ore type, all rooted under this service.
    ///
    /// The pool root deliberately lives in Bootstrap and not in a level scene: unloading a level
    /// must not destroy instances the pool still believes it owns.
    /// </summary>
    public class OrePoolService : ServiceBehaviour<OrePoolService>
    {
        readonly Dictionary<OreData, PrefabPool<OreItem>> _pools = new();
        readonly Dictionary<OreItem, OreData> _owners = new();

        Transform _root;

        protected override void Awake()
        {
            base.Awake();
            _root = new GameObject("[OrePool]").transform;
            _root.SetParent(transform, false);
        }

        public void Prewarm(OreData data, int count)
        {
            if (data == null) return;
            GetOrCreatePool(data, count);
        }

        public OreItem Rent(OreData data, Vector3 position)
        {
            if (data == null)
            {
                Debug.LogError("[OrePoolService] Rent called with null OreData.");
                return null;
            }

            var pool = GetOrCreatePool(data, data.PoolPrewarm);
            if (pool == null) return null;

            var item = pool.Get();
            if (item == null) return null;

            // Identity is applied once per instance. Doing it here rather than at prewarm time
            // also covers instances the pool creates later, once demand exceeds the prewarm count.
            if (item.Data == null) item.Initialize(data);

            _owners[item] = data;
            item.SpawnAt(position);
            return item;
        }

        public void Return(OreItem item)
        {
            if (item == null) return;

            if (!_owners.TryGetValue(item, out var data) || !_pools.TryGetValue(data, out var pool))
            {
                // Not ours (or already returned): destroying is safer than leaking a live object.
                Debug.LogWarning($"[OrePoolService] Returned an ore this pool does not own: {item.name}.");
                Destroy(item.gameObject);
                return;
            }

            _owners.Remove(item);
            pool.Release(item);
        }

        /// <summary>Drops every pooled instance. Called when leaving a level for the menu.</summary>
        public void ClearAll()
        {
            foreach (var pool in _pools.Values) pool.Clear();
            _owners.Clear();
        }

        PrefabPool<OreItem> GetOrCreatePool(OreData data, int prewarm)
        {
            if (_pools.TryGetValue(data, out var existing)) return existing;

            if (data.Prefab == null)
            {
                Debug.LogError($"[OrePoolService] OreData '{data.name}' has no prefab assigned.");
                return null;
            }

            var pool = new PrefabPool<OreItem>(
                data.Prefab,
                _root,
                Mathf.Max(0, prewarm),
                Mathf.Max(1, data.PoolMaxSize),
                onGet: null,
                onRelease: item => item.ResetForPool());

            _pools[data] = pool;
            return pool;
        }
    }
}
