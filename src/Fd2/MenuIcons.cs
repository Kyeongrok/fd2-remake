namespace Fd2;

/// <summary>폰 메뉴 줄 왼쪽 아이콘 — 색 네모(둥근 모서리)에 흰 그림. 화면마다 크기가 달라 그림 파일 대신 24×24 좌표의 도형으로 그린다.</summary>
internal static class MenuIcons
{
    private const uint White = 0xFFFFFFFF;

    private static readonly Dictionary<string, (uint Tile, Func<double, double, bool> Shape)> Icons = new()
    {
        ["화면 표시"] = (0xFF2F8FA8, Eye),
        ["설정"] = (0xFF66728F, Gear),
        ["시스템 메뉴"] = (0xFFB84A4A, Flag),
        ["에디트 — 돈 · 경험치 · 아이템"] = (0xFFB9822B, Pencil),
        ["버그 리포트"] = (0xFF4B9258, Bug),
        ["타이틀로"] = (0xFF7A5BB5, House),
        ["게임 진행"] = (0xFFB84A4A, Pad),
        ["속도 · 연출"] = (0xFFB9822B, Bolt),
        ["화면"] = (0xFF2F8FA8, Monitor),
        ["조작 · 소리 · 기타"] = (0xFF4B9258, Speaker),
        ["돌아가기"] = (0xFF66728F, Back),
    };

    private static readonly Dictionary<(string, int), Text.Image> Made = new();

