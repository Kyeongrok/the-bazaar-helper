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
/// 카드 그림을 %LocalAppData%\BazaarAdvisor\images\&lt;ArtKey&gt;.png 로 저장한다.
/// 게임과 같은 방법으로 읽는다: ArtKey(Addressables 주소) → CardAssetDataSO → cardMaterialReference(Material) → 텍스처.
/// 한 번에 한 장씩, 이미 있는 파일은 건너뛴다. 앱이 원하는 그림(빌드 가이드 아이템 등)은 wanted.txt에 ArtKey로 적어 둔다.
/// </summary>
internal sealed class ArtExporter
{
    // 앱에서 쓰기엔 이 정도면 충분하고, 파일·메모리도 작다.
    private const int MaxSize = 256;

    private readonly string _imageDir;
    private readonly string _wantedPath;
    private readonly Queue<string> _queue = new();
    private readonly HashSet<string> _known = new();
    private readonly Action<string> _log;
    private bool _busy;
    private DateTime _wantedWrite;

    public ArtExporter(string baseDir, Action<string> log)
    {
        _imageDir = Path.Combine(baseDir, "images");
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
            // Addressables는 참조 횟수로 관리되므로 게임이 이미 들고 있는 에셋이어도 안전하게 한 번 더 잡았다 놓을 수 있다.
            var dataHandle = Addressables.LoadAssetAsync<CardAssetDataSO>(artKey);
            var data = await dataHandle.Task;
            try
            {
                if (data == null || data.cardMaterialReference == null || !data.cardMaterialReference.RuntimeKeyIsValid())
                    return;

                var materialHandle = Addressables.LoadAssetAsync<Material>(data.cardMaterialReference.RuntimeKey);
                var material = await materialHandle.Task;
                try
                {
                    var texture = PickArtTexture(material);
                    if (texture != null)
                        Save(texture, PathOf(artKey));
                }
                finally
                {
                    Addressables.Release(materialHandle);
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

    /// <summary>GPU 텍스처는 바로 못 읽으니 RenderTexture로 복사해 읽는다(크기도 이때 줄인다).</summary>
    private static void Save(Texture source, string path)
    {
        var scale = Math.Min(1f, (float)MaxSize / Math.Max(source.width, source.height));
        var w = Math.Max(1, (int)(source.width * scale));
        var h = Math.Max(1, (int)(source.height * scale));

        var rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
        var previous = RenderTexture.active;
        try
        {
            Graphics.Blit(source, rt);
            RenderTexture.active = rt;
            var copy = new Texture2D(w, h, TextureFormat.RGBA32, false);
            copy.ReadPixels(new Rect(0, 0, w, h), 0, 0);
            copy.Apply();
            var png = copy.EncodeToPNG();
            UnityEngine.Object.Destroy(copy);

            var tmp = path + ".tmp";
            File.WriteAllBytes(tmp, png);
            if (File.Exists(path))
                File.Delete(path);
            File.Move(tmp, path);
        }
        finally
        {
            RenderTexture.active = previous;
            RenderTexture.ReleaseTemporary(rt);
        }
    }
}
