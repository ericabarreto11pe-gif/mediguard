using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace MediGuard.EditorTools
{
    /// <summary>
    /// Small editor helpers to build the scene from primitives:
    /// URP materials (created/updated as assets), primitives, groups and 3D labels.
    /// Asset creation is idempotent: running the build again updates existing materials
    /// instead of creating new ones.
    /// </summary>
    public static class MGBuild
    {
        public const string Root = "Assets/MediGuard";
        public const string MatFolder = Root + "/Materials";
        public const string TexFolder = Root + "/Textures";

        private static Font _font;
        private static Material _textMat;

        public static Font LegacyFont =>
            _font != null ? _font : (_font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf"));

        // ------------------------------------------------------------------ Materials

        /// <summary>Creates or updates a URP/Lit material.</summary>
        public static Material Mat(string name, Color color, float smoothness = 0.35f, float metallic = 0f,
                                   Color? emission = null, Texture2D tex = null, Vector2? tiling = null)
        {
            var mat = LoadOrCreate(name, Shader.Find("Universal Render Pipeline/Lit"));
            mat.SetColor("_BaseColor", color);
            mat.SetFloat("_Smoothness", smoothness);
            mat.SetFloat("_Metallic", metallic);
            mat.SetTexture("_BaseMap", tex);
            mat.SetTextureScale("_BaseMap", tiling ?? Vector2.one);

            if (color.a < 0.999f) MakeTransparent(mat);
            else MakeOpaque(mat);

            if (emission.HasValue)
            {
                mat.EnableKeyword("_EMISSION");
                mat.SetColor("_EmissionColor", emission.Value);
                mat.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeEmissive;
            }
            else
            {
                mat.DisableKeyword("_EMISSION");
                mat.SetColor("_EmissionColor", Color.black);
            }
            EditorUtility.SetDirty(mat);
            return mat;
        }

        /// <summary>URP/Unlit material (sky behind the window, screens...).</summary>
        public static Material Unlit(string name, Color color)
        {
            var mat = LoadOrCreate(name, Shader.Find("Universal Render Pipeline/Unlit"));
            mat.SetColor("_BaseColor", color);
            if (color.a < 0.999f) MakeTransparent(mat); else MakeOpaque(mat);
            EditorUtility.SetDirty(mat);
            return mat;
        }

        /// <summary>Shared material for every TextMesh label (see Text3D.shader).</summary>
        public static Material TextMaterial
        {
            get
            {
                if (_textMat != null) return _textMat;
                _textMat = LoadOrCreate("Text3D", Shader.Find("MediGuard/Text3D"));
                _textMat.mainTexture = LegacyFont.material.mainTexture;
                EditorUtility.SetDirty(_textMat);
                return _textMat;
            }
        }

        private static Material LoadOrCreate(string name, Shader shader)
        {
            EnsureFolder(MatFolder);
            string path = $"{MatFolder}/{name}.mat";
            var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat == null)
            {
                mat = new Material(shader);
                AssetDatabase.CreateAsset(mat, path);
            }
            else if (mat.shader != shader)
            {
                mat.shader = shader;
            }
            return mat;
        }

        private static void MakeTransparent(Material mat)
        {
            mat.SetFloat("_Surface", 1f);
            mat.SetFloat("_Blend", 0f);
            mat.SetOverrideTag("RenderType", "Transparent");
            mat.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            mat.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
            mat.SetFloat("_SrcBlendAlpha", (float)BlendMode.One);
            mat.SetFloat("_DstBlendAlpha", (float)BlendMode.OneMinusSrcAlpha);
            mat.SetFloat("_ZWrite", 0f);
            mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            mat.renderQueue = (int)RenderQueue.Transparent;
            mat.SetShaderPassEnabled("DepthOnly", false);
            mat.SetShaderPassEnabled("ShadowCaster", false);
        }

        private static void MakeOpaque(Material mat)
        {
            mat.SetFloat("_Surface", 0f);
            mat.SetOverrideTag("RenderType", "Opaque");
            mat.SetFloat("_SrcBlend", (float)BlendMode.One);
            mat.SetFloat("_DstBlend", (float)BlendMode.Zero);
            mat.SetFloat("_SrcBlendAlpha", (float)BlendMode.One);
            mat.SetFloat("_DstBlendAlpha", (float)BlendMode.Zero);
            mat.SetFloat("_ZWrite", 1f);
            mat.DisableKeyword("_SURFACE_TYPE_TRANSPARENT");
            mat.renderQueue = -1;
            mat.SetShaderPassEnabled("DepthOnly", true);
            mat.SetShaderPassEnabled("ShadowCaster", true);
        }

        // ------------------------------------------------------------------ Textures

        /// <summary>Generates a floor tile texture (hospital vinyl) and saves it as a PNG.</summary>
        public static Texture2D FloorTileTexture()
        {
            EnsureFolder(TexFolder);
            string path = $"{TexFolder}/FloorTile.png";
            if (!File.Exists(path))
            {
                const int size = 256;
                var tex = new Texture2D(size, size, TextureFormat.RGB24, false);
                var rnd = new System.Random(12);
                for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    bool grout = x < 2 || y < 2;
                    float n = (float)rnd.NextDouble() * 0.04f;          // vinyl speckle
                    float v = grout ? 0.72f : 0.88f - n;
                    tex.SetPixel(x, y, new Color(v, v * 0.985f, v * 0.955f));
                }
                tex.Apply();
                File.WriteAllBytes(path, tex.EncodeToPNG());
                Object.DestroyImmediate(tex);
                AssetDatabase.ImportAsset(path);
            }
            return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        }

        // ------------------------------------------------------------------ Objects

        public static Transform Group(string name, Transform parent, Vector3 localPos, Vector3 euler = default)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localEulerAngles = euler;
            return go.transform;
        }

        /// <summary>Creates a primitive. Reminder: Cylinder/Capsule height is 2 x scale.y.</summary>
        public static GameObject Prim(PrimitiveType type, string name, Transform parent, Vector3 localPos,
                                      Vector3 scale, Material mat, Vector3 euler = default,
                                      bool collider = true, bool castShadows = true)
        {
            var go = GameObject.CreatePrimitive(type);
            go.name = name;
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localEulerAngles = euler;
            go.transform.localScale = scale;
            var r = go.GetComponent<Renderer>();
            r.sharedMaterial = mat;
            if (!castShadows) r.shadowCastingMode = ShadowCastingMode.Off;
            if (!collider) Object.DestroyImmediate(go.GetComponent<Collider>());
            return go;
        }

        public static GameObject Box(string name, Transform parent, Vector3 pos, Vector3 size, Material mat,
                                     Vector3 euler = default, bool collider = true)
            => Prim(PrimitiveType.Cube, name, parent, pos, size, mat, euler, collider);

        /// <summary>Vertical cylinder of radius r and height h, centered on pos.</summary>
        public static GameObject Cyl(string name, Transform parent, Vector3 pos, float radius, float height,
                                     Material mat, Vector3 euler = default, bool collider = true)
            => Prim(PrimitiveType.Cylinder, name, parent, pos, new Vector3(radius * 2, height / 2, radius * 2),
                    mat, euler, collider);

        /// <summary>
        /// 3D label. "height" = approximate height of one line of text in meters.
        /// The text is readable from the local -Z side of the object (use euler to orient it).
        /// </summary>
        public static TextMesh Text(string name, Transform parent, string text, Vector3 pos, Vector3 euler,
                                    float height, Color color, TextAnchor anchor = TextAnchor.MiddleCenter,
                                    FontStyle style = FontStyle.Normal)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            go.transform.localEulerAngles = euler;
            // Compensate a possible non-uniform parent scale so the text is not distorted.
            var ls = parent != null ? parent.lossyScale : Vector3.one;
            go.transform.localScale = new Vector3(1f / ls.x, 1f / ls.y, 1f / ls.z);

            var tm = go.AddComponent<TextMesh>();
            tm.font = LegacyFont;
            tm.fontSize = 64;
            tm.characterSize = height * 0.15f;   // calibrated: ~height meters per line
            tm.lineSpacing = 0.9f;
            tm.anchor = anchor;
            tm.alignment = anchor switch
            {
                TextAnchor.UpperLeft or TextAnchor.MiddleLeft or TextAnchor.LowerLeft => TextAlignment.Left,
                TextAnchor.UpperRight or TextAnchor.MiddleRight or TextAnchor.LowerRight => TextAlignment.Right,
                _ => TextAlignment.Center
            };
            tm.fontStyle = style;
            tm.color = color;
            tm.text = text;
            var mr = go.GetComponent<MeshRenderer>();
            mr.sharedMaterial = TextMaterial;
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = false;
            return tm;
        }

        public static void EnsureFolder(string path)
        {
            if (AssetDatabase.IsValidFolder(path)) return;
            string parent = Path.GetDirectoryName(path)!.Replace('\\', '/');
            EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, Path.GetFileName(path));
        }
    }
}