    /// <summary>그 줄의 아이콘(size × size) — 없는 줄이면 null.</summary>
    internal static Text.Image? Get(string row, int size)
    {
        if (size < 1 || !Icons.TryGetValue(row, out var icon)) return null;
        if (Made.TryGetValue((row, size), out var made)) return made;
        const int n = 4;   // 한 점을 4×4 로 나눠 가장자리를 부드럽게
        var px = new uint[size * size];
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                int tile = 0, white = 0;
                for (int k = 0; k < n * n; k++)
                {
                    double u = (x + (k % n + 0.5) / n) / size, v = (y + (k / n + 0.5) / n) / size;
                    if (!Box(u, v, 0, 0, 1, 1, 0.24)) continue;
                    tile++;
                    if (icon.Shape((u - 0.5) * 36 + 12, (v - 0.5) * 36 + 12)) white++;   // 그림은 네모의 2/3
                }
                if (tile == 0) continue;
                uint Mix(int shift) => (((icon.Tile >> shift) & 255) * (uint)(tile - white) + ((White >> shift) & 255) * (uint)white) / (uint)tile;
                px[y * size + x] = (uint)(255 * tile / (n * n)) << 24 | Mix(16) << 16 | Mix(8) << 8 | Mix(0);
            }
        return Made[(row, size)] = new Text.Image(px, size, size);
    }

    // ── 도형 ────────────────────────────────────────────

    private static bool Disc(double x, double y, double cx, double cy, double r) => (x - cx) * (x - cx) + (y - cy) * (y - cy) <= r * r;

    private static bool Oval(double x, double y, double cx, double cy, double rx, double ry) => Disc((x - cx) / rx, (y - cy) / ry, 0, 0, 1);

    /// <summary>둥근 네모(x0,y0)-(x1,y1), 모서리 r.</summary>
    private static bool Box(double x, double y, double x0, double y0, double x1, double y1, double r = 0) =>
        x >= x0 && x <= x1 && y >= y0 && y <= y1 && (r <= 0 || Disc(x, y, Math.Clamp(x, x0 + r, x1 - r), Math.Clamp(y, y0 + r, y1 - r), r));

    /// <summary>끝이 둥근 굵은 선.</summary>
    private static bool Line(double x, double y, double x0, double y0, double x1, double y1, double w)
    {
        double dx = x1 - x0, dy = y1 - y0, t = Math.Clamp(((x - x0) * dx + (y - y0) * dy) / (dx * dx + dy * dy), 0, 1);
        return Disc(x, y, x0 + t * dx, y0 + t * dy, w / 2);
    }

    private static bool Poly(double x, double y, params double[] p)
    {
        bool inside = false;
        for (int i = 0, j = p.Length - 2; i < p.Length; j = i, i += 2)
            if (p[i + 1] > y != p[j + 1] > y && x < (p[j] - p[i]) * (y - p[i + 1]) / (p[j + 1] - p[i + 1]) + p[i]) inside = !inside;
        return inside;
    }

    // ── 그림(24×24) ─────────────────────────────────────

    private static bool Eye(double x, double y) =>
        Disc(x, y, 12, 18.5, 13) && Disc(x, y, 12, 5.5, 13) && !Disc(x, y, 12, 12, 4.6) || Disc(x, y, 12, 12, 2.6);

    private static bool Gear(double x, double y)
    {
        double dx = x - 12, dy = y - 12, a = Math.Atan2(dy, dx), r = Math.Sqrt(dx * dx + dy * dy);
        return r >= 3.6 && r <= (Math.Cos(a * 8) > 0 ? 11 : 8.4);
    }

    private static bool Flag(double x, double y) =>
        Line(x, y, 5, 2.5, 5, 21.5, 2.4) || Poly(x, y, 7.4, 3, 21, 3, 17, 8.5, 21, 14, 7.4, 14);

    private static bool Pencil(double x, double y)
    {
        // 왼쪽 아래로 기운 연필 — 길이 방향 t(촉 0), 너비 방향 s
        double t = (x - 2 - (y - 22)) / Math.Sqrt(2), s = Math.Abs(x - 2 + (y - 22)) / Math.Sqrt(2);
        return t >= 0 && t <= 25.5 && s <= Math.Min(3.6, t * 0.65) && t is not (> 19.2 and < 20.8);
    }

    private static bool Bug(double x, double y)
    {
        double m = 12 + Math.Abs(x - 12);   // 좌우 같은 꼴
        if (Line(m, y, 16, 11, 21, 8, 1.8) || Line(m, y, 17, 14.5, 22, 14.5, 1.8) || Line(m, y, 16, 18, 20.5, 21, 1.8) || Line(m, y, 13.5, 5, 16, 2, 1.6)) return true;
        return Oval(x, y, 12, 6.8, 4, 3.2) && y < 7.6 || Oval(x, y, 12, 14.8, 5.8, 7.4) && y > 9.2 && Math.Abs(x - 12) > 0.7;
    }

    private static bool House(double x, double y) =>
        Poly(x, y, 12, 2, 23, 12, 1, 12) || Box(x, y, 4.5, 11.5, 19.5, 21.5) && !Box(x, y, 9.7, 14.5, 14.3, 22);

    private static bool Pad(double x, double y) =>
        (Box(x, y, 1.5, 6, 22.5, 15, 4.5) || Disc(x, y, 5.5, 14.5, 4) || Disc(x, y, 18.5, 14.5, 4))
        && !Box(x, y, 4.5, 9.7, 10.5, 11.5) && !Box(x, y, 6.6, 7.6, 8.4, 13.6) && !Disc(x, y, 15.2, 12, 1.3) && !Disc(x, y, 18.4, 9.2, 1.3);

    private static bool Bolt(double x, double y) => Poly(x, y, 14, 1, 4, 13.5, 11, 13.5, 9, 23, 20, 9.5, 13, 9.5);

    private static bool Monitor(double x, double y) =>
        Box(x, y, 1.5, 3, 22.5, 17.5, 2) && !Box(x, y, 3.8, 5.3, 20.2, 15.2) || Box(x, y, 10.5, 17, 13.5, 20) || Box(x, y, 7, 19.5, 17, 21.5, 1);

    private static bool Speaker(double x, double y)
    {
        if (Poly(x, y, 2, 8.5, 6.5, 8.5, 12.5, 3, 12.5, 21, 6.5, 15.5, 2, 15.5)) return true;
        double dx = x - 12, r = Math.Sqrt(dx * dx + (y - 12) * (y - 12));
        return dx > 0 && Math.Abs(y - 12) < dx * 1.1 && (r is (> 3.6 and < 5.6) or (> 8 and < 10));
    }

    private static bool Back(double x, double y) =>
        Line(x, y, 4, 12, 20.5, 12, 2.8) || Line(x, y, 4, 12, 11, 5, 2.8) || Line(x, y, 4, 12, 11, 19, 2.8);
}
