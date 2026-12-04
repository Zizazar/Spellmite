using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using UnityEngine;
using UnityEngine.Rendering;

namespace Spellmite
{
    [DisallowMultipleComponent]
    public sealed class EnemyAshDeath : MonoBehaviour
    {
        private static readonly int AmountId = Shader.PropertyToID("_DissolveAmount");
        private static readonly int WaveId = Shader.PropertyToID("_DissolveWave");
        private static readonly int WindId = Shader.PropertyToID("_DissolveWind");
        private static readonly int BaseMapId = Shader.PropertyToID("_BaseMap");
        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        private static readonly int AlphaCutoffId = Shader.PropertyToID("_AlphaCutoff");
        private static readonly int PointSampleId = Shader.PropertyToID("_PointSample");

        [SerializeField] private Renderer[] renderers;
        [SerializeField] private Animator animator;
        [SerializeField] private Behaviour[] poseDrivers;
        [SerializeField] private Rigidbody[] ragdollBodies;
        [SerializeField] private Collider[] ragdollColliders;
        [SerializeField] private Material ashMaterial;

        [Header("Dissolve")]
        [SerializeField, Min(0.1f)] private float duration = 2.5f;
        [SerializeField] private Vector3 localDirection = Vector3.down;
        [SerializeField, Range(0.005f, 0.1f)] private float edgeWidth = 0.04f;
        [SerializeField, Min(0f)] private float edgeStretch = 0.09f;
        [SerializeField] private Vector3 worldWind = new(0.85f, 0.15f, 0.4f);

        [Header("Ash")]
        [SerializeField, Min(1)] private int particleCount = 700;
        [SerializeField, Min(0.005f)] private float particleSize = 0.035f;
        [SerializeField, Min(0.1f)] private float particleLifetime = 1.3f;

        private sealed class Surface
        {
            public Renderer Renderer;
            public SkinnedMeshRenderer Skin;
            public MeshFilter Filter;
            public Mesh Original;
            public Mesh DissolveMesh;
            public Mesh Baked;
            public Vector2[] UV;
            public readonly List<Vector3> Vertices = new();
            public readonly List<Vector3> WavePositions = new();
            public readonly List<Sample> Samples = new();
            public readonly MaterialPropertyBlock Block = new();
            public float[] Thresholds;
            public int NextSample;
        }

        private struct Triangle
        {
            public Surface Surface;
            public int A, B, C;
            public float AreaEnd;
            public Material Material;
        }

        private struct Sample
        {
            public int A, B, C;
            public Vector3 Weights;
            public float Threshold;
            public Color32 EncodedUV;
            public ParticleSystem Particles;
        }

        private List<Surface> surfaces;
        private Dictionary<Material, ParticleSystem> ashSystems;
        private System.Random random;

        internal bool TryBegin(Vector3 velocity)
        {
            if (surfaces != null) return true;
            if (ashMaterial == null || renderers == null || ragdollBodies == null || ragdollBodies.Length == 0)
                return false;

            var activeSurfaces = new List<Surface>(renderers.Length);
            foreach (Renderer renderer in renderers)
            {
                if (renderer == null || !renderer.enabled || !renderer.gameObject.activeInHierarchy) continue;
                var skin = renderer as SkinnedMeshRenderer;
                var filter = skin == null ? renderer.GetComponent<MeshFilter>() : null;
                Mesh mesh = skin != null ? skin.sharedMesh : filter != null ? filter.sharedMesh : null;
                if (mesh == null || !mesh.isReadable) return false;

                activeSurfaces.Add(new Surface { Renderer = renderer, Skin = skin, Filter = filter, Original = mesh });
            }
            if (activeSurfaces.Count == 0) return false;

            surfaces = activeSurfaces;
            ashSystems = new Dictionary<Material, ParticleSystem>();
            random = new System.Random(GetInstanceID());
            if (TryGetComponent(out EnemyBrain brain)) brain.enabled = false;
            foreach (var collider in GetComponentsInChildren<Collider>(true)) collider.enabled = false;
            foreach (var driver in poseDrivers) driver.enabled = false;
            if (animator != null) animator.enabled = false;

            Vector3 launch = Vector3.ClampMagnitude(velocity, 5f);
            launch.y = Mathf.Max(launch.y, -1f);
            if (Vector3.ProjectOnPlane(launch, Vector3.up).sqrMagnitude < 0.09f) launch += transform.forward * 0.65f;
            foreach (var body in ragdollBodies)
            {
                if (body.TryGetComponent(out CharacterJoint joint) && joint.connectedBody != null)
                    joint.connectedAnchor = joint.connectedBody.transform.InverseTransformPoint(body.position);
                body.isKinematic = false;
                body.linearVelocity = launch;
            }
            foreach (var collider in ragdollColliders) collider.enabled = true;
            ragdollBodies[0].AddTorque(transform.right * 1.4f, ForceMode.VelocityChange);

            Dissolve(destroyCancellationToken).Forget();
            return true;
        }

