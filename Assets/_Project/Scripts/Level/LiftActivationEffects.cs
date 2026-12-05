using PrimeTween;
using UnityEngine;
using UnityEngine.Rendering;
#if UNITY_EDITOR
using UnityEditor;
#endif

namespace Spellmite
{
    [ExecuteAlways, DisallowMultipleComponent]
    public sealed class LiftActivationEffects : MonoBehaviour
    {
        [SerializeField, Tooltip("Deck surface. Defaults to the lift platform or this transform.")]
        private Transform anchor;
        [SerializeField] private float surfaceOffset = 0.05f;
        [SerializeField, Tooltip("Show and animate the active effect in Scene View while editing.")]
        private bool previewInEditMode = true;

        [Header("Beam and Lights")]
        [SerializeField] private Color lightColor = new Color32(226, 240, 255, 255);
        [SerializeField, Min(0.5f)] private float beamHeight = 6f;
        [SerializeField, Min(0.1f)] private float beamRadius = 2.45f;
        [SerializeField, Range(0f, 1f)] private float beamOpacity = 0.22f;
        [SerializeField, Min(0f)] private float spotIntensity = 8f;
        [SerializeField, Min(0f)] private float pointIntensity = 0.9f;

        [Header("Dust")]
        [SerializeField] private Color dustColor = new Color32(214, 230, 245, 255);
        [SerializeField, Min(0.1f)] private float dustSpeed = 1.2f;
        [SerializeField, Min(0f)] private float dustDensity = 28f;

        [Header("Transition")]
        [SerializeField, Min(0.05f)] private float fadeInDuration = 1.3f;
        [SerializeField, Min(0.05f)] private float fadeOutDuration = 0.55f;

        private static readonly int TintId = Shader.PropertyToID("_Tint");
        private static readonly int OpacityId = Shader.PropertyToID("_Opacity");
        private static readonly int VisibilityId = Shader.PropertyToID("_Visibility");
        private const float SparkFraction = 0.075f;

        private GameObject effectsRoot;
        private Mesh beamMesh;
        private Material beamMaterial;
        private Material dustMaterial;
        private Light spot;
        private Light point;
        private ParticleSystem dust;
        private ParticleSystem sparks;
        private Tween fade;
        private float visibility;
        private bool active;

        private bool isPreview;

        private void OnEnable()
        {
            if (Application.IsPlaying(gameObject))
            {
                if (effectsRoot == null) CreateEffects();
                return;
            }

#if UNITY_EDITOR
            QueuePreviewRefresh();
#endif
        }

        private void CreateEffects()
        {
            // Load the shader assets directly so the runtime materials work in player builds.
            Shader beamShader = Resources.Load<Shader>("LiftActivation/LiftBeam");
            Shader dustShader = Resources.Load<Shader>("LiftActivation/LiftDust");
            if (beamShader == null || dustShader == null)
            {
                Debug.LogError("Lift activation shaders are missing from Resources/LiftActivation.", this);
                return;
            }

            Transform deck = anchor;
            if (deck == null && TryGetComponent(out TowerElevator elevator)) deck = elevator.Platform;
            if (deck == null) deck = transform;

            effectsRoot = CreateEffectObject("Lift Activation Effects", deck);
            effectsRoot.SetActive(false);
            effectsRoot.transform.localPosition = Vector3.up * surfaceOffset;

            GameObject beam = CreateEffectObject("Light Column", effectsRoot.transform);
            beamMesh = CreateBeamMesh();
            beam.AddComponent<MeshFilter>().sharedMesh = beamMesh;
            beamMaterial = new Material(beamShader);
            beamMaterial.SetColor(TintId, lightColor);
            beamMaterial.SetFloat(OpacityId, beamOpacity);
            MeshRenderer beamRenderer = beam.AddComponent<MeshRenderer>();
            beamRenderer.sharedMaterial = beamMaterial;
            beamRenderer.shadowCastingMode = ShadowCastingMode.Off;
            beamRenderer.receiveShadows = false;

            spot = CreateLight("Overhead Spot", LightType.Spot, beamHeight, beamHeight + beamRadius * 0.8f);
            spot.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            spot.spotAngle = Mathf.Clamp(2f * Mathf.Atan(beamRadius * 1.25f / beamHeight) * Mathf.Rad2Deg, 10f, 120f);
            spot.innerSpotAngle = spot.spotAngle * 0.55f;
            point = CreateLight("Platform Glow", LightType.Point, 0.25f, beamRadius * 1.6f);

            dustMaterial = new Material(dustShader);
            if (isPreview)
            {
                beamMesh.hideFlags = HideFlags.HideAndDontSave;
                beamMaterial.hideFlags = HideFlags.HideAndDontSave;
                dustMaterial.hideFlags = HideFlags.HideAndDontSave;
            }
            dust = CreateDust("Silver Dust", 0.025f, 0.07f, 0.7f, 128);
            sparks = CreateDust("Silver Sparks", 0.075f, 0.125f, 1f, 24);
            SetVisibility(0f);
        }

