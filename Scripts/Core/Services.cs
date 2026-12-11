using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Core
{
    /// <summary>
    /// Static service locator with deferred resolution.
    ///
    /// Why this instead of a MonoSingleton base: with additive scenes there are two lifetimes -
    /// persistent managers living in Bootstrap, and per-level objects that come and go with the
    /// loaded scene. <see cref="WhenAvailable{T}"/> covers both with one mental model and removes
    /// every "manager in Bootstrap cannot find the object in Level_01" ordering race by design.
    /// </summary>
    public static class Services
    {
        static readonly Dictionary<Type, object> Registered = new();
        static readonly Dictionary<Type, List<Delegate>> Waiting = new();

        /// <summary>
        /// Cleared before every play session so Enter Play Mode without Domain Reload cannot
        /// carry a destroyed service (or a stale callback) over from the previous run.
        /// </summary>
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            Registered.Clear();
            Waiting.Clear();
        }

        /// <summary>
        /// Drops callbacks still waiting for a service that has not registered yet. Called just
        /// before the app reloads itself into Bootstrap - the cloud restore is the only thing that
        /// does - because a waiter belongs to an object that is about to be destroyed, and honouring
        /// it after the reload would call into that corpse the moment the new service appears.
        ///
        /// The registrations themselves are deliberately left alone: every service unregisters from
        /// its own OnDestroy, Unity runs those before the incoming scene's Awake, and clearing the
        /// table early would strand anything that still asks for a service this frame.
        /// </summary>
        internal static void ClearPendingWaits() => Waiting.Clear();

        public static void Register<T>(T service) where T : class
        {
            if (service == null)
            {
                Debug.LogError($"[Services] Refusing to register a null {typeof(T).Name}.");
                return;
            }

            var type = typeof(T);
            if (Registered.TryGetValue(type, out var existing) && !IsDead(existing))
            {
                Debug.LogWarning(
                    $"[Services] {type.Name} is already registered ({existing}). Overwriting with {service}.");
            }

            Registered[type] = service;

            if (!Waiting.TryGetValue(type, out var callbacks) || callbacks.Count == 0) return;

            // Copy before invoking: a callback is allowed to register/unregister other services.
            var pending = callbacks.ToArray();
            callbacks.Clear();
            foreach (var callback in pending)
            {
                try
                {
                    ((Action<T>)callback).Invoke(service);
                }
                catch (Exception e)
                {
                    Debug.LogException(e);
                }
            }
        }

        public static void Unregister<T>(T service) where T : class
        {
            var type = typeof(T);
            // Only remove if the caller still owns the slot - a replacement may already live there.
            if (Registered.TryGetValue(type, out var current) && !ReferenceEquals(current, service)) return;
            Registered.Remove(type);
        }

        public static bool TryGet<T>(out T service) where T : class
        {
            if (Registered.TryGetValue(typeof(T), out var found))
            {
                if (IsDead(found))
                {
                    Registered.Remove(typeof(T));
                }
                else
                {
                    service = (T)found;
                    return true;
                }
            }

            service = null;
            return false;
        }

        public static T Get<T>() where T : class
        {
            if (TryGet<T>(out var service)) return service;
            throw new InvalidOperationException(
                $"[Services] {typeof(T).Name} is not registered. " +
                "Either it lives in a scene that is not loaded yet, or its Awake has not run. " +
                "Use Services.WhenAvailable<T>() if the timing is not guaranteed.");
        }

        /// <summary>
        /// Invokes <paramref name="callback"/> immediately if the service already exists, otherwise
        /// the moment it registers. This is the order-independent way to reach across scenes.
        /// Always pair with <see cref="StopWaiting{T}"/> in OnDestroy/OnDisable.
        /// </summary>
        public static void WhenAvailable<T>(Action<T> callback) where T : class
        {
            if (callback == null) return;

            if (TryGet<T>(out var service))
            {
                callback(service);
                return;
            }

            if (!Waiting.TryGetValue(typeof(T), out var callbacks))
            {
                callbacks = new List<Delegate>();
                Waiting[typeof(T)] = callbacks;
            }

            callbacks.Add(callback);
        }

        public static void StopWaiting<T>(Action<T> callback) where T : class
        {
            if (callback == null) return;
            if (Waiting.TryGetValue(typeof(T), out var callbacks)) callbacks.Remove(callback);
        }

        /// <summary>
        /// A destroyed UnityEngine.Object compares equal to null but is not a real null reference,
        /// so an entry left behind by a missing Unregister must be treated as absent.
        /// </summary>
        static bool IsDead(object candidate) => candidate is UnityEngine.Object obj && obj == null;
    }
}