        private async UniTask Dissolve(CancellationToken token)
        {
            PrepareSurfaces();

            float start = Time.time;
            float progress;
            do
            {
                await UniTask.Yield(PlayerLoopTiming.PreLateUpdate, token);
                progress = Mathf.Clamp01((Time.time - start) / duration);
                foreach (var surface in surfaces)
                {
                    surface.Block.SetFloat(AmountId, progress);
                    surface.Renderer.SetPropertyBlock(surface.Block);
                    EmitCrossedSamples(surface, progress);
                }
            }
            while (progress < 1f);

            foreach (var surface in surfaces) surface.Renderer.enabled = false;
            foreach (var collider in ragdollColliders) collider.enabled = false;
            foreach (var body in ragdollBodies) body.isKinematic = true;
            foreach (var particles in ashSystems.Values) particles.Stop(false, ParticleSystemStopBehavior.StopEmitting);

            foreach (var particles in ashSystems.Values)
                await UniTask.WaitWhile(() => particles.IsAlive(false), cancellationToken: token);

            Destroy(gameObject);
        }

        private void PrepareSurfaces()
        {
            Vector3 direction = localDirection.sqrMagnitude > 0.0001f ? localDirection.normalized : Vector3.down;
            float min = float.PositiveInfinity;
            float max = float.NegativeInfinity;
            var triangles = new List<Triangle>();
            float totalArea = 0f;

            foreach (var surface in surfaces)
            {
                surface.UV = surface.Original.uv;
                if (surface.Skin != null)
                {
                    surface.Baked = new Mesh { name = "Ash Pose" };
                    surface.Baked.MarkDynamic();
                    surface.Skin.BakeMesh(surface.Baked);
                    surface.Baked.GetVertices(surface.Vertices);
                }
                else surface.Original.GetVertices(surface.Vertices);

                Matrix4x4 toLocal = transform.worldToLocalMatrix * surface.Renderer.transform.localToWorldMatrix;
                foreach (var vertex in surface.Vertices)
                {
                    Vector3 position = toLocal.MultiplyPoint3x4(vertex);
                    surface.WavePositions.Add(position);
                    float projection = Vector3.Dot(position, direction);
                    min = Mathf.Min(min, projection);
                    max = Mathf.Max(max, projection);
                }

                var materials = surface.Renderer.sharedMaterials;
                for (int submesh = 0; submesh < Mathf.Min(materials.Length, surface.Original.subMeshCount); submesh++)
                {
                    if (materials[submesh] == null || surface.Original.GetTopology(submesh) != MeshTopology.Triangles) continue;
                    int[] indices = surface.Original.GetTriangles(submesh);
                    for (int i = 0; i < indices.Length; i += 3)
                    {
                        int a = indices[i], b = indices[i + 1], c = indices[i + 2];
                        Vector3 ab = transform.TransformVector(surface.WavePositions[b] - surface.WavePositions[a]);
                        Vector3 ac = transform.TransformVector(surface.WavePositions[c] - surface.WavePositions[a]);
                        float area = Vector3.Cross(ab, ac).magnitude;
                        if (area <= 0f) continue;
                        totalArea += area;
                        triangles.Add(new Triangle { Surface = surface, A = a, B = b, C = c, AreaEnd = totalArea, Material = materials[submesh] });
                    }
                }
            }

            float range = Mathf.Max(max - min, 0.001f);
            direction /= range;
            float offset = -min / range;
            Vector3 wind = worldWind.normalized * edgeStretch;
            foreach (var surface in surfaces)
            {
                // Copy the bind poses and skin weights, and keep the death-pose coordinates in UV4.
                surface.DissolveMesh = Instantiate(surface.Original);
                surface.DissolveMesh.name = surface.Original.name + " (Ash)";
                surface.DissolveMesh.SetUVs(3, surface.WavePositions);
                if (surface.Skin != null)
                {
                    surface.Skin.sharedMesh = surface.DissolveMesh;
                    surface.Skin.updateWhenOffscreen = true;
                }
                else surface.Filter.sharedMesh = surface.DissolveMesh;

                surface.Thresholds = new float[surface.WavePositions.Count];
                for (int i = 0; i < surface.Thresholds.Length; i++)
                    surface.Thresholds[i] = AshDissolveField.Threshold(surface.WavePositions[i], direction, offset);

                surface.Renderer.GetPropertyBlock(surface.Block);
                surface.Block.SetVector(WaveId, new Vector4(direction.x, direction.y, direction.z, offset));
                surface.Block.SetVector(WindId, new Vector4(wind.x, wind.y, wind.z, edgeWidth));
            }

            // Stratify across the whole visible surface, including different mesh parts and materials.
            int triangleIndex = 0;
            for (int i = 0; i < particleCount && triangles.Count > 0; i++)
            {
                float area = (i + NextFloat()) * totalArea / particleCount;
                while (triangleIndex < triangles.Count - 1 && triangles[triangleIndex].AreaEnd <= area) triangleIndex++;

                Triangle triangle = triangles[triangleIndex];
                Surface surface = triangle.Surface;
                float u = Mathf.Sqrt(NextFloat());
                float v = NextFloat();
                var weights = new Vector3(1f - u, u * (1f - v), u * v);
                Vector3 position = Interpolate(surface.WavePositions, triangle.A, triangle.B, triangle.C, weights);
                Vector2 uv = surface.UV.Length == surface.WavePositions.Count
                    ? surface.UV[triangle.A] * weights.x + surface.UV[triangle.B] * weights.y + surface.UV[triangle.C] * weights.z
                    : Vector2.zero;

                if (!ashSystems.TryGetValue(triangle.Material, out var particles))
                {
                    particles = CreateAshSystem(triangle.Material);
                    ashSystems.Add(triangle.Material, particles);
                }
                surface.Samples.Add(new Sample
                {
                    A = triangle.A, B = triangle.B, C = triangle.C, Weights = weights,
                    Threshold = AshDissolveField.Threshold(position, direction, offset),
                    EncodedUV = EncodeUV(uv, triangle.Material), Particles = particles
                });
            }

            foreach (var surface in surfaces) surface.Samples.Sort((a, b) => a.Threshold.CompareTo(b.Threshold));
        }

