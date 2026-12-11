using System;
using System.IO;
using Game.Core;
using UnityEngine;

namespace Game.Save
{
    /// <summary>
    /// Single owner of the save file. Systems read and write <see cref="Data"/> directly and call
    /// <see cref="MarkDirty"/>; this class decides when that actually hits the disk.
    ///
    /// Writes are debounced rather than immediate because coins change several times a second while
    /// a stack is being ground, and a file write per coin would stutter on a phone.
    /// </summary>
    [DefaultExecutionOrder(-90)]
    public class SaveService : ServiceBehaviour<SaveService>
    {
        [Tooltip("Seconds to wait after the last change before writing.")]
        [SerializeField] float _writeDelay = 1f;

        [Tooltip("Turn off to always start from a clean slate while testing.")]
        [SerializeField] bool _loadOnStart = true;

        bool _dirty;
        float _timer;
        bool _suppressStamp;
        bool _sealed;

        public SaveData Data { get; private set; } = new();

        public string FilePath => Path.Combine(Application.persistentDataPath, "scrap_save.json");

        /// <summary>Where a write lands before it is allowed to replace the live file.</summary>
        string TempPath => FilePath + ".tmp";

        /// <summary>
        /// The previous good save. Read only when the live file is missing or unreadable, which is
        /// the only case it exists for.
        /// </summary>
        string BackupPath => FilePath + ".bak";

        protected override void Awake()
        {
            base.Awake();
            if (_loadOnStart) Load();
        }

        void Update()
        {
            if (!_dirty) return;

            _timer -= Time.unscaledDeltaTime;
            if (_timer > 0f) return;

            StampAndWrite();
        }

        /// <summary>Queues a write. Cheap enough to call from any setter.</summary>
        public void MarkDirty()
        {
            if (_sealed) return;

            _dirty = true;
            _timer = _writeDelay;
        }

        void OnApplicationPause(bool paused)
        {
            // On Android this is the last callback guaranteed to run before the process may die.
            //
            // Unconditional, not "only when dirty": this write is what stamps LastSeenUtcTicks, and
            // an idle player backgrounding the app still needs that stamp or offline income would
            // be measured from whenever they last earned a coin.
            if (paused) StampAndWrite();
        }

        void OnApplicationQuit() => StampAndWrite();

        /// <summary>
        /// Records "the player was here just now" and writes. Every routine save path goes through
        /// this, so the timestamp is never older than the last thing that happened in the session.
        /// </summary>
        public void StampAndWrite()
        {
            if (!_suppressStamp) Data.LastSeenUtcTicks = DateTime.UtcNow.Ticks;
            WriteNow();
        }

        /// <summary>
        /// Backdates the "last seen" stamp and stops this session from writing over it again.
        ///
        /// The suppression is the whole point. Quitting - including exiting play mode in the Editor -
        /// runs StampAndWrite, so a rewind without it is erased on the way out and the next launch
        /// sees no time passed at all. Debug tooling only; nothing in gameplay calls this.
        /// </summary>
        public void RewindLastSeen(TimeSpan amount)
        {
            long baseline = Data.LastSeenUtcTicks > 0 ? Data.LastSeenUtcTicks : DateTime.UtcNow.Ticks;

            Data.LastSeenUtcTicks = Math.Max(0L, baseline - amount.Ticks);
            _suppressStamp = true;
            WriteNow();
        }

        /// <summary>
        /// Writes exactly what is in <see cref="Data"/>, timestamp included. Kept separate from
        /// <see cref="StampAndWrite"/> so tools that deliberately rewrite LastSeenUtcTicks - the
        /// debug panel's time travel above all - are not undone by the write that persists them.
        /// </summary>
        public void WriteNow()
        {
            if (_sealed) return;

            _dirty = false;

            try
            {
                string json = JsonUtility.ToJson(Data, prettyPrint: true);

                // Never written in place. Android may kill a backgrounded process at any moment and
                // OnApplicationPause writes at exactly that moment, so overwriting the live file is
                // a window in which the process can die with half a save on disk - and half a save
                // does not parse, which used to mean the run, the upgrades and the purchases were
                // silently gone. Write elsewhere, make it durable, then swap.
                WriteThrough(TempPath, json);

                // Rotate rather than overwrite. If the process dies between these two moves the
                // live file is missing but the previous one is intact, and Load reads it.
                if (File.Exists(FilePath))
                {
                    if (File.Exists(BackupPath)) File.Delete(BackupPath);
                    File.Move(FilePath, BackupPath);
                }

                File.Move(TempPath, FilePath);
            }
            catch (Exception e)
            {
                // A failed write must never take gameplay down with it.
                Debug.LogError($"[SaveService] Could not write '{FilePath}': {e.Message}");
            }
        }

