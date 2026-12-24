using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using TheBazaar.Assets.Scripts.ScriptableObjectsScripts;
using UnityEngine;
using UnityEngine.AddressableAssets;

namespace BazaarAdvisor.Plugin;

/// <summary>
/// 카드 그림을 %LocalAppData%\BazaarAdvisor\cards\&lt;ArtKey&gt;.png 로 저장한다.
/// 게임과 같은 방법으로 읽는다: ArtKey(Addressables 주소) → CardAssetDataSO → cardMaterialReference(Material) → 텍스처.
/// 한 번에 한 장씩, 이미 있는 파일은 건너뛴다. 앱이 원하는 그림(빌드 가이드 아이템 등)은 wanted.txt에 ArtKey로 적어 둔다.
/// </summary>
internal sealed class ArtExporter
{
    // 배치 칸에서 작은 카드는 정사각 그림의 가운데를 세로로 길게 잘라 크게 보이므로 512 로 뽑는다(256 은 흐릿했다).
    private const int MaxSize = 512;

    /// <summary>그림 폴더. 합성 방식이 바뀌어 옛 그림(images)과 섞이지 않게 새 폴더를 쓴다. 앱의 ImageStore와 맞춘다.</summary>
    public const string ImageFolder = "cards2";

    private readonly string _imageDir;
    private readonly string _wantedPath;
    private readonly Queue<string> _queue = new();
    private readonly HashSet<string> _known = new();
    private readonly Action<string> _log;
    private bool _busy;
    private DateTime _wantedWrite;

    public ArtExporter(string baseDir, Action<string> log)
    {
        _imageDir = Path.Combine(baseDir, ImageFolder);
        _wantedPath = Path.Combine(baseDir, "wanted.txt");
        _log = log;
        Directory.CreateDirectory(_imageDir);
    }

    /// <summary>상태에 나온 카드의 ArtKey를 받는다(이미 받았거나 파일이 있으면 무시).</summary>
    public void Request(string? artKey)
    {
        if (string.IsNullOrEmpty(artKey) || artKey == "Invalid" || artKey!.EndsWith(".mat") || !_known.Add(artKey))
            return;
        if (File.Exists(PathOf(artKey)))
            return;
        _queue.Enqueue(artKey);
    }

    /// <summary>매 Update마다 부른다. 앱이 적어 둔 wanted.txt를 읽고, 큐에서 한 장씩 처리한다.</summary>
    public void Tick()
    {
        ReadWanted();
        if (_busy || _queue.Count == 0)
            return;
        _busy = true;
        _ = ExportAsync(_queue.Dequeue());
    }

    private void ReadWanted()
    {
        try
        {
            if (!File.Exists(_wantedPath))
                return;
            var write = File.GetLastWriteTimeUtc(_wantedPath);
            if (write == _wantedWrite)
                return;
            _wantedWrite = write;
            foreach (var line in File.ReadAllLines(_wantedPath))
                Request(line.Trim());
        }
        catch (IOException)
        {
            // 앱이 쓰는 중이면 다음에 다시 읽는다.
            _wantedWrite = default;
        }
    }

    private string PathOf(string artKey) => Path.Combine(_imageDir, artKey + ".png");

    private async Task ExportAsync(string artKey)
    {
        try
        {
            // 스킬의 ArtKey 는 CardAssetDataSO 가 아니라 텍스처 주소다(Icon_Skill_Gunner.png). 게임(SkillController.Setup)처럼 바로 읽는다.
            // 전엔 이걸 몰라 스킬 603개의 그림이 한 장도 없었다(사용자 "이거 스킬 이미지좀 나오게 못하나").
            if (artKey.StartsWith("Icon_", StringComparison.Ordinal))
            {
                var iconHandle = Addressables.LoadAssetAsync<Texture>(artKey);
                try
                {
                    if (await iconHandle.Task is { } icon && icon != null)
                        SaveIcon(icon, PathOf(artKey));
                }
                finally
                {
                    Addressables.Release(iconHandle);
                }
                return;
            }
            // Addressables는 참조 횟수로 관리되므로 게임이 이미 들고 있는 에셋이어도 안전하게 한 번 더 잡았다 놓을 수 있다.
            // 아이템·스킬은 CardAssetDataSO, 이벤트·상인·전투 조우는 EncounterAssetDataSO다. 종류를 모르니 ScriptableObject로 받아 나눈다.
            var dataHandle = Addressables.LoadAssetAsync<ScriptableObject>(artKey);
            var data = await dataHandle.Task;
            try
            {
                if (data is CardAssetDataSO card && card.cardMaterialReference != null && card.cardMaterialReference.RuntimeKeyIsValid())
                {
                    var materialHandle = Addressables.LoadAssetAsync<Material>(card.cardMaterialReference.RuntimeKey);
                    var material = await materialHandle.Task;
                    try
                    {
                        var texture = PickArtTexture(material);
                        if (texture != null)
                            Save(material!, texture, PathOf(artKey));
                    }
                    finally
                    {
                        Addressables.Release(materialHandle);
                    }
                }
                else if (data is EncounterAssetDataSO encounter && encounter.portraitTextureReference is Sprite sprite &&
                         sprite != null && sprite.texture != null)
                {
                    SaveSprite(sprite, PathOf(artKey));
                }
            }
            finally
            {
                Addressables.Release(dataHandle);
            }
        }
        catch (Exception ex)
        {
            _log($"art export failed for {artKey}: {ex.Message}");
        }
        finally
        {
            _busy = false;
        }
    }

