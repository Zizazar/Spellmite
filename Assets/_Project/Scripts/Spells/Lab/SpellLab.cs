#if UNITY_EDITOR
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Spellmite
{
    [DefaultExecutionOrder(-60)]
    public sealed class SpellLab : MonoBehaviour
    {
        [SerializeField] private ParasiteBody parasite;
        [SerializeField] private PlayerBrain player;
        [SerializeField] private HostBody gruntPrefab;
        [SerializeField] private TMP_FontAsset font;
        [SerializeField] private SpellData[] spells;

        private enum Scenario { Single, Group, Moving, Injured }

        private static readonly int[] Distances = { 5, 10, 20 };
        private readonly Dictionary<Health, float> targetHealth = new();
        private readonly HashSet<Health> hitTargets = new();
        private readonly Dictionary<SpellData, SpellLabDraft> drafts = new();

        private SpellLabPanel panel;
        private SpellLabDraft draft;
        private HostBody body;
        private SpellCaster caster;
        private HostBody movingTarget;
        private Transform attempt;
        private Scenario scenario;
        private int distanceIndex = 1;
        private bool endless = true;
        private bool menuOpen;
        private float priorTimeScale;
        private CursorLockMode priorCursorLock;
        private bool priorCursorVisible;
        private float attemptStart;
        private int casts;
        private int hits;
        private float directDamage;
        private float tickDamage;
        private float healing;
        private float previousBodyHp;
        private float resistanceSpent;
        private float firstCast;
        private float latestCast;
        private float firstEffect;
        private float nextReady;

        private void Start()
        {
            priorTimeScale = Time.timeScale;
            priorCursorLock = Cursor.lockState;
            priorCursorVisible = Cursor.visible;
            player.PracticeSlotOnly = true;
            Health.AnyHurtByPlayer += OnTargetDamage;
            panel = new SpellLabPanel(transform, font);
            panel.Build(spells, SelectSpell, ChangeScenario, ChangeDistance, ChangeEndless, ResetAttempt, RestoreDraft,
                SaveDraft, () => SetMenu(false));
            int first = System.Array.FindIndex(spells, spell => spell.name == "Fireball");
            panel.SetSpellIndex(Mathf.Max(0, first));
            SelectSpell(Mathf.Max(0, first));
            SetMenu(true);
        }

        private void OnDestroy()
        {
            Health.AnyHurtByPlayer -= OnTargetDamage;
            if (panel == null) return;
            if (player != null)
            {
                player.PracticeMenuOpen = false;
                player.PracticeSlotOnly = false;
            }
            Time.timeScale = priorTimeScale;
            Cursor.lockState = priorCursorLock;
            Cursor.visible = priorCursorVisible;
            foreach (var item in drafts.Values) item.Dispose();
        }

        private void Update()
        {
            var keyboard = Keyboard.current;
            if (keyboard != null && keyboard.tabKey.wasPressedThisFrame && !panel.IsEditingText)
                SetMenu(!menuOpen);
            if (!menuOpen && keyboard != null && keyboard.rKey.wasPressedThisFrame)
                ResetAttempt();

            if (!menuOpen && movingTarget != null && !movingTarget.Health.IsDead)
            {
                float elapsed = Time.time - attemptStart;
                float direction = Mathf.Repeat(elapsed + 1.5f, 6f) < 3f ? 1f : -1f;
                movingTarget.SetInput(new ControlInput { Move = Vector3.right * direction, Aim = Vector3.back });
            }
        }

        private void LateUpdate()
        {
            if (casts > 0)
            {
                float currentHp = body.Health.Current;
                if (currentHp > previousBodyHp)
                {
                    healing += currentHp - previousBodyHp;
                    MarkEffect();
                }
                previousBodyHp = currentHp;
                if (nextReady < 0f && body.IsPossessed && !body.IsStunned && caster.CanCast(0))
                    nextReady = Time.time - latestCast;
            }
            panel.ShowResults(draft.Source, casts, hits, hitTargets.Count, directDamage, tickDamage, healing,
                firstEffect, nextReady, caster.CooldownRemaining(0), caster.IsCasting || body.IsStunned, body.Health.Current,
                body.Health.Max, body.Resistance01, resistanceSpent, body.IsPossessed);
        }

        private void SetMenu(bool open)
        {
            menuOpen = open;
            player.PracticeMenuOpen = open;
            Time.timeScale = open ? 0f : priorTimeScale;
            Cursor.lockState = open ? CursorLockMode.None : CursorLockMode.Locked;
            Cursor.visible = open;
            panel.SetOpen(open);
        }

        private void SelectSpell(int index)
        {
            var spell = spells[index];
            if (!drafts.TryGetValue(spell, out draft)) drafts.Add(spell, draft = new SpellLabDraft(spell));
            panel.ShowFields(draft, ResetAttempt);
            ResetAttempt();
        }

        private void RestoreDraft()
        {
            var previous = draft;
            drafts.Remove(previous.Source);
            SelectSpell(System.Array.IndexOf(spells, previous.Source));
            previous.Dispose();
        }

        private void SaveDraft()
        {
            if (!draft.HasChanges) return;
            panel.ShowSaveResult(draft.Save());
        }

        private void ChangeScenario(int index)
        {
            scenario = (Scenario)index;
            panel.SetDistanceVisible(scenario == Scenario.Single);
            ResetAttempt();
        }

        private void ChangeDistance(int index)
        {
            distanceIndex = index;
            ResetAttempt();
        }

        private void ChangeEndless(bool value)
        {
            endless = value;
            ResetAttempt();
        }

        private void ResetAttempt()
        {
            if (attempt != null)
            {
                attempt.gameObject.SetActive(false);
                Destroy(attempt.gameObject);
            }
            attempt = new GameObject("Attempt").transform;
            attempt.SetParent(transform, false);
            targetHealth.Clear();
            hitTargets.Clear();
            movingTarget = null;
            casts = hits = 0;
            directDamage = tickDamage = healing = resistanceSpent = 0f;
            firstEffect = nextReady = -1f;
            attemptStart = Time.time;

            body = SpawnBody(new Vector3(0f, 0.05f, 0f), Quaternion.identity);
            body.EndlessPossession = endless;
            caster = body.GetComponent<SpellCaster>();
            caster.PracticeEffects = attempt;
            caster.SpellFired += OnCast;
            caster.SpellHit += OnSpellHit;
            caster.SetSpell(0, draft.Spell);
            if (scenario == Scenario.Injured) body.Health.Consume(body.Health.Max * 0.55f);
            parasite.Possess(body);

            switch (scenario)
            {
                case Scenario.Single: SpawnTarget(0f, Distances[distanceIndex]); break;
                case Scenario.Group:
                    SpawnTarget(-1.4f, 2.0f);
                    SpawnTarget(0.3f, 3.2f);
                    SpawnTarget(2.8f, 4.4f);
                    break;
                case Scenario.Moving: movingTarget = SpawnTarget(0f, 10f); break;
            }
            previousBodyHp = body.Health.Current;
        }

        private HostBody SpawnTarget(float x, float z)
        {
            var target = SpawnBody(new Vector3(x, 0.05f, z), Quaternion.Euler(0f, 180f, 0f));
            targetHealth.Add(target.Health, target.Health.Current);
            return target;
        }

        private HostBody SpawnBody(Vector3 position, Quaternion rotation)
        {
            var actor = Instantiate(gruntPrefab, transform.TransformPoint(position), transform.rotation * rotation, attempt);
            if (actor.TryGetComponent(out EnemyBrain brain)) brain.enabled = false;
            return actor;
        }

        private void OnCast(float cost)
        {
            if (casts++ == 0) firstCast = Time.time;
            latestCast = Time.time;
            nextReady = -1f;
            resistanceSpent += cost;
        }

        private void OnSpellHit(Health target)
        {
            if (casts == 0 || !targetHealth.ContainsKey(target)) return;
            hits++;
            hitTargets.Add(target);
            MarkEffect();
        }

        private void OnTargetDamage(Health target, float _, bool overTime)
        {
            if (casts == 0 || !targetHealth.TryGetValue(target, out float previous)) return;
            float dealt = previous - target.Current;
            targetHealth[target] = target.Current;
            if (overTime) tickDamage += dealt;
            else directDamage += dealt;
        }

        private void MarkEffect()
        {
            if (firstEffect < 0f) firstEffect = Time.time - firstCast;
        }
    }
}
#endif