        public void Activate()
        {
            if (active || isPreview || !isActiveAndEnabled || effectsRoot == null) return;

            active = true;
            fade.Stop();
            effectsRoot.SetActive(true);
            SetVisibility(visibility);
            dust.Play(false);
            sparks.Play(false);
            fade = Tween.Custom(this, visibility, 1f, fadeInDuration,
                (effects, value) => effects.SetVisibility(value), Ease.InOutSine);
        }

        public void Deactivate(bool immediate = false)
        {
            if (effectsRoot == null || isPreview || (!active && !immediate)) return;

            active = false;
            fade.Stop();
            if (immediate || visibility <= 0f)
            {
                TurnOff();
                return;
            }

            dust.Stop(false, ParticleSystemStopBehavior.StopEmitting);
            sparks.Stop(false, ParticleSystemStopBehavior.StopEmitting);
            fade = Tween.Custom(this, visibility, 0f, fadeOutDuration,
                (effects, value) => effects.SetVisibility(value), Ease.InOutSine)
                .OnComplete(this, effects => effects.TurnOff());
        }

        private void OnDisable()
        {
#if UNITY_EDITOR
            EditorApplication.delayCall -= RefreshPreview;
            EditorApplication.update -= TickPreview;
            if (isPreview)
            {
                ReleaseEffects();
                return;
            }
#endif
            Deactivate(true);
        }

        private void OnDestroy() => ReleaseEffects();

        private void ReleaseEffects()
        {
            Release(effectsRoot);
            Release(beamMesh);
            Release(beamMaterial);
            Release(dustMaterial);
            effectsRoot = null;
            beamMesh = null;
            beamMaterial = null;
            dustMaterial = null;
            active = false;
            visibility = 0f;
            isPreview = false;
        }

        private void Release(Object generated)
        {
            if (generated == null) return;
            if (isPreview) DestroyImmediate(generated);
            else Destroy(generated);
        }

#if UNITY_EDITOR
        private static readonly int PreviewTimeId = Shader.PropertyToID("_PreviewTime");
        private double lastPreviewTick;
        private float previewTime;

        private void OnValidate() => QueuePreviewRefresh();

        private void QueuePreviewRefresh()
        {
            // Inspector validation can run during asset loading. Create objects on the editor loop.
            EditorApplication.delayCall -= RefreshPreview;
            EditorApplication.delayCall += RefreshPreview;
        }

        private void RefreshPreview()
        {
            if (this == null || Application.IsPlaying(gameObject)) return;

            EditorApplication.update -= TickPreview;
            if (isPreview) ReleaseEffects();
            if (isActiveAndEnabled && previewInEditMode && gameObject.scene.IsValid() && !EditorUtility.IsPersistent(this))
            {
                isPreview = true;
                CreateEffects();
                if (effectsRoot != null)
                {
                    active = true;
                    effectsRoot.SetActive(true);
                    SetVisibility(1f);
                    float warmup = Mathf.Min(2f, beamHeight / dustSpeed);
                    dust.Simulate(warmup, false);
                    sparks.Simulate(warmup, false);
                    beamMaterial.SetFloat(PreviewTimeId, previewTime);
                    lastPreviewTick = EditorApplication.timeSinceStartup;
                    EditorApplication.update += TickPreview;
                }
            }

            SceneView.RepaintAll();
        }

        private void TickPreview()
        {
            if (effectsRoot == null || SceneView.lastActiveSceneView == null) return;

            double now = EditorApplication.timeSinceStartup;
            if (now - lastPreviewTick < 1.0 / 30.0) return;

            float delta = Mathf.Min((float)(now - lastPreviewTick), 0.1f);
            lastPreviewTick = now;
            previewTime += delta;
            beamMaterial.SetFloat(PreviewTimeId, previewTime);
            dust.Simulate(delta, false, false, false);
            sparks.Simulate(delta, false, false, false);
            SceneView.RepaintAll();
        }
#endif

        private void TurnOff()
        {
            SetVisibility(0f);
            dust.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
            sparks.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
            effectsRoot.SetActive(false);
        }

