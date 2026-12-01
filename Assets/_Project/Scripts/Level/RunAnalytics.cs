using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameJam.Localization;
using Unity.Services.Analytics;
using Unity.Services.Core;
using UnityEngine;
using UnityEngine.UnityConsent;

namespace Spellmite
{
    internal static class RunAnalytics
    {
        private const string ConsentKey = "analytics.consent";
        private const string Tutorial = "tutorial";
        private const string TowerFloor = "tower_floor";
        private const string Boss = "boss";
        private const string None = "none";
        private const int MaxPendingEvents = 128;
        private const double FlushSpacingSeconds = 1d;

        private static readonly Queue<CustomEvent> pending = new();
        private static bool allowed;
        private static bool initializing;
        private static bool ready;
        private static bool flushScheduled;
        private static double nextFlushAt;
        private static string runId;
        private static double runStartedAt;
        private static double? previousEventAt;
        private static string stage;
        private static string tutorialStep;
        private static float tutorialActiveSeconds;
        private static int tutorialRetries;
        private static int floorNumber;
        private static int floorDeaths;
        private static int floorFalls;
        private static bool usedStolenSpell;
        private static StageCounts counts;

        private struct StageCounts
        {
            public int LeapAttempts, Possessions, RecoveryPossessions;
            public int VoluntaryExits, ResistanceExits, BodyDeathExits;
            public int Deaths, Falls;
        }

