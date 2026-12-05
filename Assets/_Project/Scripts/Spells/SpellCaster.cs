using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using UnityEngine;

namespace Spellmite
{
    // The spells a body knows. They belong to the body: EnemyBrain and the parasite cast the same slots.
    // HostBody calls TryCast from its input; aim is read from the body when the spell fires.
    [RequireComponent(typeof(HostBody))]
    public class SpellCaster : MonoBehaviour
    {
        [SerializeField, Tooltip("Hand / muzzle the spells come from")] private Transform castPoint;
        [SerializeField] private List<SpellData> spells = new();
        [SerializeField, Tooltip("Length of the aim ray that projectiles converge on")] private float aimDistance = 100f;
        [SerializeField, Min(0f), Tooltip("Radius around the crosshair ray that can acquire a projectile target")] private float aimAssistRadius = 0.45f;
        [SerializeField, Tooltip("Barrage spells land on this below the aim point")] private LayerMask groundMask = 1;

        private HostBody body;
        private BuffHolder buffs;
        private float[] readyTimes;
        private readonly RaycastHit[] aimBuffer = new RaycastHit[16];
        private readonly Collider[] aimAssistBuffer = new Collider[32];

        public int SlotCount => spells.Count;
        public bool IsCasting { get; private set; }

        internal Transform PracticeEffects { get; set; }
        internal event Action<float> SpellFired;
        internal event Action<Health> SpellHit;

        private void Awake()
        {
            body = GetComponent<HostBody>();
            buffs = GetComponent<BuffHolder>();
            readyTimes = new float[spells.Count];

            if (castPoint == null)
            {
                castPoint = new GameObject("CastPoint").transform;
                castPoint.SetParent(transform, false);
                castPoint.localPosition = new Vector3(0f, 1.2f, 0.5f);
            }
        }

        public SpellData GetSpell(int slot) => slot >= 0 && slot < spells.Count ? spells[slot] : null;

        public bool IsReady(int slot) => GetSpell(slot) != null && Time.time >= readyTimes[slot];

        public bool CanCast(int slot) => !IsCasting && IsReady(slot);

        // Seconds until the slot is ready again (HUD), 0 = ready
        public float CooldownRemaining(int slot) => GetSpell(slot) != null ? Mathf.Max(0f, readyTimes[slot] - Time.time) : 0f;

        // Runtime only (Spellbook "Slot 1" test button, the boss's skeletons): puts a spell into a slot, ready to cast
        public void SetSpell(int slot, SpellData spell)
        {
            while (spells.Count <= slot) spells.Add(null);
            spells[slot] = spell;
            if (readyTimes.Length < spells.Count) Array.Resize(ref readyTimes, spells.Count);
            readyTimes[slot] = 0f;
        }

        // castTimeScale: windup multiplier from the controller, 0 = the spell's CastTime as is
        public bool TryCast(int slot, float castTimeScale = 1f)
        {
            if (!CanCast(slot)) return false;
            StartCast(slot, spells[slot], castTimeScale);
            return true;
        }

        // A spell the body doesn't know (the parasite's stolen one): no slot, the caller keeps its cooldown
        public void CastUnslotted(SpellData spell, float castTimeScale) => StartCast(-1, spell, castTimeScale);

        private void StartCast(int slot, SpellData spell, float castTimeScale)
        {
            float castTime = spell.CastTime * (castTimeScale > 0f ? castTimeScale : 1f);
            Cast(slot, spell, castTime, destroyCancellationToken).Forget();
        }

        // Enemies wind up (CastVfx telegraphs it) and then fire. The player fires at once and recovers for the same time
        // afterwards, like Risk of Rain: the shot answers the press, the cost comes after
        private async UniTaskVoid Cast(int slot, SpellData spell, float castTime, CancellationToken token)
        {
            IsCasting = true;
            bool possessed = body.IsPossessed;
            if (possessed) Fire(slot, spell);
            GameObject telegraph = spell.CastVfx != null ? Instantiate(spell.CastVfx, castPoint.position, castPoint.rotation, castPoint) : null;
            float endTime = Time.time + castTime;
            try
            {
                // Stun, death or a change of controller cancels the windup (or ends the recovery early)
                while (Time.time < endTime)
                {
                    await UniTask.NextFrame(token);
                    if (body.Health.IsDead || body.IsStunned || body.IsPossessed != possessed) return;
                }
                if (!possessed) Fire(slot, spell);
            }
            finally
            {
                IsCasting = false;
                if (telegraph != null) Destroy(telegraph);
            }
        }

