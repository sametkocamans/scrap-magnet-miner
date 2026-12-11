using System;
using UnityEngine;

namespace Game.Save
{
    /// <summary>
    /// Brings an older save file up to <see cref="SaveData.CurrentVersion"/>.
    ///
    /// Steps are deliberately one-way and sequential - v1 to v2, then v2 to v3 - so a file that has
    /// been sitting on a phone for three releases walks through every step in order rather than
    /// needing one migration per version pair.
    ///
    /// A migration never drops data it cannot interpret. Fields it does not understand simply stay
    /// where JsonUtility put them.
    /// </summary>
    public static class SaveMigrator
    {
        public static void Migrate(SaveData data)
        {
            if (data == null) return;

            int from = data.Version;
            if (from >= SaveData.CurrentVersion) return;

            if (data.Version < 2) MigrateV1ToV2(data);
            if (data.Version < 3) MigrateV2ToV3(data);
            if (data.Version < 4) MigrateV3ToV4(data);
            if (data.Version < 5) MigrateV4ToV5(data);
            if (data.Version < 6) MigrateV5ToV6(data);
            if (data.Version < 7) MigrateV6ToV7(data);
            if (data.Version < 8) MigrateV7ToV8(data);
            if (data.Version < 9) MigrateV8ToV9(data);
            if (data.Version < 10) MigrateV9ToV10(data);
            if (data.Version < 11) MigrateV10ToV11(data);
            if (data.Version < 12) MigrateV11ToV12(data);
            if (data.Version < 13) MigrateV12ToV13(data);
            if (data.Version < 14) MigrateV13ToV14(data);

            data.Version = SaveData.CurrentVersion;
            Debug.Log($"[SaveMigrator] Save upgraded from version {from} to {data.Version}.");
        }

        /// <summary>
        /// v1 held a single int wallet and no notion of time. The int moves into the double wallet
        /// and seeds LifetimeEarned - an existing player's coins are the only earnings record we
        /// have, and crediting them is more generous than starting their prestige track at zero.
        /// </summary>
        static void MigrateV1ToV2(SaveData data)
        {
            data.Wallet = Math.Max(0, data.Coins);
            data.LifetimeEarned = data.Wallet;
            data.Coins = 0; // legacy field is dead from here on

            // Stamping "now" rather than 0 means the upgrade itself never pays out offline income.
            data.LastSeenUtcTicks = DateTime.UtcNow.Ticks;
            data.PendingOfflineCoins = 0d;
            data.DisplayName ??= "";
        }

        /// <summary>
        /// v3 added hired workers. A v2 player simply had none, so an empty list is the correct
        /// state - but the field must exist, because JsonUtility leaves a missing List as null.
        ///
        /// LastSeenUtcTicks is re-stamped: the pre-v3 timestamp predates any worker being hirable,
        /// so honouring it would pay offline income for a period that could not have earned any.
        /// </summary>
        static void MigrateV2ToV3(SaveData data)
        {
            data.Workers ??= new System.Collections.Generic.List<WorkerEntry>();
            data.LastSeenUtcTicks = DateTime.UtcNow.Ticks;
        }

        /// <summary>
        /// v4 remembers which level the player was in. A pre-v4 save only ever saw the first level,
        /// and empty already means exactly that, so this is a shape fix rather than a data change:
        /// JsonUtility writes null over a string field that is absent from the file.
        /// </summary>
        static void MigrateV3ToV4(SaveData data)
        {
            data.CurrentLevelScene ??= "";
        }

        /// <summary>
        /// v5 added raw-material stockpiles and processing plants. Both start empty for an existing
        /// player: material is only ever earned by grinding ore, and crediting a retroactive pile
        /// for a player who has never seen the mechanic would hand them a finished factory on the
        /// first launch. The lists must still exist, because JsonUtility leaves an absent List null.
        /// </summary>
        static void MigrateV4ToV5(SaveData data)
        {
            data.Resources ??= new System.Collections.Generic.List<ResourceEntry>();
            data.Factories ??= new System.Collections.Generic.List<FactoryEntry>();
        }

        /// <summary>
        /// v6 added prestige. A pre-v6 player has never ascended, so zero is correct - this is a
        /// shape fix rather than a data change, since JsonUtility already leaves an absent numeric
        /// field at 0. The method exists so the intent is written down where the next version will
        /// look for it. An early v6 build also wrote LifetimeEarnedAtRunStart; the field is gone and
        /// JsonUtility drops what it does not recognise, so those files need nothing done to them.
        /// </summary>
        static void MigrateV5ToV6(SaveData data)
        {
            data.PrestigeCount = Math.Max(0, data.PrestigeCount);
        }

        /// <summary>
        /// v7 added the daily gift and its quests. Every field starts at zero for an existing player,
        /// which reads as "never claimed, nothing rolled" - exactly right, and it means the upgrade
        /// itself hands out today's gift on the next launch rather than swallowing it.
        ///
        /// The list must still be created: JsonUtility leaves an absent List null, and the day roll
        /// writes into it before anything checks.
        /// </summary>
        static void MigrateV6ToV7(SaveData data)
        {
            data.Quests ??= new System.Collections.Generic.List<QuestEntry>();
            data.DailyStreak = Math.Max(0, data.DailyStreak);
        }

