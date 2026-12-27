using Fd2.Data;
using Fd2.Native;

namespace Fd2;

/// <summary>
/// 장 사이 마을(sub_26152) — 이기면 바로 들어온다(사용자 요청 — 예전엔 이긴 뒤 메뉴의 「마을」), 출구는 다음 장으로. 다음 장면 n17 앞에 마을이 있으면(byte_523E7[n17] = 0) 그 마을 기록 sub_4E809(n17)의
/// 무기점 · 도구점에서 사고팔고, 교회에서 부활 · 전직하고, 주점에서 동료 보기 · 기록 · 불러오기 · 전장 이탈을 한다. 원작의 건물 그림 · 걷기 없이 메뉴로만.
/// 첫 메뉴 줄은 원작 건물 차례(n5 0 주점 · 1 무기점 · 2 출구 · 3 도구점 · 4 교회) — 기록 +1 건물 줄에서 +2 키(Shift · Ctrl · Alt + F1~F10)를 누르면 비밀상점(n5 = 5)이 열린다.
/// 고친 것은 동료 표(<see cref="Campaign.Party"/>)와 돈에 바로 들어가, 그 뒤 기록하면 그대로 남는다.
/// </summary>
internal sealed partial class GameWindow
{
    private Town? _town;

    /// <summary>마을 메뉴에서 물릴 곳(Esc · 오른쪽 단추).</summary>
    private Action? _townBack;

    /// <summary>한 쪽에 보일 사람 수 — 동료가 많으면 쪽을 넘긴다.</summary>
    private const int TownPage = 10;

    /// <summary>첫 메뉴가 떠 있나 — 비밀상점 열쇠는 이때만 받는다.</summary>
    private bool _townTop;

    /// <summary>지금 상점 — 1 무기점 · 3 도구점 · 5 비밀상점(원작 n5).</summary>
    private int _shopAt = 1;

    /// <summary>마을 곡(sub_2670E · sub_26152 의 sub_25977) — 마을 10 · 주점 13 · 무기점 · 비밀상점 14 · 도구점 15 · 교회 11.</summary>
    private const int MusicTown = 10, MusicTavern = 13, MusicWeapons = 14, MusicTools = 15, MusicChurch = 11;

    private bool HasTown => _campaign is { } c && _tables?.HasTown(c.NextScene) == true;

    private void BeginTownMenu(Action? back)
    {
        _stage = MenuStage.Town;
        _townTop = false;
        _menuFace = -1;
        _menu.Clear();
        _menuFaces.Clear();
        _menuWho = null;
        _menuGlyphs.Clear(); _menuIcons.Clear();
        _townBack = back;
        _townButtons = false;
        _menuAsk = false;
        _sellQty = null;
        _sellCatTo = null;
        _menuIcons.Clear();
        _shopTab = -1;
        _shopTabRects.Clear();
        if (_campaign is { } c) _battle.Gold = c.Gold;
    }

    /// <summary>건물 안 첫 메뉴를 원작 네 단추로 — 줄 넷(단추 차례), 주인 말 줄.</summary>
    private void TownButtons(int greeting)
    {
        _townButtons = true;
        _townGreeting = greeting;
        _menuIndex = 0;
        _bs = BattleState.Menu;
    }


    /// <summary>건물 안 목록 위에 보일 사람 얼굴(그림 번호) — -1 이면 없음. 목록이 그 사람 것일 때(사용자 요청).</summary>
    private int _menuFace = -1;

    /// <summary>동료를 고르는 목록(장비 · 팔기 · 전직 · 부활 …)의 줄 앞에 보일 얼굴 — 메뉴 줄 번호 → 그림 번호(사용자 요청).</summary>
    private readonly Dictionary<int, int> _menuFaces = new();

    private readonly Dictionary<(int, int), Text.Image?> _faceImages = new();

    /// <summary>메뉴 줄 i 의 얼굴을 높이 h 의 글 그림 꼴로 — 오른쪽에 여백 조금. 얼굴이 없는 줄이면 null.</summary>
    private Text.Image? MenuFaceImage(int i, int h)
    {
        if (_stage != MenuStage.Town || h < 1 || !_menuFaces.TryGetValue(i, out int face)) return null;
        if (_faceImages.TryGetValue((face, h), out var got)) return got;
        if (Face(face) is not { Count: > 0 } f) return _faceImages[(face, h)] = null;
        var (src, sw, sh) = f[0];
        int dw = Math.Max(1, sw * h / sh), w = dw + Math.Max(6, h / 8);
        var px = new uint[w * h];
        const int N = 4;   // 점마다 4x4 군데를 섞는다 — 정수 배가 아니어도 얼굴이 들쭉날쭉하지 않게
        for (int y = 0; y < h; y++)
            for (int x = 0; x < dw; x++)
            {
                int n = 0, r = 0, g = 0, b = 0;
                for (int k = 0; k < N * N; k++)
                {
                    uint p = src[(y * N + k / N) * sh / (h * N) * sw + (x * N + k % N) * sw / (dw * N)];
                    if (p >> 24 == 0) continue;
                    n++; r += (int)(p >> 16 & 255); g += (int)(p >> 8 & 255); b += (int)(p & 255);
                }
                if (n > 0) px[y * w + x] = (uint)(255 * n / (N * N)) << 24 | (uint)(r / n) << 16 | (uint)(g / n) << 8 | (uint)(b / n);
            }
        return _faceImages[(face, h)] = new Text.Image(px, w, h);
    }

    /// <summary>목록 주인(<see cref="_menuFace"/>)의 지금 능력 — 세로 화면에서 얼굴 오른쪽에 보인다(사용자 요청).</summary>
    private Unit? _menuWho;

    private Unit? MemberOf(byte[] r) => PartyMembers().FirstOrDefault(m => m.NameId == HeroRecord.Id(r));

    /// <summary>목록 주인의 직업 · 레벨 · HP · MP · 능력을 높이 h 안에 네 줄로 — 폭을 넘으면 글을 줄인다.</summary>
    private void DrawMenuWho(Unit u, int x, int y, int maxW, int h)
    {
        int size = Math.Max(12, h / 5);
        List<Text.Image> rows;
        do
        {
            Text.Image One(string label, string v) => HJoin(Text.Render(label + " ", size, 0xFFA8B0D0, bold: false), Text.Render(v + "   ", size, 0xFFFFFFFF, bold: false));
            rows =
            [
                HJoin(Text.Render(GameNames.Class(u.Class) + "   ", size, 0xFFFFE070, bold: false), One("Lv", $"{u.Level}")),
                HJoin(One("HP", $"{Math.Max(0, u.Hp)}/{u.MaxHp}"), u.MaxMp > 0 ? One("MP", $"{u.Mp}/{u.MaxMp}") : null),
                HJoin(One("공격", $"{u.Atk}"), One("방어", $"{u.Def}"), One("명중", $"{u.Hit}")),
                HJoin(One("회피", $"{u.Evade}"), One("속도", $"{u.Speed}"), One("이동", $"{u.Move}")),
            ];
        } while (rows.Max(r => r.W) > maxW && (size -= 2) >= 12);
        for (int i = 0; i < rows.Count; i++) DrawText(rows[i], x, y + h * i / rows.Count + (h / rows.Count - rows[i].H) / 2);
    }