        private void Fire(int slot, SpellData spell)
        {
            if (!body.IsPossessed && spell.Kind == SpellKind.Projectile &&
                ParasiteBody.Instance != null && ParasiteBody.Instance.IsFlyingToHost) return;

            if (slot >= 0) readyTimes[slot] = Time.time + spell.Cooldown;
            float before = body.Resistance01;
            if (body.IsPossessed)
            {
                body.DrainResistance(spell.ResistanceCost);
                BodyCamera.Kick(spell.CameraKick);
            }
            SpellFired?.Invoke(before - body.Resistance01);
            if (spell.SelfBuff != null && buffs != null) buffs.Apply(spell.SelfBuff);

            switch (spell.Kind)
            {
                case SpellKind.Projectile:
                    FireProjectiles(spell);
                    break;
                case SpellKind.Nova:
                    if (spell.AreaVfx != null) Destroy(Instantiate(spell.AreaVfx, transform.position, Quaternion.identity, PracticeEffects), 5f);
                    SpellProjectile.DamageArea(spell, body.Health, body.IsPossessed, body.Center, body.SpellDamageScale, SpellHit);
                    break;
                case SpellKind.Barrage:
                    Barrage(spell, GroundPoint(AimPoint()), body.IsPossessed, body.SpellDamageScale, destroyCancellationToken).Forget();
                    break;
            }
        }

        private void FireProjectiles(SpellData spell)
        {
            Vector3 origin = castPoint.position;
            Ray aimRay = GetAimRay();
            Vector3 point = AimPoint(aimRay, out var directHit, out float aimDepth);
            bool fromPlayer = body.IsPossessed;
            Collider target = fromPlayer
                ? FindCrosshairTarget(aimRay, directHit, aimDepth, spell.Speed * spell.Lifetime)
                : null;
            if (target != null) point = target.bounds.center;
            Vector3 dir = point - origin;
            dir = dir.sqrMagnitude > 1e-4f ? dir.normalized : transform.forward;

            if (spell.MuzzleVfx != null) Destroy(Instantiate(spell.MuzzleVfx, origin, Quaternion.LookRotation(dir), PracticeEffects), 2f);

            for (int i = 0; i < spell.Count; i++)
            {
                float angle = spell.Count > 1 ? Mathf.Lerp(-0.5f, 0.5f, i / (spell.Count - 1f)) * spell.SpreadAngle : 0f;
                SpellProjectile.Launch(spell, body.Health, fromPlayer, origin, Quaternion.AngleAxis(angle, Vector3.up) * dir,
                    body.SpellDamageScale, target, PracticeEffects, SpellHit);
            }
        }

        // The point is locked when the spell fires: the VFX falls from above, Count area hits land after BarrageDelay
        private async UniTaskVoid Barrage(SpellData spell, Vector3 point, bool fromPlayer, float damageScale, CancellationToken token)
        {
            // Euler(90, 0, 0) points the VFX's forward down. 8 s: the orbital beam lingers for about 6
            if (spell.AreaVfx != null)
            {
                var vfx = spell.BarrageVfxOnGround
                    ? Instantiate(spell.AreaVfx, point, Quaternion.identity, PracticeEffects)
                    : Instantiate(spell.AreaVfx, point + Vector3.up * spell.BarrageHeight, Quaternion.Euler(90f, 0f, 0f), PracticeEffects);
                Destroy(vfx, 8f);
            }
            await UniTask.Delay(TimeSpan.FromSeconds(spell.BarrageDelay), cancellationToken: token);
            for (int i = 0; i < spell.Count; i++)
            {
                if (i > 0) await UniTask.Delay(TimeSpan.FromSeconds(spell.BarrageInterval), cancellationToken: token);
                if (!isActiveAndEnabled) return;
                SpellProjectile.DamageArea(spell, body.Health, fromPlayer, point + Vector3.up * 0.5f, damageScale, SpellHit);
            }
        }