        internal static bool HasConsentChoice => PlayerPrefs.HasKey(ConsentKey);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset()
        {
            allowed = initializing = ready = false;
            flushScheduled = false;
            nextFlushAt = 0d;
            pending.Clear();
            ResetRun();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void RestoreConsent()
        {
            if (HasConsentChoice) ApplyConsent(PlayerPrefs.GetInt(ConsentKey) == 1);
        }

        internal static void SetConsent(bool granted)
        {
            PlayerPrefs.SetInt(ConsentKey, granted ? 1 : 0);
            PlayerPrefs.Save();
            ApplyConsent(granted);
        }

        private static void ApplyConsent(bool granted)
        {
            if (granted && !allowed && ready)
                nextFlushAt = Time.realtimeSinceStartupAsDouble + FlushSpacingSeconds;
            allowed = granted;
            ConsentState consent = EndUserConsent.GetConsentState();
            consent.AnalyticsIntent = granted ? ConsentStatus.Granted : ConsentStatus.Denied;
            EndUserConsent.SetConsentState(consent);
            if (!allowed) pending.Clear();
            else if (!initializing && !ready) Initialize().Forget();
        }

        private static async UniTaskVoid Initialize()
        {
            initializing = true;
            try
            {
                await UnityServices.InitializeAsync().AsUniTask();
                ready = true;
                // The SDK starts its own upload when analytics consent takes effect.
                nextFlushAt = Time.realtimeSinceStartupAsDouble + FlushSpacingSeconds;
                bool hasPending = pending.Count > 0;
                while (allowed && pending.Count > 0) AnalyticsService.Instance.RecordEvent(pending.Dequeue());
                if (hasPending) Flush();
            }
            catch (Exception exception)
            {
                pending.Clear();
                Debug.LogWarning($"Unity Analytics initialization failed: {exception.Message}");
            }
            finally
            {
                initializing = false;
            }
        }

        internal static void BeginMenu()
        {
            ResetRun();
            BeginRun();
        }

        internal static bool MenuReady()
        {
            if (!allowed) return false;
            RecordEntry("sm_menu_ready");
            Flush();
            return true;
        }

        internal static void ControlReady()
        {
            RecordEntry("sm_control_ready");
            stage = Tutorial;
            tutorialStep = "Possess";
            RecordTutorial("sm_tutorial_step_started");
            Flush();
        }

        private static void RecordEntry(string name) => Record(name,
            ("ui_language", Loc.Language), ("game_platform", Application.platform.ToString()));

        internal static void AdvanceTutorial(string nextStep, bool completedPrevious)
        {
            if (stage != Tutorial) return;
            if (tutorialStep == nextStep)
            {
                // After a room reset, the next possession starts another attempt at the same fight.
                RecordTutorial("sm_tutorial_step_started");
                Flush();
                return;
            }

            EndTutorialStep(completedPrevious);
            tutorialStep = nextStep;
            tutorialActiveSeconds = 0f;
            tutorialRetries = 0;
            stage = Tutorial;
            RecordTutorial("sm_tutorial_step_started");
            Flush();
        }

        internal static void FinishTutorial()
        {
            EndTutorialStep(true);
            Flush();
        }

        private static void EndTutorialStep(bool completed)
        {
            if (stage != Tutorial) return;
            if (completed) RecordTutorial("sm_tutorial_step_completed");
            EndStage(completed ? "completed" : "skipped");
        }

        internal static void TickTutorial(float activeSeconds)
        {
            if (stage == Tutorial) tutorialActiveSeconds += activeSeconds;
        }

        internal static void TutorialFall()
        {
            if (stage != Tutorial) return;
            counts.Falls++;
            if (tutorialStep != "Fight") tutorialRetries++;
            RecordTutorial("sm_tutorial_fall");
            Flush();
        }

        internal static void TutorialRoomRestarted()
        {
            if (stage != Tutorial) return;
            tutorialRetries++;
            RecordTutorial("sm_tutorial_room_restarted");
            Flush();
        }

        internal static void ResistanceHintShown()
        {
            if (stage != Tutorial) return;
            RecordTutorial("sm_tutorial_resistance_hint");
            Flush();
        }

        private static void RecordTutorial(string name) => Record(name, ("tutorial_step", tutorialStep),
            ("step_active_sec", tutorialActiveSeconds), ("step_retries", tutorialRetries));

        internal static void EnterTower(int floorIndex, SpellData carriedSpell)
        {
            if (runId == null) BeginRun();
            Record("sm_tower_entered", ("carried_spell_id", SpellId(carriedSpell)));
            ArriveOnFloor(floorIndex);
        }

        internal static void ArriveOnFloor(int floorIndex)
        {
            if (floorNumber != floorIndex + 1)
            {
                EndStage("arrived_next_floor");
                stage = TowerFloor;
                floorNumber = floorIndex + 1;
                floorDeaths = floorFalls = 0;
            }
            FloorMilestone("sm_floor_arrived");
        }

        internal static void FloorMilestone(string name)
        {
            Record(name, ("floor_number", floorNumber), ("floor_deaths", floorDeaths), ("floor_falls", floorFalls));
            Flush();
        }

        internal static void TowerFall()
        {
            if (stage != TowerFloor && stage != Boss) return;
            counts.Falls++;
            floorFalls++;
            FloorMilestone("sm_floor_fall");
        }

        internal static void ParasiteDied()
        {
            if (stage == null) return;
            counts.Deaths++;
            if (floorNumber == 0) return;
            floorDeaths++;
            FloorMilestone("sm_floor_parasite_died");
        }

        internal static void LeapAttempt()
        {
            if (stage != null) counts.LeapAttempts++;
        }

        internal static void Possessed(bool recovery)
        {
            if (stage == null) return;
            if (recovery) counts.RecoveryPossessions++;
            else counts.Possessions++;
        }

        internal static void VoluntaryExit() { if (stage != null) counts.VoluntaryExits++; }
        internal static void ResistanceExit() { if (stage != null) counts.ResistanceExits++; }
        internal static void BodyDeathExit() { if (stage != null) counts.BodyDeathExits++; }

        internal static void DevourAvailable(SpellCaster caster)
        {
            if (!allowed || stage == null) return;
            var spells = new List<string>();
            for (int slot = 0; slot < caster.SlotCount; slot++)
            {
                SpellData spell = caster.GetSpell(slot);
                if (spell != null) spells.Add(SpellId(spell));
            }
            Record("sm_devour_available", ("available_spell_ids", string.Join(",", spells)),
                ("stage_type", stage), ("tutorial_step", tutorialStep ?? None), ("floor_number", floorNumber));
            Flush();
        }

        internal static void SpellStolen(SpellData spell)
        {
            usedStolenSpell = false;
            SpellMilestone("sm_spell_stolen", spell);
        }

        internal static void StolenSpellCast(SpellData spell)
        {
            if (usedStolenSpell) return;
            usedStolenSpell = true;
            SpellMilestone("sm_stolen_spell_first_cast", spell);
        }

        private static void SpellMilestone(string name, SpellData spell)
        {
            if (stage == null) return;
            Record(name, ("stolen_spell_id", SpellId(spell)), ("stage_type", stage),
                ("tutorial_step", tutorialStep ?? None), ("floor_number", floorNumber));
            Flush();
        }

        private static string SpellId(SpellData spell) => spell == null ? None
            : string.IsNullOrEmpty(spell.NameKey) ? spell.name : spell.NameKey;

        internal static void BossStarted(int bossFloor)
        {
            EndStage("boss_started");
            // The proximity trigger can start the fight just before the lift arrives.
            if (bossFloor > 0 && bossFloor != floorNumber)
            {
                floorNumber = bossFloor;
                floorDeaths = floorFalls = 0;
            }
            stage = Boss;
            BossMilestone("sm_boss_started");
        }

        internal static void BossMilestone(string name, int bossFloor = 0)
        {
            Record(name, ("floor_number", bossFloor > 0 ? bossFloor : floorNumber));
            Flush();
        }

        internal static void BossPhaseChanged(int previousIndex, int nextIndex)
        {
            Record("sm_boss_phase_changed", ("floor_number", floorNumber),
                ("boss_phase_from", previousIndex + 1), ("boss_phase_to", nextIndex + 1));
            Flush();
        }

        internal static void BossWon(int bossFloor, float runSeconds)
        {
            RunStats stats = RunStats.Instance;
            Record("sm_boss_won", ("floor_number", bossFloor > 0 ? bossFloor : floorNumber), ("tower_run_sec", runSeconds),
                ("run_kills", stats != null ? stats.Kills : 0), ("run_deaths", stats != null ? stats.Deaths : 0),
                ("run_possessions", stats != null ? stats.Possessions : 0), ("run_best_chain", stats != null ? stats.BestChain : 0));
            EndStage("victory");
            Flush();
        }

        internal static void Restart(string source)
        {
            EndStage("restarted");
            Record("sm_run_restarted", ("restart_source", source), ("floor_number", floorNumber));
            Flush();
            ResetRun();
        }

        private static void EndStage(string reason)
        {
            if (stage == null) return;
            Record("sm_body_stage_summary", ("stage_type", stage), ("tutorial_step", tutorialStep ?? None),
                ("floor_number", floorNumber), ("stage_end_reason", reason), ("leap_attempts", counts.LeapAttempts),
                ("body_possessions", counts.Possessions), ("recovery_possessions", counts.RecoveryPossessions),
                ("voluntary_exits", counts.VoluntaryExits), ("resistance_exits", counts.ResistanceExits),
                ("body_death_exits", counts.BodyDeathExits), ("stage_deaths", counts.Deaths), ("stage_falls", counts.Falls),
                ("step_active_sec", stage == Tutorial ? tutorialActiveSeconds : 0f),
                ("step_retries", stage == Tutorial ? tutorialRetries : 0));
            counts = default;
            stage = tutorialStep = null;
        }

        private static void BeginRun()
        {
            runId = Guid.NewGuid().ToString("N");
            runStartedAt = Time.realtimeSinceStartupAsDouble;
        }

        private static void ResetRun()
        {
            runId = stage = tutorialStep = null;
            previousEventAt = null;
            floorNumber = floorDeaths = floorFalls = tutorialRetries = 0;
            tutorialActiveSeconds = 0f;
            usedStolenSpell = false;
            counts = default;
        }

        private static void Record(string name, params (string Key, object Value)[] parameters)
        {
            if (!allowed || runId == null || (!ready && !initializing)) return;
            double now = Time.realtimeSinceStartupAsDouble;
            var data = new CustomEvent(name)
            {
                ["sm_run_id"] = runId,
                ["run_elapsed_sec"] = now - runStartedAt,
                ["event_gap_sec"] = previousEventAt.HasValue ? now - previousEventAt.Value : 0d
            };
            previousEventAt = now;
            foreach (var (key, value) in parameters) data[key] = value;

            if (ready) AnalyticsService.Instance.RecordEvent(data);
            else if (pending.Count < MaxPendingEvents) pending.Enqueue(data);
        }

        private static void Flush()
        {
            if (!allowed || !ready || flushScheduled) return;
            flushScheduled = true;
            FlushCheckpoint(Application.exitCancellationToken).Forget();
        }

        private static async UniTaskVoid FlushCheckpoint(CancellationToken token)
        {
            try
            {
                // A single cast can trigger the cast, first hit, and victory events in one frame.
                await UniTask.Yield(PlayerLoopTiming.LastPostLateUpdate, token);
                double remaining = nextFlushAt - Time.realtimeSinceStartupAsDouble;
                if (remaining > 0d)
                    await UniTask.Delay(TimeSpan.FromSeconds(remaining), DelayType.Realtime, cancellationToken: token);

                if (!allowed || !ready) return;
                nextFlushAt = Time.realtimeSinceStartupAsDouble + FlushSpacingSeconds;
                AnalyticsService.Instance.Flush();
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            finally
            {
                flushScheduled = false;
            }
        }
    }
}