    private int FaceOfRecord(byte[] r) => CharacterNames.SpriteOf(r[7], _icons.RoyalsMoved);

    private void EndTownMenu(int row)
    {
        _menuIndex = Math.Clamp(row, 0, _menu.Count - 1);
        _bs = BattleState.Menu;
    }

    private void TownBanner(string text, Action after, int name = -1)
    {
        SweepRecords();   // 사거나 벗은 물건을 공통 가방으로(w-114) — 알림 뒤 목록은 새로 읽는다
        _menuGlyphs.Clear(); _menuIcons.Clear();
        ShowBanner(text, after, 1.0);
        _bannerName = name;
    }

    /// <summary>목록 제목 — 소지금은 한 번만(사용자 요청): 폰 세로는 위 띠에 있으니 빼고, 띠가 없는 화면에서만 앞에 붙인다.</summary>
    private string GoldLine(string what) => TouchUi && _clientW < _clientH ? what : $"소지금 {_campaign?.Gold ?? 0}원 — {what}";

    /// <summary>사고판 알림 끝의 소지금 — 폰 세로는 위 띠에 있으니 뺀다.</summary>
    private string GoldTail => TouchUi && _clientW < _clientH ? "" : $" — 소지금 {_campaign?.Gold ?? 0}원";

    /// <summary>마을 첫 메뉴 — 원작 건물 차례(주점 · 무기점 · 출구 · 도구점 · 교회), 이 마을에 있으면 비밀상점도(열쇠 없이 커서로, 사용자 요청). row = 건물 n5.</summary>
    private void OpenTownMenu() => OpenTownMenu(-1);

    private void OpenTownMenu(int building)
    {
        _partyGear = false;
        if (_campaign is not { } c || _tables?.ShopFor(c.NextScene) is not { } shop) { OpenOverMenu(); return; }
        _enemyPhase = false;   // 적 차례에 끝난 싸움(지고 기록 부르기 · 반격으로 이기기) 뒤 마을에서 ESC · 메뉴 · 파티 단추가 안 보였다(버그 리포트 #28)
        c.DropEarlyJoiners();
        SweepRecords();
        _town = new Town(c, _battle);
        _townGreeting = -1;   // 건물에 새로 들어가면 들어오는 말부터
        SetMusic(MusicTown);
        BeginTownMenu(() => { });   // 첫 메뉴에서 Esc 는 그대로 — 나가는 것은 출구로
        _menu.Add((GoldLine($"{ChapterName(c.NextScene)} 앞 마을"), () => { }, default));
        _menu.Add(("주점 — 동료 보기 · 기록 · 불러오기", OpenTavern, default));
        _menu.Add(("무기점 — 사기 · 팔기", () => OpenShopMenu(shop, 1), default));
        _menu.Add(($"출구 — 다음 장으로({ChapterName(c.NextScene)})", AskLeaveTown, default));
        _menu.Add(("도구점 — 사기 · 팔기", () => OpenShopMenu(shop, 3), default));
        _menu.Add(("교회 — 부활 · 전직", OpenChurchMenu, default));
        if (shop.Secret.Length > 0) _menu.Add(("??? — 비밀상점", () => OpenShopMenu(shop, 5), default));
        EndTownMenu(building < 0 ? (_shopAt == 5 && shop.Secret.Length > 0 ? 6 : 1) : building + 1);
        _townTop = true;
    }

    /// <summary>출구(sub_2670E) — 원작 글 513 으로 묻고(sub_19953), 예면 다음 장으로, 아니오면 출구 앞으로.</summary>
    private void AskLeaveTown()
    {
        _townTop = false;
        AskBox(513, -1, LeaveTown, () => OpenTownMenu(2));
    }

    private void LeaveTown()
    {
        _menuGlyphs.Clear(); _menuIcons.Clear();
        _townBack = null;
        _townTop = false;
        _shopAt = 1;
        _town = null;
        PlayCampaign();   // 원작처럼 마을 출구는 다음 장으로
    }

    /// <summary>
    /// 비밀상점 열쇠(sub_26152) — 첫 메뉴에서 기록 +1 건물 줄을 고른 채 +2 스캔코드 키를 누르면 커서가 「???」 줄로(줄은 늘 열려 있다).
    /// 스캔코드 = Shift+F 0x54 · Ctrl+F 0x5E · Alt+F 0x68 + (F 번호 − 1). 받았으면 참.
    /// </summary>
    private bool TownSecretKey(int vk)
    {
        if (!_townTop || _stage != MenuStage.Town || _bs != BattleState.Menu || vk < Win32.VK_F1 || vk > Win32.VK_F1 + 9) return false;
        if (_campaign is not { } c || _tables?.ShopFor(c.NextScene) is not { } shop || shop.Secret.Length == 0) return false;
        int scan = _keys.Contains(Win32.VK_MENU) ? 0x68 : _keys.Contains(Win32.VK_CONTROL) ? 0x5E : _keys.Contains(Win32.VK_SHIFT) ? 0x54 : -1;
        if (scan < 0) return false;
        if (scan + vk - Win32.VK_F1 != shop.SecretKey || _menuIndex - 1 != shop.SecretAt) return true;   // 틀린 열쇠 — 아무 일도 없다(도움말 · 단축키로 새지 않게)
        _shopAt = 5;
        PlaySfx(Sound.UiBank, 5);
        OpenTownMenu(5);
        return true;
    }

    // ── 상점 ───────────────────────────────────────────────────────────────

    /// <summary>상점 이름 · 물건 — 1 무기점(+3, 12칸) · 3 도구점(+15) · 5 비밀상점(+23, 8칸), sub_26A0D.</summary>
    private static (string Name, int[] Goods) ShopGoods(ShopInfo shop, int at) => at switch
    {
        1 => ("무기점", shop.Weapons),
        3 => ("도구점", shop.Tools),
        _ => ("비밀상점", shop.Secret),
    };

    private void OpenShopMenu(ShopInfo shop) => OpenShopMenu(shop, _shopAt, back: true);

    private static readonly string[] ShopTabs = ["사기", "팔기", "정보", "장비"];

    /// <summary>폰 세로 상점 목록 위 탭 — 지금 쪽(0 사기 · 1 팔기), 상점 목록이 아니면 -1. 칸은 그릴 때 채운다.</summary>
    private int _shopTab = -1;
    private ShopInfo? _tabShop;
    private readonly List<(int X, int Y, int W, int H)> _shopTabRects = new();

    /// <summary>상점 탭을 눌렀다 — 네 단추와 같은 곳으로 간다.</summary>
    private bool ShopTabTap(int x, int y)
    {
        if (_clientW >= _clientH) return false;
        int c = _sellCatTo == null ? -1 : _sellCatRects.FindIndex(r => x >= r.X && y >= r.Y && x < r.X + r.W && y < r.Y + r.H);
        if (c >= 0) { _sellCatTo!(c); return true; }   // 팔기 장비품 · 소모품 탭(w-186)
        if (_shopTab < 0 || _tabShop is not { } shop) return false;
        int k = _shopTabRects.FindIndex(r => x >= r.X && y >= r.Y && x < r.X + r.W && y < r.Y + r.H);
        if (k < 0) return false;
        if (k == _shopTab) return true;
        var goods = ShopGoods(shop, _shopAt).Goods;
        if (k == 0 && goods.Length > 0) OpenBuy(shop, goods, 0);
        else if (k == 1) OpenSellWho(shop, 0);
        else if (k == 2) OpenParty();
        else if (k == 3) OpenGiveFrom(0);
        return true;
    }