        private void EmitCrossedSamples(Surface surface, float progress)
        {
            int next = surface.NextSample;
            if (next >= surface.Samples.Count || surface.Samples[next].Threshold > progress) return;
            if (surface.Skin != null)
            {
                surface.Skin.BakeMesh(surface.Baked);
                surface.Baked.GetVertices(surface.Vertices);
            }

            while (next < surface.Samples.Count && surface.Samples[next].Threshold <= progress)
            {
                Sample sample = surface.Samples[next++];
                Vector3 local = Interpolate(surface.Vertices, sample.A, sample.B, sample.C, sample.Weights);
                float stretch = 0f;
                if (progress < 1f)
                {
                    stretch = AshDissolveField.Displacement(surface.Thresholds[sample.A], progress, edgeWidth) * sample.Weights.x
                        + AshDissolveField.Displacement(surface.Thresholds[sample.B], progress, edgeWidth) * sample.Weights.y
                        + AshDissolveField.Displacement(surface.Thresholds[sample.C], progress, edgeWidth) * sample.Weights.z;
                }

                var emit = new ParticleSystem.EmitParams
                {
                    position = surface.Renderer.transform.TransformPoint(local) + worldWind.normalized * (edgeStretch * stretch),
                    velocity = worldWind * Mathf.Lerp(0.55f, 1.1f, NextFloat())
                        + new Vector3((NextFloat() - 0.5f) * 0.28f, Mathf.Lerp(0.18f, 0.45f, NextFloat()), (NextFloat() - 0.5f) * 0.28f),
                    startColor = sample.EncodedUV,
                    startLifetime = particleLifetime * Mathf.Lerp(0.65f, 1.15f, NextFloat()),
                    startSize = particleSize * Mathf.Lerp(0.45f, 1.55f, NextFloat()),
                    rotation = NextFloat() * 360f
                };
                sample.Particles.Emit(emit, 1);
            }
            surface.NextSample = next;
        }

