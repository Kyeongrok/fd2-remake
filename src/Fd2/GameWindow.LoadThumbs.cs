using Fd2.Data;

namespace Fd2;

/// <summary>불러오기 카드 왼쪽의 작은 그림(w-204) — 마을에서 이어질 기록이면 그 마을 그림, 싸움이면 그 전장 지도.</summary>
internal sealed partial class GameWindow
{
    /// <summary>(마을인가, 마을 꼴 · 장면 번호, 높이) → 그림. 못 만들면 null.</summary>
    private readonly Dictionary<(bool Town, int Id, int H), Text.Image?> _loadThumbs = new();

    /// <summary>이번 화면에서 새로 만들었나 — 전장 하나 읽기가 느려 한 화면에 하나씩만 만든다(목록이 멈칫하지 않게).</summary>
    private bool _loadThumbMade;

    /// <summary>그림 폭 — 마을 그림(320x200)과 같은 8:5.</summary>
    private static int LoadThumbW(int h) => h * 8 / 5;

    /// <summary>그 기록의 그림 — 아직 못 만들었으면 null(다음 화면에 만든다). 마을이 있나는 <see cref="ContinueFrom"/> 과 같게 본다.</summary>
    private Text.Image? LoadThumb(Campaign c, int h)
    {
        int scene = c.Battle?.Scene ?? c.NextScene;
        var shop = c.Battle == null ? _tables?.ShopFor(scene) : null;   // 마을이 없는 장이면 null — 전장 그림
        var key = (shop != null, shop?.Town ?? scene, h);
        if (_loadThumbs.TryGetValue(key, out var got)) return got;
        if (_loadThumbMade || h < 8) return null;
        _loadThumbMade = true;
        if (_loadThumbs.Count > 100) _loadThumbs.Clear();   // 창 크기를 여러 번 바꿨다
        try { got = shop != null ? TownThumb(shop.Town, h) : FieldThumb(scene, h); }
        catch (Exception e) when (e is IOException or IndexOutOfRangeException or ArgumentException) { got = null; }
        return _loadThumbs[key] = got;
    }

    private Text.Image? TownThumb(int kind, int h)
    {
        if (TownPicture(kind) is not { } px) return null;
        const int W = 312, H = 192;   // 원작이 보이는 만큼만
        return Shrink(W, H, h, (x, y, _, _) => px[y * AfmPlayer.Width + x]);
    }

    /// <summary>전장 지도 전체(가운데) — 타일의 빈 점은 밑그림이 비친다.</summary>
    private Text.Image FieldThumb(int scene, int h)
    {
        var map = new Scene(_dir, scene, _pal, _icons, new List<byte[]>());
        var back = Backdrop.For(_dir, scene, _pal);
        return Shrink(map.Width * T, map.Height * T, h, (x, y, u, v) =>
        {
            uint c = map.TileAt(x / T, y / T)[y % T * T + x % T];
            return c != 0 || back == null ? c : back.Px[(int)(v * back.H) * back.W + (int)(u * back.W)];
        });
    }

    /// <summary>W x H 그림에서 가운데 8:5 만큼을 높이 h 로 줄인다 — 점마다 4x4 군데를 섞는다. at(원본 x, y, 그림 안 비율 u, v).</summary>
    private static Text.Image Shrink(int W, int H, int h, Func<int, int, double, double, uint> at)
    {
        int w = LoadThumbW(h);
        double scale = Math.Min(W / (double)w, H / (double)h), x0 = (W - w * scale) / 2, y0 = (H - h * scale) / 2;
        const int N = 4;
        var px = new uint[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                uint r = 0, g = 0, b = 0;
                for (int k = 0; k < N * N; k++)
                {
                    double fx = x + (k % N + 0.5) / N, fy = y + (k / N + 0.5) / N;
                    uint c = at(Math.Clamp((int)(x0 + fx * scale), 0, W - 1), Math.Clamp((int)(y0 + fy * scale), 0, H - 1), fx / w, fy / h);
                    r += c >> 16 & 255; g += c >> 8 & 255; b += c & 255;
                }
                px[y * w + x] = 0xFF000000 | r / (N * N) << 16 | g / (N * N) << 8 | b / (N * N);
            }
        return new Text.Image(px, w, h);
    }
}