    /// <summary>카드 머티리얼에서 가장 큰 텍스처를 카드 그림으로 본다(마스크·노이즈 텍스처는 작다).</summary>
    private static Texture? PickArtTexture(Material? material)
    {
        if (material == null)
            return null;
        return material.GetTexturePropertyNames()
            .Select(material.GetTexture)
            .Where(t => t != null)
            .OrderByDescending(t => t.width * t.height)
            .FirstOrDefault();
    }

    /// <summary>
    /// 카드 그림은 배경·인물·앞쪽 장식 같은 여러 텍스처를 카드 셰이더가 겹쳐 그린 것이다.
    /// 그래서 머티리얼 자체로 사각형을 한 번 그려(게임과 같은 셰이더로 합성) 저장한다.
    /// 그렇게 그린 결과가 거의 투명하면(셰이더가 메시 정보를 더 원하는 경우) 가장 큰 텍스처 한 장으로 대신한다.
    /// </summary>
    /// <summary>조우 초상화(Sprite)를 저장한다. 아틀라스에 들어 있을 수 있어 Sprite 영역만 잘라 그린다.</summary>
    private static void SaveSprite(Sprite sprite, string path)
    {
        var texture = sprite.texture;
        var rect = sprite.textureRect;
        var scale = Math.Min(1f, (float)MaxSize / Math.Max(rect.width, rect.height));
        var w = Math.Max(1, (int)(rect.width * scale));
        var h = Math.Max(1, (int)(rect.height * scale));
        var uvScale = new Vector2(rect.width / texture.width, rect.height / texture.height);
        var uvOffset = new Vector2(rect.x / texture.width, rect.y / texture.height);
        var png = Render(w, h, rt => Graphics.Blit(texture, rt, uvScale, uvOffset), requireOpaque: false);
        if (png is null)
            return;
        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, png);
        if (File.Exists(path))
            File.Delete(path);
        File.Move(tmp, path);
    }

    /// <summary>스킬 아이콘(둥근 그림이라 가장자리가 투명할 수 있다). 작게 쓰이므로 256px 까지만.</summary>
    private static void SaveIcon(Texture icon, string path)
    {
        var scale = Math.Min(1f, 256f / Math.Max(icon.width, icon.height));
        var png = Render(Math.Max(1, (int)(icon.width * scale)), Math.Max(1, (int)(icon.height * scale)), rt => Graphics.Blit(icon, rt), requireOpaque: false);
        if (png is null)
            return;
        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, png);
        if (File.Exists(path))
            File.Delete(path);
        File.Move(tmp, path);
    }

    private static void Save(Material material, Texture largest, string path)
    {
        var scale = Math.Min(1f, (float)MaxSize / Math.Max(largest.width, largest.height));
        var w = Math.Max(1, (int)(largest.width * scale));
        var h = Math.Max(1, (int)(largest.height * scale));

        var png = Render(w, h, rt => DrawWithMaterial(material, rt));
        if (png is null)
            png = Render(w, h, rt => Graphics.Blit(largest, rt), requireOpaque: false);
        if (png is null)
            return;

        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, png);
        if (File.Exists(path))
            File.Delete(path);
        File.Move(tmp, path);
    }

    /// <summary>머티리얼의 0번 패스로 화면 가득 사각형(UV 0~1)을 그린다. 머티리얼의 텍스처는 그대로 쓴다.</summary>
    private static void DrawWithMaterial(Material material, RenderTexture rt)
    {
        GL.Clear(true, true, new Color(0, 0, 0, 0));
        if (!material.SetPass(0))
            return;
        GL.PushMatrix();
        GL.LoadOrtho();
        GL.Begin(GL.QUADS);
        GL.TexCoord2(0, 0); GL.Vertex3(0, 0, 0);
        GL.TexCoord2(0, 1); GL.Vertex3(0, 1, 0);
        GL.TexCoord2(1, 1); GL.Vertex3(1, 1, 0);
        GL.TexCoord2(1, 0); GL.Vertex3(1, 0, 0);
        GL.End();
        GL.PopMatrix();
    }

    /// <summary>RenderTexture에 그리게 하고 PNG로 읽는다. requireOpaque면 절반 넘게 투명할 때 null(합성 실패로 본다).</summary>
    private static byte[]? Render(int w, int h, Action<RenderTexture> draw, bool requireOpaque = true)
    {
        var rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
        var previous = RenderTexture.active;
        try
        {
            RenderTexture.active = rt;
            draw(rt);
            RenderTexture.active = rt;
            var copy = new Texture2D(w, h, TextureFormat.RGBA32, false);
            copy.ReadPixels(new Rect(0, 0, w, h), 0, 0);
            copy.Apply();
            var opaque = requireOpaque ? copy.GetPixels32().Count(p => p.a > 200) : w * h;
            var png = opaque > w * h / 2 ? copy.EncodeToPNG() : null;
            UnityEngine.Object.Destroy(copy);
            return png;
        }
        finally
        {
            RenderTexture.active = previous;
            RenderTexture.ReleaseTemporary(rt);
        }
    }
}