        private ParticleSystem CreateAshSystem(Material source)
        {
            var ash = new GameObject("Ash Particles");
            ash.SetActive(false);
            ash.layer = gameObject.layer;
            ash.transform.SetParent(transform, false);

            var particles = ash.AddComponent<ParticleSystem>();
            var main = particles.main;
            main.playOnAwake = false;
            main.loop = true;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.cullingMode = ParticleSystemCullingMode.AlwaysSimulate;
            main.scalingMode = ParticleSystemScalingMode.Local;
            main.maxParticles = particleCount;
            main.startSpeed = 0f;
            main.startLifetime = particleLifetime;

            var emission = particles.emission;
            emission.enabled = false;
            var shape = particles.shape;
            shape.enabled = false;
            var noise = particles.noise;
            noise.enabled = true;
            noise.quality = ParticleSystemNoiseQuality.Medium;
            noise.strength = 0.26f;
            noise.frequency = 1.85f;
            noise.scrollSpeed = 0.7f;
            noise.damping = false;

            var renderer = ash.GetComponent<ParticleSystemRenderer>();
            renderer.sharedMaterial = ashMaterial;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.sortMode = ParticleSystemSortMode.Distance;
            renderer.SetActiveVertexStreams(new List<ParticleSystemVertexStream>
            {
                ParticleSystemVertexStream.Position, ParticleSystemVertexStream.Color,
                ParticleSystemVertexStream.UV, ParticleSystemVertexStream.AgePercent
            });
            var block = new MaterialPropertyBlock();
            block.SetTexture(BaseMapId, source.mainTexture != null ? source.mainTexture : Texture2D.whiteTexture);
            block.SetColor(BaseColorId, source.color);
            block.SetFloat(AlphaCutoffId, source.IsKeywordEnabled("_ALPHATEST_ON") ? source.GetFloat("_Cutoff") : 0f);
            block.SetFloat(PointSampleId, source.IsKeywordEnabled("_POINT_FILTER") ? 1f : 0f);
            renderer.SetPropertyBlock(block);

            ash.SetActive(true);
            particles.Play(false);
            return particles;
        }

        private static Color32 EncodeUV(Vector2 uv, Material source)
        {
            uv = Vector2.Scale(uv, source.mainTextureScale) + source.mainTextureOffset;
            Texture texture = source.mainTexture;
            bool point = source.IsKeywordEnabled("_POINT_FILTER");
            int u = Mathf.RoundToInt(WrapUV(uv.x, point || texture == null ? TextureWrapMode.Repeat : texture.wrapModeU) * 65535f);
            int v = Mathf.RoundToInt(WrapUV(uv.y, point || texture == null ? TextureWrapMode.Repeat : texture.wrapModeV) * 65535f);
            return new Color32((byte)(u >> 8), (byte)(u & 255), (byte)(v >> 8), (byte)(v & 255));
        }

        private static float WrapUV(float coordinate, TextureWrapMode mode)
        {
            switch (mode)
            {
                case TextureWrapMode.Repeat: return Mathf.Repeat(coordinate, 1f);
                case TextureWrapMode.Mirror: return Mathf.PingPong(coordinate, 1f);
                case TextureWrapMode.MirrorOnce: return Mathf.Clamp01(Mathf.Abs(coordinate));
                default: return Mathf.Clamp01(coordinate);
            }
        }

        private float NextFloat() => (float)random.NextDouble();

        private static Vector3 Interpolate(List<Vector3> points, int a, int b, int c, Vector3 weights)
            => points[a] * weights.x + points[b] * weights.y + points[c] * weights.z;

        private void OnDestroy()
        {
            if (surfaces == null) return;
            foreach (var surface in surfaces)
            {
                if (surface.Baked != null) Destroy(surface.Baked);
                if (surface.DissolveMesh != null) Destroy(surface.DissolveMesh);
            }
        }
    }
}