    /// <summary>상점(sub_279BC) — 원작 네 단추: 사기 · 팔기 · 정보 · 장비. Esc 로 마을.</summary>
    private void OpenShopMenu(ShopInfo shop, int at, bool back = false)
    {
        _partyGear = false;
        _shopAt = at;
        SetMusic(at == 3 ? MusicTools : MusicWeapons);
        var (name, goods) = ShopGoods(shop, at);
        BeginTownMenu(() => OpenTownMenu(at));
        _menu.Add(("사기", () => { if (goods.Length > 0) OpenBuy(shop, goods, 0); else TownBanner("팔 물건이 없습니다", () => OpenShopMenu(shop)); }, default));
        _menu.Add(("팔기", () => OpenSellWho(shop, 0), default));
        _menu.Add(("정보", OpenParty, default));   // 원작 sub_28EFE 동료 상태 — 파티 창으로(사용자 요청)
        _menu.Add(("장비", () => OpenGiveFrom(0), default));     // 원작 sub_28F65 — 물건 건네주기
        TownButtons(at == 1 ? (back ? 503 : 501) : 440);
    }

    /// <summary>살 물건 고르기(sub_2872B) — 원본 글꼴 이름 · 값.</summary>
    private void OpenBuy(ShopInfo shop, int[] goods, int row)
    {
        if (_town is not { } t) return;
        BeginTownMenu(() => OpenShopMenu(shop));
        (_shopTab, _tabShop) = (0, shop);
        // 물건 목록만(사용자 요청 — 폰에서 머리줄 · 말 창이 끼어 불편했다), 줄 앞에 무기 · 옷 · 도구 그림
        foreach (int item in goods)
        {
            int line = _menu.Count;
            _menuGlyphs[line] = 181 + item;
            _menuIcons[line] = ItemIcon(item);
            _menu.Add(($"{t.BuyPrice(item)}원	{ItemEffect(item)}", () => OpenBuyWho(shop, goods, line, item, 0), default));
        }
        _menu.Add(("돌아가기", () => OpenShopMenu(shop), default));
        EndTownMenu(Math.Max(0, row));
    }

    /// <summary>받을 사람 고르기 — 장비면 장비할 수 있는 사람만(없으면 원작 「현재대원중, 장비가능자 없음」).</summary>
    private void OpenBuyWho(ShopInfo shop, int[] goods, int row, int item, int page)
    {
        if (_town is not { } t || _campaign is not { } c) return;
        void Back() => OpenBuy(shop, goods, row);
        int price = t.BuyPrice(item);
        if (c.Gold < price) { PlaySfx(Sound.UiBank, 7); TownBanner("돈이 모자랍니다", Back); return; }
        var takers = t.Takers(item);
        if (takers.Count == 0) { PlaySfx(Sound.UiBank, 7); TownBanner("현재 대원 중 장비 가능자 없음", Back); return; }
        // 공통 가방이면 소모품은 받을 사람을 묻지 않고 공통 가방으로(w-114, 칸 제한 없음)
        if (_settings.SharedBag && _tables!.Items[item].Kind >= 32 && PoolItem(item)) { BuyToPool(item, price, Back); return; }
        BeginTownMenu(Back);
        _menuGlyphs[0] = 181 + item;
        _menuIcons[0] = ItemIcon(item);
        _menu.Add(($"{price}원{(ItemEffect(item) is { Length: > 0 } fx ? " · " + fx : "")} — 누가 받나  ", () => { }, default));   // 고른 물건의 효과도(w-138)
        if (_settings.SharedBag && PoolItem(item)) _menu.Add(("공통 가방에 넣는다", () => BuyToPool(item, price, Back), default));   // 장비는 나중에 아무나
        foreach (int i in takers.Skip(page * TownPage).Take(TownPage))
        {
            var r = c.Party[i];
            int n = Town.Bag(r).Count;
            _menuGlyphs[_menu.Count] = HeroRecord.Id(r) + 1;
            _menuFaces[_menu.Count] = FaceOfRecord(r);
            string label = _tables!.Items[item].Kind < 32 ? $"Lv{Town.Level(r),-3} 가방 {n}/8	{GearDiff(r, item)}" : $"Lv{Town.Level(r),-3} 가방 {n}/8  ";
            _menu.Add((label, () =>
            {
                if (Town.Bag(c.Party[i]).Count >= 8) { PlaySfx(Sound.UiBank, 7); TownBanner(" 가방이 가득 찼습니다", Back, HeroRecord.Id(r) + 1); return; }
                if (_tables!.Items[item].Kind < 32) AskEquip(i, item, Back);
                else Bought(t.Buy(i, item, false), i, Back);
            }, default));
        }
        AddPager(takers.Count, page, p => OpenBuyWho(shop, goods, row, item, p));
        _menu.Add(("돌아가기", Back, default));
        EndTownMenu(1);
    }

    /// <summary>살 장비가 지금 낀 같은 자리(무기 · 방어구) 것보다 얼마나 나은가 — 「공격+5 방어-2」(사용자 요청).</summary>
    private string GearDiff(byte[] r, int item)
    {
        var items = _tables!.Items;
        var now = Town.Bag(r).Where(b => b.Equipped && b.Item < 128 == item < 128).Select(b => b.Item).ToList();
        if (now.Contains(item)) return "지금과 같음";
        var a = items[item];
        int atk = a.Atk, hit = a.Hit, def = a.Def, eva = a.Evade;
        foreach (int o in now) { var b = items[o]; atk -= b.Atk; hit -= b.Hit; def -= b.Def; eva -= b.Evade; }
        var parts = new List<string>();
        if (atk != 0) parts.Add($"공격{atk:+0;-0}");
        if (hit != 0) parts.Add($"명중{hit:+0;-0}");
        if (def != 0) parts.Add($"방어{def:+0;-0}");
        if (eva != 0) parts.Add($"회피{eva:+0;-0}");
        string head = now.Count == 0 ? "장비 없음 → " : "";
        return parts.Count == 0 ? "지금과 같음" : head + string.Join(" ", parts);
    }

    /// <summary>사서 공통 가방에(w-114).</summary>
    private void BuyToPool(int item, int price, Action back)
    {
        if (_campaign is not { } c) return;
        if (c.Gold < price) { PlaySfx(Sound.UiBank, 7); TownBanner("돈이 모자랍니다", back); return; }
        c.Gold -= price;
        Pool.Add(item);
        _battle.Gold = c.Gold;
        PlaySfx(Sound.UiBank, 5);
        StartDeal();
        TownBanner($" 공통 가방에 넣었습니다{GoldTail}", back);
    }

