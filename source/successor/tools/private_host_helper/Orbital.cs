using System;
using System.Runtime.Versioning;
using UnityEngine;
using Object = UnityEngine.Object;

namespace EHR.PrivateHost;

[SupportedOSPlatform("windows")]
public sealed partial class PrivateHostPlugin
{
    private sealed partial class ControlDesk
    {
        private Texture2D orbitalTexture;
        private Sprite orbitalSprite;
        private bool orbitalFailed;

        // Share one embedded texture between both entry buttons and the open sheet.
        // A missing graphics API must never prevent the text controls from working.
        private void AddOrbital(Transform parent, float x, float y, float width, float stretch = 1f, int order = 0)
        {
            if (orbitalFailed) return;
            try
            {
                if (!orbitalSprite)
                {
                    using var stream = typeof(PrivateHostPlugin).Assembly.GetManifestResourceStream("Orbital.png");
                    using var bytes = new System.IO.MemoryStream();
                    stream.CopyTo(bytes);
                    orbitalTexture = new Texture2D(2, 2, TextureFormat.RGBA32, true);
                    if (!ImageConversion.LoadImage(orbitalTexture, bytes.ToArray(), true))
                        throw new InvalidOperationException("Invalid logo");
                    int n = orbitalTexture.width;
                    orbitalSprite = Sprite.Create(orbitalTexture, new Rect(0, 0, n, n),
                        new Vector2(.5f, .5f), n, 0, SpriteMeshType.FullRect);
                    events?.LogInfo("Orbital artwork loaded");
                }
                var mark = new GameObject("EHRAI_Orbital");
                // New containers default to the world layer. Match the visible UI text.
                var label = parent.GetComponentInChildren<TMPro.TextMeshPro>(true);
                mark.layer = label ? label.gameObject.layer : parent.gameObject.layer;
                mark.transform.SetParent(parent, false);
                mark.transform.localPosition = new Vector3(x, y, -.18f);
                mark.transform.localScale = new Vector3(width / stretch, width, 1);
                var renderer = mark.AddComponent<SpriteRenderer>();
                renderer.sprite = orbitalSprite;
                // Keep the button art behind any modal opened on top of it.
                renderer.sortingOrder = order;
            }
            catch (Exception error)
            {
                orbitalFailed = true;
                events?.LogWarning("Orbital artwork unavailable: " + error.Message);
            }
        }

        private void ReleaseOrbital()
        {
            if (orbitalSprite) Object.Destroy(orbitalSprite);
            if (orbitalTexture) Object.Destroy(orbitalTexture);
            orbitalSprite = null;
            orbitalTexture = null;
        }
    }
}