        private void SetVisibility(float value)
        {
            visibility = value;
            beamMaterial.SetFloat(VisibilityId, value);
            dustMaterial.SetFloat(OpacityId, value);
            spot.intensity = value * spotIntensity;
            point.intensity = value * pointIntensity;

            float rate = active ? dustDensity * value : 0f;
            var dustEmission = dust.emission;
            var sparkEmission = sparks.emission;
            dustEmission.rateOverTime = rate;
            sparkEmission.rateOverTime = rate * SparkFraction;
        }

        private GameObject CreateEffectObject(string objectName, Transform parent)
        {
            GameObject child;
#if UNITY_EDITOR
            if (isPreview) child = EditorUtility.CreateGameObjectWithHideFlags(objectName, HideFlags.HideAndDontSave);
            else
#endif
                child = new GameObject(objectName);
            child.layer = parent.gameObject.layer;
            child.transform.SetParent(parent, false);
            return child;
        }

        private Light CreateLight(string childName, LightType type, float height, float range)
        {
            Light light = CreateEffectObject(childName, effectsRoot.transform).AddComponent<Light>();
            light.transform.localPosition = Vector3.up * height;
            light.type = type;
            light.color = lightColor;
            light.range = range;
            light.shadows = LightShadows.None;
            return light;
        }

        private Mesh CreateBeamMesh()
        {
            const int segments = 32;
            const float topRadiusFactor = 0.56f;
            var vertices = new Vector3[segments * 2];
            var uv = new Vector2[vertices.Length];
            var triangles = new int[segments * 6];
            for (int i = 0; i < segments; i++)
            {
                float angle = i * (2f * Mathf.PI / segments);
                Vector3 baseVertex = new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * beamRadius;
                int bottom = i * 2;
                int top = bottom + 1;
                vertices[bottom] = baseVertex;
                vertices[top] = baseVertex * topRadiusFactor + Vector3.up * beamHeight;
                uv[top] = Vector2.up;

                int next = (bottom + 2) % vertices.Length;
                int index = i * 6;
                triangles[index] = bottom;
                triangles[index + 1] = top;
                triangles[index + 2] = next;
                triangles[index + 3] = top;
                triangles[index + 4] = next + 1;
                triangles[index + 5] = next;
            }

            var mesh = new Mesh { name = "Lift Light Column", vertices = vertices, uv = uv, triangles = triangles };
            mesh.RecalculateNormals();
            return mesh;
        }

        private ParticleSystem CreateDust(string childName, float minSize, float maxSize, float alpha, int maxParticles)
        {
            ParticleSystem system = CreateEffectObject(childName, effectsRoot.transform).AddComponent<ParticleSystem>();
            var main = system.main;
            main.playOnAwake = false;
            main.loop = true;
            main.simulationSpace = ParticleSystemSimulationSpace.Local;
            main.startSpeed = 0f;
            float travelTime = beamHeight / dustSpeed;
            main.startLifetime = new ParticleSystem.MinMaxCurve(travelTime * 0.4f, travelTime * 0.82f);
            main.startSize = new ParticleSystem.MinMaxCurve(minSize, maxSize);
            main.startColor = new Color(dustColor.r, dustColor.g, dustColor.b, dustColor.a * alpha);
            main.maxParticles = maxParticles;

            var shape = system.shape;
            shape.shapeType = ParticleSystemShapeType.Circle;
            shape.rotation = new Vector3(90f, 0f, 0f);
            shape.radius = beamRadius * 0.76f;
            shape.radiusThickness = 0.45f;

            var velocity = system.velocityOverLifetime;
            velocity.enabled = true;
            velocity.space = ParticleSystemSimulationSpace.Local;
            velocity.y = dustSpeed;
            velocity.radial = -beamRadius * 0.18f / travelTime;

            var noise = system.noise;
            noise.enabled = true;
            noise.strength = 0.28f;
            noise.frequency = 0.65f;
            noise.scrollSpeed = 0.3f;
            noise.quality = ParticleSystemNoiseQuality.Low;

            var color = system.colorOverLifetime;
            color.enabled = true;
            var gradient = new Gradient();
            gradient.SetKeys(
                new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, 0.2f),
                        new GradientAlphaKey(0.72f, 0.62f), new GradientAlphaKey(0f, 1f) });
            color.color = gradient;

            var renderer = system.GetComponent<ParticleSystemRenderer>();
            renderer.renderMode = ParticleSystemRenderMode.Billboard;
            renderer.sharedMaterial = dustMaterial;
            return system;
        }
    }
}