    /// <summary>팔기 목록의 장비품(0) · 소모품(1) 쪽(w-186), 쪽마다 물건 수, 쪽 바꾸기(팔기 목록이 아니면 null). 폰 세로는 탭 줄, 그 밖은 목록 첫 줄.</summary>
    private int _sellCat;
    private readonly int[] _sellCatCount = new int[2];
    private Action<int>? _sellCatTo;
    private readonly List<(int X, int Y, int W, int H)> _sellCatRects = new();

    private bool IsGear(int item) => _tables!.Items[item].Kind < 32;

    /// <summary>
    /// 팔기 목록 머리 — 물건을 장비품 · 소모품으로 나누고 이번 쪽을 정한다(cat −1 이면 장비품, 없으면 소모품). 쪽 바꾸기를 걸고,
    /// 폰 세로가 아니면 「◀ [장비품 n]  소모품 n ▶」 줄을 넣는다. 이번 쪽 물건만 돌려준다.
    /// </summary>
    private List<T> SellCategory<T>(List<T> all, Func<T, int> itemOf, int cat, Action<int> reopen)
    {
        _sellCatCount[0] = all.Count(a => IsGear(itemOf(a)));
        _sellCatCount[1] = all.Count - _sellCatCount[0];
        _sellCat = cat is 0 or 1 ? cat : _sellCatCount[0] > 0 ? 0 : 1;
        int now = _sellCat;
        _sellCatTo = k => { if (k != now) { PlaySfx(Sound.UiBank, Sound.Cursor); reopen(k); } };
        if (!(TouchUi && _clientW < _clientH))
        {
            string Tab(int k) => k == now ? $"[{(k == 0 ? "장비품" : "소모품")} {_sellCatCount[k]}]" : $" {(k == 0 ? "장비품" : "소모품")} {_sellCatCount[k]} ";
            _menu.Add(($"◀ {Tab(0)}   {Tab(1)} ▶", () => reopen(1 - now), default));
        }
        var list = all.Where(a => IsGear(itemOf(a)) == (now == 0)).ToList();
        if (list.Count == 0) _menu.Add(($"팔 {(now == 0 ? "장비품" : "소모품")}이 없습니다", () => { }, default));
        return list;
    }

    /// <summary>공통 가방 물건을 판다 — 물건마다 한 줄(개수), 장비품 · 소모품 쪽으로 나눠(w-186).</summary>
    private void OpenSellPool(ShopInfo shop, int page, int cat = -1)
    {
        if (_town is not { } t) return;
        void Back() => OpenSellWho(shop, page);
        if (Pool.Count == 0) { PlaySfx(Sound.UiBank, 7); TownBanner(" 공통 가방이 비었습니다", Back); return; }
        BeginTownMenu(Back);
        _menu.Add((GoldLine("공통 가방 — 팔 물건"), () => { }, default));
        var items = SellCategory(Pool.Distinct().ToList(), i => i, cat, k => OpenSellPool(shop, page, k));
        cat = _sellCat;
        foreach (int item in items)
        {
            int id = item;
            _menuIcons[_menu.Count] = ItemIcon(id);
            _menuGlyphs[_menu.Count] = 181 + id;
            _menu.Add(($"{t.SellPrice(id)}원	× {Pool.Count(x => x == id)}  {ItemEffect(id)}", () => AskSell(id, t.SellPrice(id), () => OpenSellPool(shop, page, cat), n =>
            {
                if (_campaign is not { } c) return;
                int sold = 0;
                while (sold < n && Pool.Remove(id)) sold++;
                if (sold == 0) return;
                c.Gold += t.SellPrice(id) * sold;
                _battle.Gold = c.Gold;
                PlaySfx(Sound.UiBank, 5);
                StartDeal();
                TownBanner($" {sold}개 팔았습니다 +{t.SellPrice(id) * sold}원 — 남은 것 {Pool.Count(x => x == id)}개{GoldTail}", () => { if (Pool.Count > 0) OpenSellPool(shop, page, cat); else Back(); });
            }, Pool.Count(x => x == id)), default));
        }
        _menu.Add(("돌아가기", Back, default));
        EndTownMenu(SellFirstRow);
    }

    /// <summary>팔기 목록에서 처음 고를 줄 — 머리 줄 · (PC) 쪽 줄 다음.</summary>
    private int SellFirstRow => TouchUi && _clientW < _clientH ? 1 : 2;

    /// <summary>공통 가방 물건 보기 — 무기 · 옷은 골라서 입을 사람에게(w-114).</summary>
    private void OpenPoolItems(int page)
    {
        if (_tables == null) return;
        void Back() => OpenGiveFrom(page);
        if (Pool.Count == 0) { PlaySfx(Sound.UiBank, 7); TownBanner(" 공통 가방이 비었습니다", Back); return; }
        BeginTownMenu(Back);
        _menu.Add((GoldLine($"공통 가방 — {Pool.Count}개"), () => { }, default));
        foreach (int item in Pool.Distinct().ToList())
        {
            int id = item;
            _menuIcons[_menu.Count] = ItemIcon(id);
            _menuGlyphs[_menu.Count] = 181 + id;
            bool gear = _tables.Items[id].Kind < 32, usable = _town?.UsableHere(id) == true;
            _menu.Add(($"× {Pool.Count(x => x == id)}	{ItemEffect(id)}", () =>
            {
                if (gear) OpenPoolWear(page, id, 0);
                else if (usable) OpenUseOn(id, () => OpenPoolItems(page), (to, _) => Pool.Contains(id) && _town!.UseOn(to, id) is { } text && Pool.Remove(id) ? text : null, 0);   // 공통 가방 소모품도 쓴다(w-187)
            }, default));
        }
        _menu.Add(("돌아가기", Back, default));
        EndTownMenu(1);
    }

    /// <summary>공통 가방의 무기 · 옷을 입을 사람 고르기.</summary>
    private void OpenPoolWear(int page, int item, int sub)
    {
        if (_town is not { } t || _campaign is not { } c) return;
        void Back() => OpenPoolItems(page);
        var takers = t.Takers(item);
        if (takers.Count == 0) { PlaySfx(Sound.UiBank, 7); TownBanner("현재 대원 중 장비 가능자 없음", Back); return; }
        BeginTownMenu(Back);
        _menuGlyphs[0] = 181 + item;
        _menuIcons[0] = ItemIcon(item);
        _menu.Add(("누가 입나 — ", () => { }, default));
        foreach (int i in takers.Skip(sub * TownPage).Take(TownPage))
        {
            var r = c.Party[i];
            int who = i;
            _menuGlyphs[_menu.Count] = HeroRecord.Id(r) + 1;
            _menuFaces[_menu.Count] = FaceOfRecord(r);
            _menu.Add(($"Lv{Town.Level(r),-3} 가방 {Town.Bag(r).Count}/8	{GearDiff(r, item)}", () =>
            {
                if (!Pool.Contains(item)) return;
                var res = t.Put(who, item, true);
                if (res == TownResult.Ok) Pool.Remove(item);
                PlaySfx(Sound.UiBank, res == TownResult.Ok ? 5 : 7);
                TownBanner(res == TownResult.Ok ? " 장비했습니다" : res == TownResult.BagFull ? " 가방이 가득 찼습니다" : " 장비할 수 없습니다", Back, HeroRecord.Id(c.Party[who]) + 1);
            }, default));
        }
        AddPager(takers.Count, sub, p => OpenPoolWear(page, item, p));
        _menu.Add(("돌아가기", Back, default));
        EndTownMenu(1);
    }

