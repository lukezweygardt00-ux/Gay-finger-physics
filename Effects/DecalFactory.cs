using System.Collections.Generic;
using UnityEngine;

namespace RealisticBrawl.Effects
{
    /// <summary>
    /// Generates every texture procedurally at startup (128–256 px alpha masks) and builds shared
    /// quad meshes + materials. Nothing is shipped as an asset, which keeps the DLL tiny.
    /// </summary>
    public static class DecalFactory
    {
        public static Texture2D BloodSplat, BloodDrip, BulletHole, SoleLeft, SoleRight, Bruise;
        public static Material BloodMat, DripMat, HoleMat, FootLMat, FootRMat, BruiseMat, MeterBgMat, MeterFillMat;
        public static Mesh Quad;
        static System.Random _r;

        static float Hash(int x, int y, int seed)
        {
            uint h = (uint)(x * 374761393 + y * 668265263 + seed * 2246822519);
            h = (h ^ (h >> 13)) * 1274126177u;
            return ((h ^ (h >> 16)) & 0xFFFF) / 65535f;
        }

        static float ValueNoise(float x, float y, int seed)
        {
            int xi = Mathf.FloorToInt(x), yi = Mathf.FloorToInt(y);
            float fx = x - xi, fy = y - yi;
            fx = fx * fx * (3 - 2 * fx); fy = fy * fy * (3 - 2 * fy);
            float a = Hash(xi, yi, seed), b = Hash(xi + 1, yi, seed), c = Hash(xi, yi + 1, seed), d = Hash(xi + 1, yi + 1, seed);
            return Mathf.Lerp(Mathf.Lerp(a, b, fx), Mathf.Lerp(c, d, fx), fy);
        }

        static float Fbm(float x, float y, int seed)
        {
            float s = 0, amp = 0.5f;
            for (int o = 0; o < 4; o++) { s += ValueNoise(x, y, seed + o * 31) * amp; x *= 2.03f; y *= 2.03f; amp *= 0.5f; }
            return s;
        }

        static Texture2D NewTex(int size, string name)
        {
            var t = new Texture2D(size, size, TextureFormat.RGBA32, true)
            {
                name = name, wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, anisoLevel = 2,
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
            return t;
        }

        static Texture2D MakeBloodSplat(int size)
        {
            var t = NewTex(size, "rb_blood");
            var px = new Color32[size * size];
            var drops = new List<Vector3>();
            for (int i = 0; i < 18; i++)
            {
                float ang = (float)_r.NextDouble() * 6.283f, dist = 0.18f + (float)_r.NextDouble() * 0.3f;
                drops.Add(new Vector3(0.5f + Mathf.Cos(ang) * dist, 0.5f + Mathf.Sin(ang) * dist, 0.01f + (float)_r.NextDouble() * 0.035f));
            }
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float u = x / (float)size, v = y / (float)size;
                float dx = u - 0.5f, dy = v - 0.5f, r = Mathf.Sqrt(dx * dx + dy * dy);
                float edge = 0.26f + (Fbm(u * 6, v * 6, 7) - 0.5f) * 0.22f;
                float a = Mathf.SmoothStep(0, 1, (edge - r) * 30f);
                foreach (var d in drops)
                {
                    float rr = Vector2.Distance(new Vector2(u, v), new Vector2(d.x, d.y));
                    a = Mathf.Max(a, Mathf.SmoothStep(0, 1, (d.z - rr) * 120f));
                }
                float depth = Mathf.Clamp01(1f - r * 1.6f) * 0.5f + Fbm(u * 14, v * 14, 3) * 0.5f;
                byte rC = (byte)(90 + depth * 60), gC = (byte)(4 + depth * 6), bC = (byte)(6 + depth * 6);
                px[y * size + x] = new Color32(rC, gC, bC, (byte)(Mathf.Clamp01(a) * 235));
            }
            t.SetPixels32(px); t.Apply(true, true);
            return t;
        }

        static Texture2D MakeDrip(int size)
        {
            var t = NewTex(size, "rb_drip");
            var px = new Color32[size * size];
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float u = x / (float)size, v = y / (float)size;
                float w = 0.12f + 0.06f * Mathf.Sin(v * 9f) + (1 - v) * 0.1f;
                float a = Mathf.SmoothStep(0, 1, (w - Mathf.Abs(u - 0.5f)) * 25f) * Mathf.SmoothStep(0, 1, v * 4f);
                float tip = Vector2.Distance(new Vector2(u, v), new Vector2(0.5f, 0.12f));
                a = Mathf.Max(a, Mathf.SmoothStep(0, 1, (0.1f - tip) * 40f));
                px[y * size + x] = new Color32(110, 6, 8, (byte)(a * 220));
            }
            t.SetPixels32(px); t.Apply(true, true);
            return t;
        }

