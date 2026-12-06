using UnityEngine;

namespace MediGuard.Core
{
    /// <summary>
    /// Binds the built-in font texture (LegacyRuntime) to the shared "Text3D" material.
    /// A dynamic font texture is generated at runtime and can be rebuilt when new glyphs
    /// are requested, so it is re-assigned after every rebuild.
    /// One instance per scene is enough.
    /// </summary>
    [ExecuteAlways]
    public class Text3DFontBinder : MonoBehaviour
    {
        [Tooltip("Shared material used by every TextMesh label.")]
        public Material textMaterial;

        private Font _font;

        private void OnEnable()
        {
            _font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            Font.textureRebuilt += OnFontTextureRebuilt;
            Bind();
        }

        private void OnDisable()
        {
            Font.textureRebuilt -= OnFontTextureRebuilt;
        }

        private void OnFontTextureRebuilt(Font f)
        {
            if (f == _font) Bind();
        }

        private void Bind()
        {
            if (textMaterial != null && _font != null && _font.material != null)
                textMaterial.mainTexture = _font.material.mainTexture;
        }
    }
}