    /// <summary>
    /// 팔기 전에 묻는다(w-141) — 「팔겠습니까? — 120원」 판다 · 그만둔다. sell(개수).
    /// 여러 개 가진 것(공통 가방)은 수량을 정해 판다(w-168): 「◀ n개 · 합 ▶」 줄(←→ · 줄 왼쪽 / 오른쪽 1/3 누르기로 하나씩, 가운데 누르기 · Enter 로 판다),
    /// 「n개 판다」, 「모두 판다」, 「그만둔다」. 처음은 1개(하나씩 팔던 w-142 그대로).
    /// </summary>
    private void AskSell(int item, int price, Action back, Action<int> sell, int left = 1, int qty = 1, int row = -1)
    {
        BeginTownMenu(back);
        _menuGlyphs[0] = 181 + item;
        _menuIcons[0] = ItemIcon(item);
        double opened = row >= 0 ? double.MinValue : _time;   // 고른 탭이 「판다」까지 눌러 버리지 않게 처음 잠깐은 안 받는다
        bool Ok() => _time - opened >= 0.25;
        _sellQty = null;
        if (left <= 1)
        {
            _menu.Add(($"1개를 {price}원에 팔겠습니까? — ", () => { }, default));
            _menu.Add(("판다", () => { if (Ok()) sell(1); }, default));
            _menu.Add(("그만둔다", back, default));
            _menuAsk = true;   // 묻는 창은 화면 가운데에(w-167)
            EndTownMenu(1);
            return;
        }
        qty = Math.Clamp(qty, 1, left);
        void Again(int q) { AskSell(item, price, back, sell, left, q, _menuIndex); PlaySfx(Sound.UiBank, Sound.Cursor); }
        _sellQty = d => { if (Math.Clamp(qty + d, 1, left) != qty) Again(qty + d); };
        _menu.Add(($"몇 개 팔겠습니까? (가진 것 {left}개) — ", () => { }, default));
        _menu.Add(($"◀   {qty}개 · {qty * price}원   ▶", () =>
        {
            // 누른 자리 — 왼쪽 1/3 은 하나 덜, 오른쪽 1/3 은 하나 더, 가운데(또는 Enter)는 판다
            var box = _menuBox;
            bool mouse = _mouseMoved || TouchUi;
            if (mouse && _mouseX < box.X + box.W / 3) { _sellQty?.Invoke(-1); return; }
            if (mouse && _mouseX >= box.X + box.W * 2 / 3) { _sellQty?.Invoke(+1); return; }
            if (Ok()) sell(qty);
        }, default));
        _menu.Add(($"{qty}개 판다", () => { if (Ok()) sell(qty); }, default));
        _menu.Add(($"모두 판다 ({left}개 · {left * price}원)", () => { if (Ok()) sell(left); }, default));
        _menu.Add(("그만둔다", back, default));
        _menuAsk = true;
        EndTownMenu(row >= 0 ? row : 1);
    }

    /// <summary>팔 수량 줄이 떠 있으면 ←→(−1 · +1)로 바꾼다 — 아니면 null(w-168).</summary>
    private Action<int>? _sellQty;

    /// <summary>건물 안 목록이 묻는 창(팔기 확인)인가 — 폰 세로에서도 위에 붙이지 않고 남은 자리 가운데에(w-167).</summary>
    private bool _menuAsk;

    /// <summary>산 장비를 바로 장비하나(원작 「장비합니까?」).</summary>
    private void AskEquip(int member, int item, Action back)
    {
        if (_town is not { } t) return;
        BeginTownMenu(back);
        _menuGlyphs[0] = 181 + item;
        _menuIcons[0] = ItemIcon(item);
        _menu.Add(("장비합니까? — ", () => { }, default));
        _menu.Add(("장비한다", () => Bought(t.Buy(member, item, true), member, back), default));
        _menu.Add(("가방에만 넣는다", () => Bought(t.Buy(member, item, false), member, back), default));
        EndTownMenu(1);
    }

    private void Bought(TownResult res, int member, Action back)
    {
        int name = _campaign is { } c ? HeroRecord.Id(c.Party[member]) + 1 : -1;
        if (_campaign is { } cc) _battle.Gold = cc.Gold;
        PlaySfx(Sound.UiBank, res == TownResult.Ok ? 5 : 7);
        if (res == TownResult.Ok) StartDeal();
        TownBanner(res switch
        {
            TownResult.Ok => $" 샀습니다{GoldTail}",
            TownResult.NoMoney => "돈이 모자랍니다",
            TownResult.BagFull => " 가방이 가득 찼습니다",
            _ => " 장비할 수 없습니다",
        }, back, res == TownResult.NoMoney ? -1 : name);
    }

    /// <summary>팔 사람 고르기(sub_28CBD).</summary>
    private void OpenSellWho(ShopInfo shop, int page)
    {
        if (_campaign is not { } c) return;
        void Back() => OpenShopMenu(shop);
        BeginTownMenu(Back);
        (_shopTab, _tabShop) = (1, shop);
        _menu.Add((GoldLine("누구 물건을 파나"), () => { }, default));
        if (_settings.SharedBag && Pool.Count > 0) _menu.Add(($"공통 가방  {Pool.Count}개", () => OpenSellPool(shop, page), default));
        foreach (int i in Enumerable.Range(0, c.Party.Count).Skip(page * TownPage).Take(TownPage))
        {
            var r = c.Party[i];
            _menuGlyphs[_menu.Count] = HeroRecord.Id(r) + 1;
            _menuFaces[_menu.Count] = FaceOfRecord(r);
            _menu.Add(($"Lv{Town.Level(r),-3} 가방 {Town.Bag(r).Count}/8  ", () => OpenSellItem(shop, page, i), default));
        }
        AddPager(c.Party.Count, page, p => OpenSellWho(shop, p));
        _menu.Add(("돌아가기", Back, default));
        EndTownMenu(1);
    }

    private void OpenSellItem(ShopInfo shop, int page, int member, int cat = -1)
    {
        if (_town is not { } t || _campaign is not { } c) return;
        void Back() => OpenSellWho(shop, page);
        var r = c.Party[member];
        var bag = Town.Bag(r);
        if (bag.Count == 0) { PlaySfx(Sound.UiBank, 7); TownBanner(" 가방이 비었습니다", Back, HeroRecord.Id(r) + 1); return; }
        BeginTownMenu(Back);
        _menuFace = FaceOfRecord(r);
        _menuWho = MemberOf(r);
        _menuGlyphs[0] = HeroRecord.Id(r) + 1;
        _menu.Add((GoldLine("팔 물건 — "), () => { }, default));
        var slots = SellCategory(Enumerable.Range(0, bag.Count).ToList(), k => bag[k].Item, cat, k => OpenSellItem(shop, page, member, k));
        cat = _sellCat;
        foreach (int k in slots)
        {
            int slot = k, item = bag[k].Item;
            _menuIcons[_menu.Count] = ItemIcon(item, bag[k].Equipped);
            _menuGlyphs[_menu.Count] = 181 + item;
            _menu.Add(($"{t.SellPrice(item)}원	{(bag[k].Equipped ? "(장비) " : "")}{ItemEffect(item)}", () => AskSell(item, t.SellPrice(item), () => OpenSellItem(shop, page, member, cat), _ =>
            {
                int gain = t.SellPrice(item);
                t.Sell(member, slot);
                _battle.Gold = c.Gold;
                PlaySfx(Sound.UiBank, 5);
                StartDeal();
                TownBanner($"1개 팔았습니다 +{gain}원{GoldTail}", () => OpenSellItem(shop, page, member, cat));
            }), default));
        }
        _menu.Add(("돌아가기", Back, default));
        EndTownMenu(SellFirstRow);
    }