        // The floor under the aim point, so a barrage aimed at a body rains around its feet
        private Vector3 GroundPoint(Vector3 point) =>
            Physics.Raycast(point + Vector3.up * 0.5f, Vector3.down, out var hit, 20f, groundMask, QueryTriggerInteraction.Ignore) ? hit.point : point;

        private Ray GetAimRay()
        {
            Vector3 aim = body.AimDirection.sqrMagnitude > 1e-4f ? body.AimDirection.normalized : transform.forward;
            // Start the ray level with the cast point so nothing between the camera and the body counts
            Vector3 origin = body.AimOrigin;
            origin += aim * Mathf.Max(0f, Vector3.Dot(castPoint.position - origin, aim));

            return new Ray(origin, aim);
        }

        private Vector3 AimPoint() => AimPoint(GetAimRay(), out _, out _);

        // Where the controller's aim ray hits, so shots from the hand converge on the crosshair
        private Vector3 AimPoint(Ray ray, out Collider directHit, out float nearest)
        {
            directHit = null;
            Vector3 point = ray.GetPoint(aimDistance);
            nearest = aimDistance;
            int count = Physics.RaycastNonAlloc(ray, aimBuffer, aimDistance, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
            {
                var hit = aimBuffer[i];
                if (hit.distance >= nearest || hit.collider.GetComponentInParent<HostBody>() == body) continue;
                nearest = hit.distance;
                point = hit.point;
                directHit = hit.collider;
            }
            return point;
        }

        private Collider FindCrosshairTarget(Ray ray, Collider directHit, float aimDepth, float flightRange)
        {
            if (aimAssistRadius <= 0f || flightRange <= 0f) return null;
            if (directHit != null && aimDepth <= flightRange && IsVisibleEnemy(ray.origin, directHit))
                return directHit;

            float maxDepth = Mathf.Min(aimDepth, flightRange);
            float step = Mathf.Max(aimAssistRadius * 0.75f, 0.1f);
            for (float depth = 0f; ; depth = Mathf.Min(depth + step, maxDepth))
            {
                Vector3 sample = ray.GetPoint(depth);
                int count = Physics.OverlapSphereNonAlloc(sample, aimAssistRadius, aimAssistBuffer, ~0, QueryTriggerInteraction.Collide);
                Collider closest = null;
                float closestOffset = float.PositiveInfinity;
                for (int i = 0; i < count; i++)
                {
                    Collider candidate = aimAssistBuffer[i];
                    Vector3 fromRay = Vector3.ProjectOnPlane(candidate.bounds.center - sample, ray.direction);
                    float offset = fromRay.sqrMagnitude;
                    if (offset >= closestOffset || !IsVisibleEnemy(ray.origin, candidate)) continue;
                    closest = candidate;
                    closestOffset = offset;
                }

                if (closest != null || depth >= maxDepth) return closest;
            }
        }

        private bool IsVisibleEnemy(Vector3 aimOrigin, Collider candidate)
        {
            var health = candidate.GetComponentInParent<Health>();
            if (health == null || health == body.Health || health.IsDead || Teams.IsPlayerSide(health)) return false;

            Vector3 center = candidate.bounds.center;
            return HasClearPath(aimOrigin, center, health) && HasClearPath(castPoint.position, center, health);
        }

        private bool HasClearPath(Vector3 origin, Vector3 point, Health target)
        {
            Vector3 offset = point - origin;
            float distance = offset.magnitude;
            if (distance < 1e-4f) return true;

            int count = Physics.RaycastNonAlloc(origin, offset / distance, aimBuffer, distance, ~0, QueryTriggerInteraction.Collide);
            for (int i = 0; i < count; i++)
            {
                Collider blocker = aimBuffer[i].collider;
                if (blocker.GetComponentInParent<Health>() != target && SpellProjectile.CanHit(blocker, body.Health, true))
                    return false;
            }
            return true;
        }
    }
}