        /// <summary>
        /// The save as it would be written, without writing it. What the cloud backup uploads, so
        /// the copy on the server is the same bytes the file would have held - compact rather than
        /// indented, because the indentation is there for reading a file on a desk and the upload
        /// pays for every character of it.
        /// </summary>
        public string ToJson() => JsonUtility.ToJson(Data, prettyPrint: false);

        /// <summary>
        /// Replaces the entire save with one that came from somewhere else, and puts it on disk
        /// immediately. The cloud restore is the only caller, and the whole file is replaced rather
        /// than merged on purpose: quest progress, ad allowances and ownership are consistent with
        /// each other and with nothing else, so a field-by-field merge produces a save that never
        /// existed on either phone.
        ///
        /// Callers must reload the app afterwards. Roughly seven services cache what they need out
        /// of Data during their Start and the wallet is read in an Awake, so a save swapped underneath
        /// a running session leaves every one of them describing the file that was here before.
        /// </summary>
        public bool Adopt(SaveData data)
        {
            if (data == null) return false;

            SaveMigrator.Migrate(data);
            Data = data;

            _dirty = false;
            _suppressStamp = false;

            // Clamped rather than restamped. Honouring the stamp is what pays the player the offline
            // income they earned while the other phone was asleep, so overwriting it with "now" would
            // charge them for restoring; but a phone whose clock ran ahead would otherwise hand over
            // a timestamp in the future, and every consumer of it measures backwards from now.
            long now = DateTime.UtcNow.Ticks;
            if (Data.LastSeenUtcTicks <= 0L || Data.LastSeenUtcTicks > now) Data.LastSeenUtcTicks = now;

            WriteNow();

            // Sealed the moment the file is safely down, and never unsealed. Everything that was
            // running a second ago still holds the old save's numbers in its own fields - the wallet
            // above all - and any one of them writing back before the reload lands would put a
            // dismantled version of the save the player just replaced on top of the one they chose.
            // The reload reads the disk, so nothing is lost by refusing every write from here.
            _sealed = true;
            return true;
        }

        /// <summary>
        /// True once a restore has replaced the save and the app is on its way to reloading. Nothing
        /// in gameplay needs to ask; it is here so a second restore cannot start behind the first.
        /// </summary>
        public bool IsSealed => _sealed;

        /// <summary>
        /// Writes a file and does not return until the bytes are on the disk itself.
        ///
        /// The plain write helpers return once the operating system has accepted the data, which on
        /// a phone can be well before it is stored. Swapping a file whose contents are still in a
        /// kernel buffer is the same failure this whole path exists to prevent, one layer down.
        /// </summary>
        static void WriteThrough(string path, string contents)
        {
            using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
            using var writer = new StreamWriter(stream);

            writer.Write(contents);
            writer.Flush();
            stream.Flush(flushToDisk: true);
        }

        void Load()
        {
            if (TryLoad(FilePath)) return;

            if (TryLoad(BackupPath))
            {
                Debug.LogWarning($"[SaveService] '{FilePath}' was unreadable; recovered the previous save.");

                // The unreadable file is removed rather than left in place, so the next write has
                // nothing to promote into the backup slot and the good copy stays the good copy.
                TryDelete(FilePath);
                return;
            }

            if (File.Exists(FilePath) || File.Exists(BackupPath))
                Debug.LogError("[SaveService] No readable save on disk. Starting fresh.");
        }

        /// <summary>
        /// Reads one candidate file into <see cref="Data"/>. False means "this file cannot be used",
        /// whether it is absent, empty, or damaged - the caller treats all three the same way.
        /// </summary>
        bool TryLoad(string path)
        {
            if (!File.Exists(path)) return false;

            try
            {
                // FromJson returns null for an empty file and throws for a malformed one.
                var loaded = JsonUtility.FromJson<SaveData>(File.ReadAllText(path));
                if (loaded == null) return false;

                Data = loaded;

                // Before anything reads Data: an older file is brought up to the current shape here
                // so no consumer ever has to branch on Version.
                SaveMigrator.Migrate(Data);
                return true;
            }
            catch (Exception e)
            {
                Debug.LogError($"[SaveService] Could not read '{path}': {e.Message}");
                return false;
            }
        }

        static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch (Exception e)
            {
                Debug.LogError($"[SaveService] Could not delete '{path}': {e.Message}");
            }
        }

        /// <summary>
        /// Throws the save away. Wired to a debug button, and handy between test runs.
        ///
        /// Takes the backup with it. Leaving that behind would mean the next launch found no live
        /// file, recovered the run from the backup, and reported the wipe as a failure to nobody.
        /// </summary>
        public void DeleteSave()
        {
            Data = new SaveData();
            _dirty = false;

            TryDelete(FilePath);
            TryDelete(BackupPath);
            TryDelete(TempPath);
        }
    }
}