    // ── 주점 ───────────────────────────────────────────────────────────────

    /// <summary>주점(sub_29300) — 원작 글 585 「도와드릴까요?」, 동료 보기(sub_29620) · 기록(sub_2968D) · 불러오기(sub_2986F) · 전장 이탈(글 415).</summary>
    private void OpenTavern()
    {
        _partyGear = false;
        SetMusic(MusicTavern);
        BeginTownMenu(() => OpenTownMenu(0));
        _menu.Add(("동료 보기", OpenParty, default));
        _menu.Add(("기록하기", OpenTavernSave, default));
        _menu.Add(("불러오기", OpenTavernLoad, default));
        _menu.Add(("전장 이탈", AskQuit, default));
        TownButtons(_townGreeting >= 0 ? 586 : 585);
    }

    /// <summary>동료 보기 · 건네주기에서 물릴 곳 — 지금 건물의 네 단추(주점 · 교회 · 상점).</summary>
    private Action ViewBack => _partyFromTop ? () => { _partyFromTop = false; OpenTownMenu(_townSpot); } : _townSpot switch
    {
        4 => OpenChurchMenu,
        0 => OpenTavern,
        _ => () => { if (_campaign is { } c && _tables?.ShopFor(c.NextScene) is { } s) OpenShopMenu(s); },
    };

    // ── 장비(건네주기, sub_28F65) — 글 512 누구 것을 · 510 누구에게 · 511 물건이 없다 · 0x5238D 가방이 찼다 ──

    private void OpenGiveFrom(int page)
    {
        if (_campaign is not { } c) return;
        BeginTownMenu(ViewBack);
        _menu.Add((GoldLine("누구의 장비 · 물건을 보나"), () => { }, default));
        if (_settings.SharedBag && Pool.Count > 0) _menu.Add(($"공통 가방  {Pool.Count}개", () => OpenPoolItems(page), default));
        foreach (int i in Enumerable.Range(0, c.Party.Count).Skip(page * TownPage).Take(TownPage))
        {
            var r = c.Party[i];
            _menuGlyphs[_menu.Count] = HeroRecord.Id(r) + 1;
            _menuFaces[_menu.Count] = FaceOfRecord(r);
            _menu.Add(($"Lv{Town.Level(r),-3} 가방 {Town.Bag(r).Count}/8  ", () => OpenGiveItem(page, i), default));
        }
        AddPager(c.Party.Count, page, OpenGiveFrom);
        _menu.Add(("돌아가기", ViewBack, default));
        EndTownMenu(1);
    }

    private void OpenGiveItem(int page, int member)
    {
        if (_campaign is not { } c) return;
        SweepRecords();   // 방금 벗은 것도 공통 가방으로 — 아래 「장비할 수 있는 물건」에 나온다
        var r = c.Party[member];
        var bag = Town.Bag(r);
        // 공통 가방에서 이 사람이 입을 수 있는 무기 · 옷 — 무기 먼저, 센 것부터(사용자 요청)
        var wear = _town is not { } t || _tables is not { } tb ? [] : PoolRows().Where(p => tb.Items[p.Item].Kind < 32 && t.CanTake(r, p.Item))
            .OrderBy(p => p.Item >= 128).ThenByDescending(p => p.Item < 128 ? tb.Items[p.Item].Atk : tb.Items[p.Item].Def).ToList();
        if (bag.Count == 0 && wear.Count == 0) { PlaySfx(Sound.UiBank, 7); TownBanner(" 건넬 물건이 없습니다", () => OpenGiveFrom(page), HeroRecord.Id(r) + 1); return; }
        BeginTownMenu(() => OpenGiveFrom(page));
        _menuFace = FaceOfRecord(r);
        _menuWho = MemberOf(r);
        _menuGlyphs[0] = HeroRecord.Id(r) + 1;
        _menu.Add((GoldLine("물건 — "), () => { }, default));
        for (int k = 0; k < bag.Count; k++)
        {
            int slot = k;
            _menuIcons[_menu.Count] = ItemIcon(bag[k].Item, bag[k].Equipped);
            _menuGlyphs[_menu.Count] = 181 + bag[k].Item;
            bool gear = _tables!.Items[bag[k].Item].Kind < 32;
            bool usable = _town?.UsableHere(bag[k].Item) == true;
            _menu.Add(($" 	{(bag[k].Equipped ? "(장비) " : "")}{ItemEffect(bag[k].Item)}", () =>
            {
                if (gear) OpenGearChoice(page, member, slot);
                else if (usable) OpenUseChoice(page, member, slot);   // 역량약수 같은 것 — 쓰기 · 건네주기(w-187)
                else OpenGiveTo(page, member, slot, 0);
            }, default));
        }
        if (wear.Count > 0) _menu.Add(($"장비할 수 있는 물건 {wear.Count}가지", () => { }, default));
        foreach (var (item, count) in wear)
        {
            _menuIcons[_menu.Count] = ItemIcon(item);
            _menuGlyphs[_menu.Count] = 181 + item;
            // 지금 장비와의 차이 — 누르면 바로 입고, 벗은 것은 공통 가방으로 가서 이 목록에 나온다
            _menu.Add(($"{(count > 1 ? $"{count}개" : " ")}	{GearDiff(r, item)}", () =>
            {
                if (_town is not { } town || !Pool.Contains(item)) return;
                var res = town.Put(member, item, true);
                if (res == TownResult.Ok) Pool.Remove(item);
                PlaySfx(Sound.UiBank, res == TownResult.Ok ? 5 : 7);
                if (res == TownResult.Ok) OpenGiveItem(page, member);
                else TownBanner(res == TownResult.BagFull ? " 가방이 가득 찼습니다" : " 장비할 수 없습니다", () => OpenGiveItem(page, member), HeroRecord.Id(r) + 1);
            }, default));
        }
        _menu.Add(("돌아가기", () => OpenGiveFrom(page), default));
        EndTownMenu(1);
    }