        static Texture2D MakeBulletHole(int size)
        {
            var t = NewTex(size, "rb_hole");
            var px = new Color32[size * size];
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float u = x / (float)size - 0.5f, v = y / (float)size - 0.5f;
                float r = Mathf.Sqrt(u * u + v * v), ang = Mathf.Atan2(v, u);
                float crackR = 0.16f + 0.18f * Mathf.Pow(Mathf.Abs(Mathf.Sin(ang * 5.3f + Fbm(ang * 2, 0, 9) * 3f)), 18f);
                float core = Mathf.SmoothStep(1, 0, (r - 0.055f) * 90f);
                float ring = Mathf.SmoothStep(1, 0, (r - 0.11f) * 40f) * 0.85f;
                float cracks = r < crackR ? Mathf.SmoothStep(0, 1, (crackR - r) * 20f) * 0.55f : 0f;
                float soot = Mathf.SmoothStep(1, 0, (r - 0.3f) * 8f) * 0.35f * Fbm(u * 10, v * 10, 4);
                float a = Mathf.Clamp01(Mathf.Max(core, Mathf.Max(ring, Mathf.Max(cracks, soot))));
                byte c = (byte)(core > 0.5f ? 6 : 28 + (1 - ring) * 30);
                px[y * size + x] = new Color32(c, c, c, (byte)(a * 255));
            }
            t.SetPixels32(px); t.Apply(true, true);
            return t;
        }

        /// Shoe-sole print. +V = toe. Left is a mirror of Right along U (arch on the inside).
        static Texture2D MakeSole(int size, bool left)
        {
            var t = NewTex(size, left ? "rb_sole_l" : "rb_sole_r");
            var px = new Color32[size * size];
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float u = x / (float)size, v = y / (float)size;
                if (left) u = 1f - u;
                // outline: forefoot ellipse + heel ellipse + arch bridge pulled to the outside
                float fore = Sq((u - 0.5f) / 0.3f) + Sq((v - 0.68f) / 0.28f);
                float heel = Sq((u - 0.5f) / 0.22f) + Sq((v - 0.2f) / 0.15f);
                float arch = Sq((u - 0.6f) / 0.14f) + Sq((v - 0.43f) / 0.2f);
                float inside = Mathf.Min(fore, Mathf.Min(heel, arch));
                float a = Mathf.SmoothStep(1, 0, (inside - 1f) * 6f);
                float tread = Mathf.Abs(Mathf.Sin(v * 70f + Mathf.Sin(u * 12f) * 1.5f)) > 0.45f ? 1f : 0.35f;
                float smear = 0.6f + Fbm(u * 8, v * 8, left ? 11 : 12) * 0.6f;
                a *= Mathf.Clamp01(tread * smear);
                px[y * size + x] = new Color32(95, 5, 7, (byte)(Mathf.Clamp01(a) * 230));
            }
            t.SetPixels32(px); t.Apply(true, true);
            return t;
        }

        static Texture2D MakeBruise(int size)
        {
            var t = NewTex(size, "rb_bruise");
            var px = new Color32[size * size];
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float u = x / (float)size - 0.5f, v = y / (float)size - 0.5f;
                float r = Mathf.Sqrt(u * u * 0.6f + v * v * 2.2f);
                float a = Mathf.SmoothStep(1, 0, r * 2.4f) * (0.6f + Fbm(u * 9, v * 9, 21) * 0.6f);
                px[y * size + x] = new Color32(120, 22, 40, (byte)(Mathf.Clamp01(a) * 200));
            }
            t.SetPixels32(px); t.Apply(true, true);
            return t;
        }

        static float Sq(float f) => f * f;

        static Shader FindShader()
        {
            string[] names = { "Universal Render Pipeline/Unlit", "SLZ/Mod2x", "Unlit/Transparent", "Sprites/Default", "UI/Default" };
            foreach (var n in names) { var s = Shader.Find(n); if (s != null) return s; }
            // Quest builds strip unused shaders from Shader.Find: borrow any loaded unlit/transparent one.
            Shader fallback = null;
            foreach (var sh in Resources.FindObjectsOfTypeAll<Shader>())
            {
                if (sh == null) continue;
                string n = sh.name.ToLowerInvariant();
                if (n.Contains("unlit") && (n.Contains("transparent") || n.Contains("universal"))) return sh;
                if (fallback == null && (n.Contains("unlit") || n.Contains("particle"))) fallback = sh;
            }
            return fallback;
        }

        public static Material MakeMat(Texture2D tex, Color tint)
        {
            var m = new Material(FindShader()) { hideFlags = HideFlags.DontUnloadUnusedAsset, renderQueue = 2460 };
            if (tex) { m.mainTexture = tex; if (m.HasProperty("_BaseMap")) m.SetTexture("_BaseMap", tex); }
            m.color = tint;
            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", tint);
            // URP unlit: transparent alpha blend
            if (m.HasProperty("_Surface"))
            {
                m.SetFloat("_Surface", 1f); m.SetFloat("_Blend", 0f);
                m.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
                m.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                m.SetInt("_ZWrite", 0);
                m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            }
            m.enableInstancing = true;
            return m;
        }

        public static bool Built { get; private set; }

        public static void Build()
        {
            if (Built) return;
            _r = new System.Random(1337);
            BloodSplat = MakeBloodSplat(256);
            BloodDrip = MakeDrip(128);
            BulletHole = MakeBulletHole(128);
            SoleLeft = MakeSole(128, true);
            SoleRight = MakeSole(128, false);
            Bruise = MakeBruise(128);

            BloodMat = MakeMat(BloodSplat, Color.white);
            DripMat = MakeMat(BloodDrip, Color.white);
            HoleMat = MakeMat(BulletHole, Color.white);
            FootLMat = MakeMat(SoleLeft, Color.white);
            FootRMat = MakeMat(SoleRight, Color.white);
            BruiseMat = MakeMat(Bruise, Color.white);
            MeterBgMat = MakeMat(null, new Color(0, 0, 0, 0.6f));
            MeterFillMat = MakeMat(null, new Color(0.95f, 0.75f, 0.1f, 0.9f));

            Quad = new Mesh { name = "rb_quad", hideFlags = HideFlags.DontUnloadUnusedAsset };
            Quad.vertices = new[] { new Vector3(-0.5f, -0.5f, 0), new Vector3(0.5f, -0.5f, 0), new Vector3(-0.5f, 0.5f, 0), new Vector3(0.5f, 0.5f, 0) };
            Quad.uv = new[] { new Vector2(0, 0), new Vector2(1, 0), new Vector2(0, 1), new Vector2(1, 1) };
            Quad.triangles = new[] { 0, 2, 1, 2, 3, 1 };
            Quad.normals = new[] { -Vector3.forward, -Vector3.forward, -Vector3.forward, -Vector3.forward };
            Quad.RecalculateBounds();
            Built = true;
        }
    }

    /// <summary>Ring-buffer pool of quad decals. Oldest is recycled once the cap is reached.</summary>
    public class DecalPool
    {
        readonly Transform[] _items;
        readonly MeshRenderer[] _rends;
        readonly Transform _root;
        readonly Material _mat;
        readonly string _name;
        int _next, _active;
        public int Capacity => _items.Length;

        public DecalPool(string name, int capacity, Material mat)
        {
            var root = new GameObject("RB_" + name);
            Object.DontDestroyOnLoad(root);
            _root = root.transform;
            _mat = mat; _name = name;
            _items = new Transform[capacity];
            _rends = new MeshRenderer[capacity];
            for (int i = 0; i < capacity; i++) Create(i);
        }

        void Create(int i)
        {
            var go = new GameObject(_name + i);
            go.transform.SetParent(_root, false);
            go.AddComponent<MeshFilter>().sharedMesh = DecalFactory.Quad;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = _mat;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;
            go.SetActive(false);
            _items[i] = go.transform; _rends[i] = mr;
        }

        public MeshRenderer Renderer(Transform t)
        {
            for (int i = 0; i < _items.Length; i++) if (_items[i] == t) return _rends[i];
            return null;
        }

        /// Places a quad flush to a surface. forwardOnSurface sets the quad's +V (up) direction.
        public Transform Place(Vector3 point, Vector3 normal, Vector3 forwardOnSurface, float sizeX, float sizeY, float offset, Transform parent, int limit = int.MaxValue)
        {
            limit = Mathf.Clamp(limit, 1, _items.Length);
            if (_next >= limit) _next = 0;
            int idx = _next;
            _next = (_next + 1) % limit;
            if (_items[idx] == null) Create(idx);   // parent prop was destroyed with the decal on it
            var t = _items[idx];
            t.SetParent(parent != null ? parent : _root, true);
            t.position = point + normal * offset;
            if (forwardOnSurface.sqrMagnitude < 1e-4f) forwardOnSurface = Vector3.ProjectOnPlane(Random.onUnitSphere, normal);
            // quad faces -Z; LookRotation(-normal) makes it face out of the surface, up = toe direction
            t.rotation = Quaternion.LookRotation(-normal, forwardOnSurface.normalized);
            t.localScale = Vector3.one;
            var ls = t.lossyScale;
            t.localScale = new Vector3(sizeX / Mathf.Max(1e-4f, ls.x), sizeY / Mathf.Max(1e-4f, ls.y), 1f);
            t.gameObject.SetActive(true);
            _active = Mathf.Min(_active + 1, limit);
            return t;
        }

        public void ClearAll()
        {
            foreach (var t in _items)
            {
                if (t == null) continue;
                t.SetParent(_root, false);
                t.gameObject.SetActive(false);
            }
            _next = 0; _active = 0;
        }
    }
}