        /// <summary>
        /// v8 added the leaderboard identity. Both fields are deliberately left empty rather than
        /// minted here: an existing player's PlayerId is created by the leaderboard service on the
        /// first launch that actually reaches the table, so a save upgraded on a device that never
        /// goes online never claims a row. Shape fix only - JsonUtility writes null over an absent
        /// string, and every reader of these two treats null and empty the same way.
        /// </summary>
        static void MigrateV7ToV8(SaveData data)
        {
            data.DisplayName ??= "";
            data.PlayerId ??= "";
        }

        /// <summary>
        /// v9 added the name claim. Left empty on purpose even for a player who already published a
        /// name: nothing was reserving it before this version, so the save cannot honestly say it
        /// holds one. An empty claim is what asks the player to choose - which is the right outcome,
        /// since the name they had may since have been taken by somebody else.
        /// </summary>
        static void MigrateV8ToV9(SaveData data)
        {
            data.NameClaimId ??= "";
        }

        /// <summary>
        /// v10 added achievements and the two counters they needed.
        ///
        /// Nothing is granted here, and nothing needs to be: an existing player's milestones are
        /// evaluated on the next poll from the statistics that were already in the file, so a
        /// finished save opens the panel with everything it has genuinely earned already unlocked
        /// and waiting to be claimed.
        ///
        /// The two new counters start at zero even for a save that has been played for weeks, which
        /// is honest rather than lossy - nothing in the file ever recorded how many lumps were
        /// carried by hand or how many Singularities were pressed, so there is nothing to seed them
        /// from. Those milestones are simply earned again, which for an existing player is a few
        /// minutes of the thing they were already doing.
        ///
        /// The list must still be created: JsonUtility leaves an absent List null, and the first
        /// unlock writes into it before anything checks.
        /// </summary>
        static void MigrateV9ToV10(SaveData data)
        {
            data.Achievements ??= new System.Collections.Generic.List<AchievementEntry>();
            data.TotalOreCarried = Math.Max(0d, data.TotalOreCarried);
            data.TotalSingularityCrafted = Math.Max(0, data.TotalSingularityCrafted);
        }

        /// <summary>
        /// v11 added rewarded ads and the allowances they spend.
        ///
        /// Empty is exactly right for an existing player, and generously so: no cooldown has been
        /// started and no watch has been counted, so the first launch after the upgrade offers every
        /// placement immediately. The day stamp is deliberately left at 0 rather than set to today -
        /// it disagrees with the calendar, which is precisely what makes the first read roll the day
        /// and start the counts from a known state.
        ///
        /// The list must still be created: JsonUtility leaves an absent List null, and the first
        /// watch writes into it before anything checks.
        /// </summary>
        static void MigrateV10ToV11(SaveData data)
        {
            data.Ads ??= new System.Collections.Generic.List<AdEntry>();
        }

        /// <summary>
        /// v12 added the store.
        ///
        /// Empty is the only honest answer: nothing was ever sold before this version, so no
        /// existing save can be owed a product. It is also the safe one - the store is asked for its
        /// receipts on request, and a player who somehow did pay gets everything back through
        /// restore rather than through a guess made here.
        ///
        /// The list must still be created: JsonUtility leaves an absent List null, and the first
        /// purchase writes into it before anything checks.
        /// </summary>
        static void MigrateV11ToV12(SaveData data)
        {
            data.Purchases ??= new System.Collections.Generic.List<PurchaseEntry>();
        }

        /// <summary>
        /// v13 added the cloud backup and the code that retrieves it.
        ///
        /// Deliberately mints nothing. A code is reserved on the server, and a migration runs on a
        /// phone that may well be in flight mode - claiming an identifier is not something this can
        /// honestly do, and a code written here that PlayFab never accepted would be printed on the
        /// panel and fail on the day it was needed. The first backup that reaches the server mints
        /// it instead, which is also the first moment there is anything to retrieve.
        ///
        /// Shape fix only: JsonUtility writes null over an absent string, and every reader of these
        /// two treats null and empty the same way.
        /// </summary>
        static void MigrateV12ToV13(SaveData data)
        {
            data.RestoreCode ??= "";
            data.RestoreClaimId ??= "";
        }

        /// <summary>
        /// v14 added the weekly Singularity league.
        ///
        /// Nothing to carry over, and that is the whole content of this step: both new fields are
        /// numbers, JsonUtility writes zero into an absent one, and zero week ticks is a week no
        /// save can be in - so the first Singularity forged after the update opens the player's
        /// first week rather than adding to a week that never happened.
        ///
        /// Deliberately does not backfill from the stockpile either. Singularity in hand was forged
        /// at some point in this save's life, and counting it as this week's work would hand every
        /// existing player a score the league is not measuring.
        /// </summary>
        static void MigrateV13ToV14(SaveData data)
        {
            data.WeeklySingularity = 0d;
            data.WeeklySingularityWeekUtcTicks = 0L;
        }
    }
}