    /// <summary>장비를 골랐다 — 입기(벗기) · 건네주기. 얻은 장비를 마을에서 입을 길(사용자 제보).</summary>
    private void OpenGearChoice(int page, int member, int slot)
    {
        if (_town is not { } t || _campaign is not { } c) return;
        var (item, on) = Town.Bag(c.Party[member])[slot];
        int name = HeroRecord.Id(c.Party[member]) + 1;
        void Back() => OpenGiveItem(page, member);
        BeginTownMenu(Back);
        _menuFace = FaceOfRecord(c.Party[member]);
        _menuWho = MemberOf(c.Party[member]);
        _menuGlyphs[0] = 181 + item;
        _menuIcons[0] = ItemIcon(item, on);
        _menu.Add(("어떻게 할까요 — ", () => { }, default));
        _menu.Add((on ? "벗는다" : "장비한다", () =>
        {
            var result = t.Equip(member, slot);
            PlaySfx(Sound.UiBank, result == TownResult.Ok ? 5 : 7);
            if (result == TownResult.Ok) Back();
            else TownBanner(" 은(는) 장비할 수 없습니다", Back, name);
        }, default));
        _menu.Add(("건네준다", () => OpenGiveTo(page, member, slot, 0), default));
        _menu.Add(("돌아가기", Back, default));
        EndTownMenu(1);
    }

    /// <summary>쓸 수 있는 소모품을 골랐다 — 쓴다(누구에게) · 건네준다(w-187).</summary>
    private void OpenUseChoice(int page, int member, int slot)
    {
        if (_campaign is not { } c) return;
        int item = Town.Bag(c.Party[member])[slot].Item;
        void Back() => OpenGiveItem(page, member);
        BeginTownMenu(Back);
        _menuFace = FaceOfRecord(c.Party[member]);
        _menuWho = MemberOf(c.Party[member]);
        _menuGlyphs[0] = 181 + item;
        _menuIcons[0] = ItemIcon(item);
        _menu.Add(($"{(ItemEffect(item) is { Length: > 0 } fx ? fx + " — " : "")}어떻게 할까요 — ", () => { }, default));
        _menu.Add(("사용한다", () => OpenUseOn(item, Back, (to, after) => _town!.UseFromBag(member, slot, to) is { } text ? text : null, 0), default));
        _menu.Add(("건네준다", () => OpenGiveTo(page, member, slot, 0), default));
        _menu.Add(("돌아가기", Back, default));
        EndTownMenu(1);
    }

    /// <summary>소모품을 누구에게 쓰나 — 고르면 use(대상) 로 쓰고 효과를 알린 뒤 back(w-187).</summary>
    private void OpenUseOn(int item, Action back, Func<int, Action, string?> use, int page)
    {
        if (_campaign is not { } c) return;
        BeginTownMenu(back);
        _menuGlyphs[0] = 181 + item;
        _menuIcons[0] = ItemIcon(item);
        _menu.Add(("누구에게 쓰나 — ", () => { }, default));
        foreach (int i in Enumerable.Range(0, c.Party.Count).Skip(page * TownPage).Take(TownPage))
        {
            var r = c.Party[i];
            int to = i;
            _menuGlyphs[_menu.Count] = HeroRecord.Id(r) + 1;
            _menuFaces[_menu.Count] = FaceOfRecord(r);
            _menu.Add(($"Lv{Town.Level(r),-3} {UseStatLine(r, item)}", () =>
            {
                string? text = use(to, back);
                PlaySfx(Sound.UiBank, text != null ? 5 : 7);
                TownBanner(text ?? " 쓸 수 없습니다", back, HeroRecord.Id(c.Party[to]) + 1);
            }, default));
        }
        AddPager(c.Party.Count, page, p => OpenUseOn(item, back, use, p));
        _menu.Add(("돌아가기", back, default));
        EndTownMenu(1);
    }

    /// <summary>쓰기 대상 줄에 보일 지금 값 — 역량약수면 공격, 생명열매면 최대 HP …</summary>
    private string UseStatLine(byte[] r, int item)
    {
        var u = PartyMembers().FirstOrDefault(m => m.NameId == HeroRecord.Id(r));
        if (u == null || _tables == null) return "";
        return _tables.Items[item].Use switch
        {
            8 => $"공격 {u.Atk}", 9 => $"방어 {u.Def}", 10 => $"속도 {u.Speed}",
            17 => $"HP {u.MaxHp}", 18 => $"MP {u.MaxMp}", 19 => $"이동 {u.Move}", _ => "",
        };
    }

    private void OpenGiveTo(int fromPage, int member, int slot, int page)
    {
        if (_town is not { } t || _campaign is not { } c) return;
        int item = Town.Bag(c.Party[member])[slot].Item;
        BeginTownMenu(() => OpenGiveItem(fromPage, member));
        _menuGlyphs[0] = 181 + item;
        _menuIcons[0] = ItemIcon(item);
        _menu.Add((GoldLine("누구에게 — "), () => { }, default));
        foreach (int i in Enumerable.Range(0, c.Party.Count).Where(i => i != member).Skip(page * TownPage).Take(TownPage))
        {
            var r = c.Party[i];
            int to = i;
            _menuGlyphs[_menu.Count] = HeroRecord.Id(r) + 1;
            _menuFaces[_menu.Count] = FaceOfRecord(r);
            _menu.Add(($"Lv{Town.Level(r),-3} 가방 {Town.Bag(r).Count}/8  ", () =>
            {
                var result = t.Give(member, slot, to);
                PlaySfx(Sound.UiBank, result == TownResult.Ok ? 5 : 7);
                string msg = result switch
                {
                    TownResult.Ok => " 에게 건넸습니다",
                    TownResult.BagFull => " 의 가방이 꽉 찼습니다",
                    TownResult.CantEquip => " 은(는) 장비할 수 없습니다",
                    _ => " 건네지 못했습니다",
                };
                TownBanner(msg, () => OpenGiveFrom(fromPage), HeroRecord.Id(r) + 1);
            }, default));
        }
        AddPager(c.Party.Count - 1, page, p => OpenGiveTo(fromPage, member, slot, p));
        _menu.Add(("돌아가기", () => OpenGiveItem(fromPage, member), default));
        EndTownMenu(1);
    }

    /// <summary>기록(sub_2968D) — 여덟 칸 가운데 하나에, 남긴 뒤 주점으로(원작 글 660 「저장완료」).</summary>
    private void OpenTavernSave()
    {
        BeginTownMenu(OpenTavern);
        _menu.Add(("어디에 기록하나", () => { }, default));
        for (int k = 0; k < TownSlots; k++)
        {
            int slot = k;
            _menu.Add((SlotLabel(k), () => WriteSlot(slot, OpenTavern), default));
        }
        _menu.Add(("돌아가기", OpenTavern, default));
        EndTownMenu(1);
    }

    /// <summary>불러오기(sub_2986F) — 마을 앞 기록만(아니면 원작 글 479 「상점내 불러오기 안 됨」), 불러온 마을로.</summary>
    private void OpenTavernLoad()
    {
        BeginTownMenu(OpenTavern);
        _menu.Add(("어느 기록을 부르나", () => { }, default));
        for (int k = 0; k < TownSlots; k++)
        {
            int slot = k;
            _menu.Add((SlotLabel(k), () =>
            {
                if (ReadTownSlot(slot) is not { } loaded || loaded.NextScene >= _sceneCount) { PlaySfx(Sound.UiBank, 7); return; }
                if (_tables?.HasTown(loaded.NextScene) != true) { PlaySfx(Sound.UiBank, 7); TownBanner("마을 안에서는 불러올 수 없는 기록입니다", OpenTavernLoad); return; }
                _campaign = loaded;
                _battle.Gold = loaded.Gold;
                _shopAt = 1;
                PlaySfx(Sound.UiBank, 5);
                TownBanner($"기록 {slot + 1} 을 불러왔습니다", () => OpenTownMenu(0));
            }, default));
        }
        // 싸움 중 기록 · 자동저장(사용자 요청) — 그 싸움으로 바로 간다
        foreach (var (label, rec) in BattleSaves())
            _menu.Add((label, () =>
            {
                _menuGlyphs.Clear(); _menuIcons.Clear();
                _menu.Clear();
                _townBack = null;
                _townTop = _townButtons = false;
                _shopAt = 1;
                PlaySfx(Sound.UiBank, 5);
                LoadBattleRecord(rec);
            }, default));
        _menu.Add(("돌아가기", OpenTavern, default));
        EndTownMenu(1);
    }

    /// <summary>전장 이탈(글 415 「전장이탈합니까?」 → 416 「그럼 쉬세요.」) — 타이틀로.</summary>
    private void AskQuit()
    {
        BeginTownMenu(OpenTavern);
        _menu.Add(("전장 이탈합니까?", () => { }, default));
        _menu.Add(("예 — 타이틀로", () =>
        {
            _townBack = null;
            _townTop = false;
            TownBanner("그럼 쉬세요.", () => { _town = null; ToTitle(); });
        }, default));
        _menu.Add(("아니오", OpenTavern, default));
        EndTownMenu(2);
    }

    // ── 교회 ───────────────────────────────────────────────────────────────

    private void OpenChurchMenu()
    {
        _partyGear = false;
        SetMusic(MusicChurch);
        BeginTownMenu(() => OpenTownMenu(4));
        _menu.Add(("동료 보기", OpenParty, default));
        _menu.Add(("장비", () => OpenGiveFrom(0), default));
        _menu.Add(("부활", () => OpenRevive(0), default));
        _menu.Add(("전직", () => OpenClassChange(0), default));
        TownButtons(_townGreeting >= 0 ? 586 : 585);
    }

    /// <summary>부활(sub_2A43E) — 쓰러진 동료, 값 = 직업 부활값 × 레벨.</summary>
    private void OpenRevive(int page)
    {
        if (_town is not { } t || _campaign is not { } c) return;
        var down = Enumerable.Range(0, c.Party.Count).Where(i => Town.Down(c.Party[i])).ToList();
        if (down.Count == 0) { TownBanner("쓰러진 동료가 없습니다", OpenChurchMenu); return; }
        BeginTownMenu(OpenChurchMenu);
        _menu.Add((GoldLine("누구를 되살리나"), () => { }, default));
        foreach (int i in down.Skip(page * TownPage).Take(TownPage))
        {
            var r = c.Party[i];
            int name = HeroRecord.Id(r) + 1;
            _menuGlyphs[_menu.Count] = name;
            _menuFaces[_menu.Count] = FaceOfRecord(r);
            _menu.Add(($"{t.ReviveCost(r),7}원  Lv{Town.Level(r),-3} ", () =>
            {
                var res = t.Revive(i);
                _battle.Gold = c.Gold;
                PlaySfx(Sound.UiBank, res == TownResult.Ok ? 5 : 7);
                if (res == TownResult.Ok) { StartDeal(); TownBanner($" 되살아났습니다{GoldTail}", () => OpenRevive(0), name); }
                else TownBanner("돈이 모자랍니다", () => OpenRevive(page));
            }, default));
        }
        AddPager(down.Count, page, OpenRevive);
        _menu.Add(("돌아가기", OpenChurchMenu, default));
        EndTownMenu(1);
    }

    /// <summary>전직할 사람 고르기(sub_2AE0E).</summary>
    private void OpenClassChange(int page)
    {
        if (_town is not { } t || _campaign is not { } c) return;
        var can = Enumerable.Range(0, c.Party.Count).Where(i => t.ChangeTo(c.Party[i]) != null).ToList();
        if (can.Count == 0) { TownBanner("전직할 수 있는 동료가 없습니다 (Lv 20 이상)", OpenChurchMenu); return; }
        BeginTownMenu(OpenChurchMenu);
        _menu.Add((GoldLine("누가 전직하나"), () => { }, default));
        foreach (int i in can.Skip(page * TownPage).Take(TownPage))
        {
            var r = c.Party[i];
            _menuGlyphs[_menu.Count] = HeroRecord.Id(r) + 1;
            _menuFaces[_menu.Count] = FaceOfRecord(r);
            _menu.Add(($"Lv{Town.Level(r),-3} ", () => AskClassChange(i, page), default));
        }
        AddPager(can.Count, page, OpenClassChange);
        _menu.Add(("돌아가기", OpenChurchMenu, default));
        EndTownMenu(1);
    }

    /// <summary>새 직업 · 쓰는 물건을 보이고 묻는다(원작 글 594).</summary>
    private void AskClassChange(int member, int page)
    {
        if (_town is not { } t || _campaign is not { } c || t.ChangeTo(c.Party[member]) is not (int form, int item)) return;
        void Back() => OpenClassChange(page);
        var r = c.Party[member];
        int name = HeroRecord.Id(r) + 1;
        BeginTownMenu(Back);
        _menuGlyphs[0] = name;
        _menu.Add(("전직 — ", () => { }, default));
        _menuGlyphs[1] = 150 + _tables!.ClassChange[form - 32].Class;
        _menu.Add(("새 직업 ", () => { }, default));
        if (item >= 0)
        {
            _menuGlyphs[2] = 181 + item;
            _menuIcons[2] = ItemIcon(item);
            _menu.Add(("쓰는 물건 ", () => { }, default));
        }
        _menu.Add(("전직한다 (Lv 1 부터)", () =>
        {
            var (res, _, g, move) = t.ClassChange(member);
            if (res != TownResult.Ok) { Back(); return; }
            PlaySfx(Sound.UiBank, 5);
            var parts = new List<string>();
            if (g.Str > 0) parts.Add($"역량 +{g.Str}");
            if (g.Def > 0) parts.Add($"내력 +{g.Def}");
            if (g.Spd > 0) parts.Add($"속도 +{g.Spd}");
            if (g.Hp > 0) parts.Add($"MHP +{g.Hp}");
            if (g.Mp > 0) parts.Add($"MMP +{g.Mp}");
            if (move > 0) parts.Add($"이동력 +{move}");
            var notes = new List<Notice> { new(" 전직했습니다! Lv 1", name) };
            if (parts.Count > 0) notes.Add(new Notice(string.Join("  ", parts)));
            _menuGlyphs.Clear(); _menuIcons.Clear();
            ShowNotices(notes, () => OpenClassChange(0));
        }, default));
        _menu.Add(("그만둔다", Back, default));
        EndTownMenu(_menu.Count - 2);
    }

    /// <summary>앞 · 다음 쪽 줄 — 사람이 한 쪽보다 많을 때.</summary>
    private void AddPager(int count, int page, Action<int> open)
    {
        int pages = (count + TownPage - 1) / TownPage;
        if (pages <= 1) return;
        if (page + 1 < pages) _menu.Add(($"다음 쪽 ({page + 2}/{pages})", () => open(page + 1), default));
        if (page > 0) _menu.Add(($"앞 쪽 ({page}/{pages})", () => open(page - 1), default));
    }
}
