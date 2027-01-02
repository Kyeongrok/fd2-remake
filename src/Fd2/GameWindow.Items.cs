using Fd2.Data;

namespace Fd2;

/// <summary>
/// 우리 편 물건(sub_1BBDC · sub_20C6F, 분석-아이템 §3) — 걸은 뒤 명령 단추의 오른쪽 「물건」: 가방에서 골라 쓰기 · 장비 · 버리기.
/// 쓰기는 물건의 쓰는 거리 · 편 · 범위로 가운데 칸을 고른다. 회복(5 · 13) · 마법 물건(14 · 20 · 21 · 22 · 24)은 마법 · 회복과 같은 길로,
/// 해독 · 마비 풀기 · 능력 영구 오름 · MP · 올리기 술은 그 자리에서. 5 · 6 · 7 · 8 ~ 11 · 17 ~ 19 는 쓰면 없어진다. 전송(23)은 아직.
/// </summary>
internal sealed partial class GameWindow
{
    private int _pendingItem = -1;
    private MenuStage _itemFrom = MenuStage.AfterMove;

    private static bool UsableItem(ItemInfo it) => it.Use is >= 5 and <= 24;

    private static bool ConsumedItem(int use) => use is 5 or 6 or 7 or (>= 8 and <= 11) or (>= 17 and <= 19);

    /// <summary>가방 목록 — 줄마다 원본 글꼴 이름, 장비 중이면 표시.</summary>
    private void OpenItemMenu(Unit u, MenuStage from)
    {
        _stage = MenuStage.Item;
        _menu.Clear();
        _menuGlyphs.Clear(); _menuIcons.Clear();
        for (int i = 0; i < u.Bag.Count; i++)
        {
            int slot = i;
            _menu.Add(((u.Bag[i].Equipped ? "(장비) " : "") + GameNames.Item(u.Bag[i].Item), () => OpenItemActions(u, slot, from), default));
        }
        _menu.Add(("돌아가기", () => { _menuGlyphs.Clear(); _menuIcons.Clear(); BackTo(from); }, default));
        _menuIndex = 0;
        _bs = BattleState.Menu;
    }

    private void OpenItemActions(Unit u, int slot, MenuStage from)
    {
        if (_tables == null || slot >= u.Bag.Count) return;
        var (id, equipped) = u.Bag[slot];
        var it = _tables.Items[id];
        _menu.Clear();
        _menuGlyphs.Clear(); _menuIcons.Clear();
        _menuGlyphs[0] = 181 + id;
        _menu.Add(("", () => { }, default));
        if (UsableItem(it) && ItemCenters(u, it).Count > 0) _menu.Add(("쓰기", () => BeginItemTarget(u, slot, from), default));
        if (it.Kind < 32 && !equipped && CanEquip(u, it))
            _menu.Add(("장비", () => { Equip(u, slot); OpenItemMenu(u, from); }, default));
        if (it.Kind < 32 && equipped)
            _menu.Add(("벗기", () => { u.Bag[slot] = (id, false); _battle.Recompute(u); OpenItemMenu(u, from); }, default));
        if (!equipped) _menu.Add(("버리기", () => { u.Bag.RemoveAt(slot); _battle.Recompute(u); OpenItemMenu(u, from); }, default));
        _menu.Add(("돌아가기", () => OpenItemMenu(u, from), default));
        _menuIndex = Math.Min(1, _menu.Count - 1);
        _bs = BattleState.Menu;
    }

    // ── 원작 물건 메뉴(sub_1BBDC) — 물건 단추를 누르면 그 사람 둘레에 단추 넷(8 · 9 · 10 · 11):
    //    위 사용(sub_20C6F, 쓰면 끝냄) · 왼쪽 건네주기(옆 칸 우리 편이 없으면 빨강) · 오른쪽 장비(sub_1BFFE) · 아래 버리기.
    //    고르면 아이템 창 — 위에 얼굴 · 능력, 아래 가방 목록(그림 · 이름 · +AP/+DP/+HP), 할 수 없는 줄은 어둡게.

    private enum ItemMode { Use, Give, Equip, Drop }
    private ItemMode _itemMode;
    private int _pendingGive = -1;

    private void OpenItemCross(Unit u)
    {
        PlaySfx(Sound.UiBank, Sound.Menu);
        _actor = u;
        _stage = MenuStage.ItemCross;
        _menu.Clear();
        _menuGlyphs.Clear(); _menuIcons.Clear();
        _attackTiles.Clear();
        _sysButtons = [8, 9, 10, 11];
        _menu.Add(("사용", () => OpenItemPick(u, ItemMode.Use), default));
        if (GiveCells(u).Count > 0) _menu.Add(("건네주기", () => OpenItemPick(u, ItemMode.Give), default));
        _menu.Add(("장비", () => OpenItemPick(u, ItemMode.Equip), default));
        _menu.Add(("버리기", () => OpenItemPick(u, ItemMode.Drop), default));
        _menuIndex = 0;
        _bs = BattleState.Menu;
    }

    /// <summary>건네줄 수 있는 곳 — 위아래 · 좌우 옆 칸의 살아 있는 우리 편(가방에 자리가 있는 사람).</summary>
    private List<(int X, int Y)> GiveCells(Unit u) =>
        new[] { (0, -1), (-1, 0), (1, 0), (0, 1) }.Select(d => (X: u.X + d.Item1, Y: u.Y + d.Item2))
            .Where(c => _scene.UnitAt(c.X, c.Y) is { Team: 2, Hp: > 0 } o && o != u && o.Bag.Count < 8).ToList();

    /// <summary>이 줄로 지금 할 수 있나 — 할 수 없는 줄은 어둡게 두고 눌러도 아무 일 없다.</summary>
    private bool ItemRowEnabled(Unit u, int slot, ItemMode mode)
    {
        if (_tables == null || slot >= u.Bag.Count) return false;
        var (id, equipped) = u.Bag[slot];
        var it = _tables.Items[id];
        return mode switch
        {
            ItemMode.Use => UsableItem(it),   // 원작(sub_1B932)은 효과 번호만 본다 — 닿는 대상이 없어도 골라 범위를 본다(w-225)
            ItemMode.Equip => it.Kind < 32 && (equipped || CanEquip(u, it)),   // 입은 것은 눌러서 벗는다(공통 가방과 상관없이, 사용자 요청)
            _ => !equipped || _settings.SharedBag,   // 공통 가방이면 입은 것도 건네고 버린다(벗기고)
        };
    }

    /// <summary>
    /// 공통 가방(모드) — 싸움터의 다른 우리 편(살아 있는) 가방에 든 것 중 장비 안 한 것. 「사용」 목록엔 소모품, 「장비」 목록엔 이 사람이 입을 수 있는 무기 · 옷(벗어 둔 것)이 제 가방 아래에 붙는다.
    /// </summary>
    private List<(Unit Owner, int Slot)> SharedItems(Unit u, ItemMode mode = ItemMode.Use)
    {
        var list = new List<(Unit, int)>();
        if (!_settings.SharedBag || _tables == null || !InBattle) return list;
        // 공통 가방(w-114) — 물건마다 한 줄: 「사용」엔 쓸 수 있는 것, 「장비」엔 이 사람이 입을 수 있는 무기 · 옷
        RefreshPoolUnit();
        for (int k = 0; k < _poolUnit.Bag.Count; k++)
        {
            var pit = _tables.Items[_poolUnit.Bag[k].Item];
            if (mode == ItemMode.Use ? UsableItem(pit) : pit.Kind < 32 && CanEquip(u, pit)) list.Add((_poolUnit, k));
        }
        foreach (var o in _scene.Units.Where(o => o != u && o.Team == 2 && o.Hp > 0).OrderBy(o => o.Slot))
            for (int k = 0; k < o.Bag.Count; k++)
            {
                var (id, equipped) = o.Bag[k];
                var it = _tables.Items[id];
                if (equipped) continue;
                if (mode == ItemMode.Use ? it.Kind >= 32 && UsableItem(it) && ConsumedItem(it.Use) : it.Kind < 32 && CanEquip(u, it)) list.Add((o, k));
            }
        return list;
    }

    /// <summary>남의 소모품을 쓰려고 잠시 옮겨 온 것 — 대상 고르기를 물리면 임자 가방 그 자리로 되돌린다.</summary>
    private (Unit Owner, int Slot, Unit User)? _sharedBorrow;

    /// <summary>빌려 온 소모품을 임자에게 되돌린다(물렸을 때).</summary>
    private void ReturnSharedBorrow()
    {
        if (_sharedBorrow is not { } b) return;
        _sharedBorrow = null;
        if (b.User.Bag.Count == 0) return;
        var last = b.User.Bag[^1];
        b.User.Bag.RemoveAt(b.User.Bag.Count - 1);
        b.Owner.Bag.Insert(Math.Min(b.Slot, b.Owner.Bag.Count), last);
        _battle.Recompute(b.Owner);
        _battle.Recompute(b.User);
    }

    /// <summary>「사용」 목록의 공통 가방 줄들(제 가방 줄 뒤에 그 차례로).</summary>
    private List<(Unit Owner, int Slot)> _sharedRows = new();

    /// <summary>
    /// 공통 가방 줄을 지금 고를 수 있나 — 닿는 대상이 없어도 골라 범위를 본다(w-225). 장비는 입을 사람 가방에 자리가 있어야 하지만,
    /// 소모품은 쓰면 없어지므로 가방이 가득(8)이어도 쓴다(예전에는 가득 차면 남의 소모품이 모두 어두웠다, 제보 w-112).
    /// </summary>
    private bool SharedRowEnabled(Unit u, (Unit Owner, int Slot) row) =>
        _tables != null && (u.Bag.Count < 8 || _itemMode == ItemMode.Use) && row.Slot < row.Owner.Bag.Count
        && (_itemMode == ItemMode.Equip || UsableItem(_tables.Items[row.Owner.Bag[row.Slot].Item]));

    private void OpenItemPick(Unit u, ItemMode mode)
    {
        _sharedRows = mode is ItemMode.Use or ItemMode.Equip ? SharedItems(u, mode) : new();
        if (u.Bag.Count == 0 && _sharedRows.Count == 0)
        {
            OpenItemCross(u);
            Toast(mode == ItemMode.Equip ? "장비할 수 있는 물건이 없습니다" : mode == ItemMode.Use ? "쓸 수 있는 물건이 없습니다" : "가방이 비었습니다");
            return;
        }
        PlaySfx(Sound.UiBank, Sound.Menu);
        _itemMode = mode;
        _stage = MenuStage.ItemPick;
        _menu.Clear();
        _menuGlyphs.Clear(); _menuIcons.Clear();
        for (int i = 0; i < u.Bag.Count; i++)
        {
            int slot = i;
            _menu.Add((GameNames.Item(u.Bag[i].Item), () =>
            {
                if (!ItemRowEnabled(u, slot, mode)) return;
                switch (mode)
                {
                    case ItemMode.Use: BeginItemTarget(u, slot, _itemFrom); break;
                    case ItemMode.Equip when u.Bag[slot].Equipped:
                        // 벗기 — 제 가방에 남아 공통 가방(누구나 「장비」 · 건네주기)에 든다
                        u.Bag[slot] = (u.Bag[slot].Item, false);
                        _battle.Recompute(u);
                        OpenItemPick(u, mode);
                        break;
                    case ItemMode.Equip: Equip(u, slot); OpenItemPick(u, mode); break;
                    case ItemMode.Drop:
                        AskBox(-1, u.Icon, () => { u.Bag.RemoveAt(slot); _battle.Recompute(u); OpenItemPick(u, mode); }, () => OpenItemPick(u, mode));
                        _askText = $"{GameNames.Item(u.Bag[slot].Item)} 을(를) 버립니까?";
                        break;
                    case ItemMode.Give:
                        _pendingGive = slot;
                        _menu.Clear();
                        _attackTiles = GiveCells(u).ToHashSet();
                        _cursor = _attackTiles.First();
                        _tapAim = _cursor;
                        _bs = BattleState.Target;
                        break;
                }
            }, default));
        }
        // 공통 가방 — 고르면 그 물건을 이 사람 가방으로 옮겨 와 쓴다(소모품) · 입는다(무기 · 옷)
        foreach (var row in _sharedRows)
        {
            var r = row;
            _menu.Add(($"[공통] {GameNames.Item(r.Owner.Bag[r.Slot].Item)}", () =>
            {
                if (!SharedRowEnabled(u, r)) return;
                var item = r.Owner.Bag[r.Slot].Item;
                if (r.Owner == _poolUnit)   // 공통 가방에서 하나
                {
                    int at = TakeFromPool(u, item);
                    if (mode == ItemMode.Equip) { _poolBorrow = null; Equip(u, at); OpenItemPick(u, mode); }   // 벗은 것은 고르는 중으로 돌아가면 공통 가방에
                    else BeginItemTarget(u, at, _itemFrom);
                    return;
                }
                r.Owner.Bag.RemoveAt(r.Slot);
                u.Bag.Add((item, false));
                _battle.Recompute(r.Owner);
                _battle.Recompute(u);
                if (mode == ItemMode.Equip) { Equip(u, u.Bag.Count - 1); OpenItemPick(u, mode); }
                else { _sharedBorrow = (r.Owner, r.Slot, u); BeginItemTarget(u, u.Bag.Count - 1, _itemFrom); }
            }, default));
        }
        int first = Enumerable.Range(0, u.Bag.Count).Where(i => ItemRowEnabled(u, i, mode)).DefaultIfEmpty(-1).First();
        if (first < 0) first = _sharedRows.FindIndex(r => SharedRowEnabled(u, r)) is int j and >= 0 ? u.Bag.Count + j : 0;
        _menuIndex = Math.Max(0, first);
        _bs = BattleState.Menu;
    }

    /// <summary>건네주기(sub_1BB8C) — 고른 옆 칸 우리 편 가방에 넣는다. 차례는 끝나지 않고 물건 메뉴로 돌아간다.</summary>
    private void GiveItem(Unit u, int slot, (int X, int Y) at)
    {
        _pendingGive = -1;
        _attackTiles.Clear();
        if (_scene.UnitAt(at.X, at.Y) is { Team: 2 } to && to != u && to.Bag.Count < 8 && slot < u.Bag.Count && (!u.Bag[slot].Equipped || _settings.SharedBag))
        {
            to.Bag.Add((u.Bag[slot].Item, false));
            u.Bag.RemoveAt(slot);
            _battle.Recompute(u);
            _battle.Recompute(to);
            PlaySfx(Sound.UiBank, Sound.Menu);
        }
        if (u.Bag.Count == 0) { _menu.Clear(); OpenMenu(); return; }
        OpenItemCross(u);
    }

    /// <summary>상점 목록에 붙이는 물건 효과 한 줄 — 장비는 오르는 값 · 사거리 · 부가능력, 쓰는 물건은 사용 효과. 없으면 빈 글.</summary>
    private string ItemEffect(int id)
    {
        if (_tables == null) return "";
        var it = _tables.Items[id];
        var parts = new List<string>();
        if (it.Kind < 32)
        {
            if (it.Atk != 0) parts.Add($"공격{it.Atk:+0;-0}");
            if (it.Hit != 0) parts.Add($"명중{it.Hit:+0;-0}");
            if (it.Def != 0) parts.Add($"방어{it.Def:+0;-0}");
            if (it.Evade != 0) parts.Add($"회피{it.Evade:+0;-0}");
            if (it.Atk != 0 && it.RangeMax > 1) parts.Add(it.RangeMin == it.RangeMax ? $"사거리 {it.RangeMax}" : $"사거리 {it.RangeMin}~{it.RangeMax}");
            string special = it.Special switch { 2 => "독", 3 => "2회 공격", 4 => "치명타", _ => "" };
            if (special.Length > 0) parts.Add(it.SpecialValue > 0 ? $"{special} {it.SpecialValue}%" : special);
        }
        int v = it.UseValue;
        string use = it.Use switch
        {
            5 or 13 => $"HP {v} 회복",
            6 => "독 풀기",
            7 => "마비 풀기",
            8 => $"역량 +{v}",
            9 => $"내력 +{v}",
            10 => $"속도 +{v}",
            11 => $"MP {v} 회복",
            12 => "속도 증가",
            15 => "방어력 증가",
            16 => "공격력 증가",
            17 => $"최대 HP +{v}",
            18 => $"최대 MP +{v}",
            19 => $"이동력 +{v}",
            _ => "",
        };
        if (use.Length > 0) parts.Add(use);
        return string.Join(" ", parts);
    }

    /// <summary>아이템 창 — 원작처럼 위 왼쪽 얼굴, 위 오른쪽 이름 · 직업 · LV · EX · DX · MV · HIT · AP · EV · DP · HP/MP 막대, 아래 가방 목록.</summary>
    private void DrawItemWindow()
    {
        if (_actor is not { } u || _tables == null) return;
        int g = Math.Max(1, Math.Min(HudZoom, (_clientH - 40) / (16 * 14)));
        int fs = Math.Max(14, 7 * g), lineH = 16 * g + 4 * g;
        int W = Math.Min(_clientW - 24, 16 * g * 26), x0 = (_clientW - W) / 2;
        var faces = Face(u.Icon);
        int faceW = faces is { Count: > 0 } ? faces[0].W * g : 0, faceH = faces is { Count: > 0 } ? faces[0].H * g : 0;
        // 세로 화면은 얼굴을 화면 폭 1/4 안으로(사용자 요청 — 글 배율대로면 너무 컸다)
        if (_clientW < _clientH && faceW > _clientW / 4 - 8 && faces is { Count: > 0 })
        {
            faceW = Math.Max(16, _clientW / 4 - 8);
            faceH = faces[0].H * faceW / Math.Max(1, faces[0].W);
        }
        int rows = u.Bag.Count + (_itemMode is ItemMode.Use or ItemMode.Equip ? _sharedRows.Count : 0);
        bool card = TouchUi && _clientW < _clientH;   // 폰 세로 — 사람 칸을 카드로(사용자 요청)
        int topH = card ? (int)(184 * _clientW / 390.0) : Math.Max(faceH + 16, lineH * 5 + 16), listH = lineH * Math.Max(4, rows) + 24 + (rows >= 4 ? lineH * 2 / 3 : 0);   // 줄이 차면 아래 「사용」 글 자리를 더
        if (topH + listH + 16 > _clientH) listH = Math.Max(lineH * 4 + 24, _clientH - topH - 16);   // 공통 가방 줄이 많으면 넘친다 — 아래에서 넘겨 본다
        // 보이는 줄 수 — 다 안 들어가면 휠 · 방향키 · 끌기로 넘긴다(예전에는 넘치는 줄이 잘려 공통 가방 뒤쪽을 볼 수 없었다, 제보)
        int fit = rows <= Math.Max(1, (listH - 24) / lineH) ? Math.Max(1, rows) : Math.Max(1, (listH - 24 - lineH * 2 / 3) / lineH);
        (_menuRowH, _menuFit) = (lineH, fit);
        var sig = (_stage, _menu.Count, _menu.Count > 0 ? _menu[0].Label : "");
        if (sig != _menuSig) (_menuSig, _menuScroll, _menuScrolledByDrag) = (sig, 0, false);   // 새 목록 — 처음부터
        if (_menu.Count <= fit) _menuScroll = 0;
        else
        {
            if (!_menuScrolledByDrag && _menuIndex >= 0 && _menuIndex < _menu.Count)
            {
                if (_menuIndex < _menuScroll) _menuScroll = _menuIndex;
                else if (_menuIndex >= _menuScroll + fit) _menuScroll = _menuIndex - fit + 1;
            }
            _menuScroll = Math.Clamp(_menuScroll, 0, _menu.Count - fit);
        }
        int y0 = Math.Max(8, (_clientH - topH - listH - 8) / 2);

        void Panel(int x, int y, int w, int h)
        {
            FillRect(x, y, w, h, 0xF028458A);
            FillRect(x, y, w, 2, 0xFF8090C0); FillRect(x, y + h - 2, w, 2, 0xFF8090C0);
            FillRect(x, y, 2, h, 0xFF8090C0); FillRect(x + w - 2, y, 2, h, 0xFF8090C0);
        }
        Text.Image T(string s, uint c = 0xFFFFFFFF) => Text.Render(s, fs, c);
        if (card) DrawItemCard(u, x0, y0, W, topH);
        else
        {
        int faceBoxW = faceW > 0 ? faceW + 16 : 0;
        if (faceBoxW > 0)
        {
            Panel(x0, y0, faceBoxW, topH);
            var f = faces![0];
            BlitFit(f.Px, f.W, f.H, x0 + 8, y0 + (topH - faceH) / 2, faceW, faceH);
        }
        int sx = x0 + faceBoxW + (faceBoxW > 0 ? 6 : 0), sw = W - (sx - x0);
        Panel(sx, y0, sw, topH);
        var name = NameImage(Battle.NameLine(u), g, 0xFFB8C8FF) ?? T(CharacterNames.Of(u.Icon).Split('-')[0], 0xFFB8C8FF);
        DrawText(name, sx + 14, y0 + 8);
        var cls = T(GameNames.Class(u.Class), 0xFFB8C8FF);
        DrawText(cls, sx + sw - cls.W - 16, y0 + 8);
        int cy = y0 + 8 + lineH;
        string N(int v, int d) => Math.Clamp(v, 0, d == 2 ? 99 : 999).ToString(d == 2 ? "00" : "000");
        var stats = new[] { ($"LV·{N(u.Level, 2)}", $"EX·{N(u.Exp, 2)}"), ($"DX·{N(u.Speed, 3)}", $"MV·{N(u.Move, 2)}"),
                            ($"HIT·{N(u.Hit, 3)}", $"AP·{N(u.Atk, 3)}"), ($"EV·{N(u.Evade, 3)}", $"DP·{N(u.Def, 3)}") };
        int colW = T("HIT·000 ").W;
        for (int r = 0; r < stats.Length; r++)
        {
            DrawText(T(stats[r].Item1, 0xFFC8F0B0), sx + 14, cy + r * lineH);
            DrawText(T(stats[r].Item2, 0xFFC8F0B0), sx + 14 + colW, cy + r * lineH);
        }
        int bx = sx + 14 + colW * 2 + 8, bw = sx + sw - 16 - bx;
        void Bar(string label, int now, int max, uint color, int y)
        {
            var l = T(label);
            DrawText(l, bx, y);
            int barX = bx + l.W + 6, barW = Math.Max(10, bw - l.W - 6), bh = Math.Max(6, g * 5);
            FillRect(barX, y + (l.H - bh) / 2, barW, bh, 0xFF203060);
            if (max > 0) FillRect(barX, y + (l.H - bh) / 2, barW * Math.Clamp(now, 0, max) / max, bh, color);
            var n = T($"{Math.Max(0, now):000}/{Math.Max(0, max):000}");   // HP · MP 는 99999 까지 — N 은 999 로 잘랐다(버그 리포트 #13)
            DrawText(n, sx + sw - n.W - 16, y + lineH);
        }
        Bar("HP·", u.Hp, u.MaxHp, 0xFFF0D040, cy);
        Bar("MP·", u.Mp, u.MaxMp, MpColor, cy + lineH * 2);
        }

        // 아래 — 가방 목록
        int ly = y0 + topH + 8;
        Panel(x0, ly, W, listH);
        _menuBox = (x0, ly, W, listH);
        bool Hidden(int i) => i - _menuScroll < 0 || i - _menuScroll >= fit;   // 넘겨서 가려진 줄은 누를 수 없다
        bool Hover((int X, int Y, int W, int H) r) => _mouseMoved && !_menuDragging && _menuPress == null && _mouseX >= r.X && _mouseY >= r.Y && _mouseX < r.X + r.W && _mouseY < r.Y + r.H;
        if (!_buttonsTried)
        {
            _buttonsTried = true;
            try { _buttons = new Buttons(_dir, _pal); }
            catch (Exception e) when (e is IOException or IndexOutOfRangeException or ArgumentOutOfRangeException) { _buttons = null; }
        }
        for (int i = 0; i < u.Bag.Count && i < _menu.Count; i++)
        {
            var (id, equipped) = u.Bag[i];
            var it = _tables.Items[id];
            if (Hidden(i)) { _menu[i] = (_menu[i].Label, _menu[i].Do, default); continue; }
            int ry = ly + 12 + (i - _menuScroll) * lineH;
            var rect = (X: x0 + 8, Y: ry - 2, W: W - 16, H: lineH);
            bool on = ItemRowEnabled(u, i, _itemMode);
            if (Hover(rect)) _menuIndex = i;
            if (i == _menuIndex) FillRect(rect.X, rect.Y, rect.W, rect.H, 0x804870C0);
            // 그림 — 무기는 칼, 옷은 갑옷, 그 밖은 주머니 단추(장비 중이면 빨강, 원작처럼)
            int icon = id < 128 && it.Kind < 32 && it.Atk > 0 ? 0 : it.Kind < 32 && id >= 128 ? 10 : 2;
            int ix = x0 + 16;
            if (_buttons is { Count: > 3 * 10 + 2 } bank)
            {
                var (px, w, h) = bank.Frame(icon, red: equipped, 0);
                int s = Math.Max(1, (lineH - 4) / h);
                BlitScaled(px, w, h, ix, ry + (lineH - 4 - h * s) / 2, s, 0, 0, _fbW, _fbH);
                ix += w * s + 12;
            }
            var nm = NameImage(181 + id, g, on ? 0xFFB8C8FF : 0xFF6878A0) ?? T(GameNames.Item(id), on ? 0xFFB8C8FF : 0xFF6878A0);
            DrawText(nm, ix, ry + (lineH - 4 - nm.H) / 2);
            string eff = _itemMode == ItemMode.Use && SpellUse(it) is { } does ? does : id < 128 && it.Atk > 0 ? $"+AP {it.Atk:000}" : id >= 128 && it.Def > 0 ? $"+DP {it.Def:000}"
                       : it.Use is 5 or 13 ? $"+HP {it.UseValue:000}" : it.Use == 11 ? $"+MP {it.UseValue:000}" : "";
            if (eff.Length > 0) { var e = T(eff, on ? 0xFFC8F0B0 : 0xFF607060); DrawText(e, Math.Max(x0 + W * 2 / 5, ix + nm.W + 8), ry + (lineH - 4 - e.H) / 2); }   // 이름이 길면(세로 화면) 그 뒤에
            _menu[i] = (_menu[i].Label, _menu[i].Do, rect);
        }
        // 공통 가방 줄 — 「공통」 표시와 가진 사람 이름
        for (int j = 0; _itemMode is ItemMode.Use or ItemMode.Equip && j < _sharedRows.Count && u.Bag.Count + j < _menu.Count; j++)
        {
            int i = u.Bag.Count + j;
            var (owner, slot) = _sharedRows[j];
            if (Hidden(i)) { _menu[i] = (_menu[i].Label, _menu[i].Do, default); continue; }
            if (slot >= owner.Bag.Count) continue;
            int id = owner.Bag[slot].Item;
            var it = _tables.Items[id];
            int ry = ly + 12 + (i - _menuScroll) * lineH;
            var rect = (X: x0 + 8, Y: ry - 2, W: W - 16, H: lineH);
            bool on = SharedRowEnabled(u, _sharedRows[j]);
            if (Hover(rect)) _menuIndex = i;
            if (i == _menuIndex) FillRect(rect.X, rect.Y, rect.W, rect.H, 0x804870C0);
            var tag = T("공통", on ? 0xFFFFE070 : 0xFF807040);
            DrawText(tag, x0 + 16, ry + (lineH - 4 - tag.H) / 2);
            int ix = x0 + 16 + tag.W + 12;
            if (_buttons is { Count: > 3 * 10 + 2 } shared)
            {
                int icon = id < 128 && it.Kind < 32 && it.Atk > 0 ? 0 : it.Kind < 32 && id >= 128 ? 10 : 2;   // 제 가방 줄과 같은 게임 그림
                var (px, w, h) = shared.Frame(icon, red: false, 0);
                int s = Math.Max(1, (lineH - 4) / h);
                BlitScaled(px, w, h, ix, ry + (lineH - 4 - h * s) / 2, s, 0, 0, _fbW, _fbH);
                ix += w * s + 12;
            }
            var nm = NameImage(181 + id, g, on ? 0xFFB8C8FF : 0xFF6878A0) ?? T(GameNames.Item(id), on ? 0xFFB8C8FF : 0xFF6878A0);
            DrawText(nm, ix, ry + (lineH - 4 - nm.H) / 2);
            string eff = _itemMode == ItemMode.Use && SpellUse(it) is { } does ? does : id < 128 && it.Kind < 32 && it.Atk > 0 ? $"+AP {it.Atk:000}" : id >= 128 && it.Kind < 32 && it.Def > 0 ? $"+DP {it.Def:000}"
                       : it.Use is 5 or 13 ? $"+HP {it.UseValue:000}" : it.Use == 11 ? $"+MP {it.UseValue:000}" : "";
            if (eff.Length > 0) { var e = T(eff, on ? 0xFFC8F0B0 : 0xFF607060); DrawText(e, Math.Max(x0 + W * 2 / 5, ix + nm.W + 8), ry + (lineH - 4 - e.H) / 2); }   // 이름이 길면(세로 화면) 그 뒤에
            var who = owner == _poolUnit ? T($"× {Pool.Count(x => x == id)}", 0xFF9098B8)   // 공통 가방은 개수
                      : NameImage(Battle.NameLine(owner), Math.Max(1, g * 3 / 4), 0xFF9098B8) ?? T(CharacterNames.Of(owner.Icon).Split('-')[0], 0xFF9098B8);
            DrawText(who, x0 + W - who.W - 24, ry + (lineH - 4 - who.H) / 2);
            _menu[i] = (_menu[i].Label, _menu[i].Do, rect);
        }
        if (_menu.Count > fit)
        {
            // 스크롤 막대 — 목록 오른쪽 가장자리에 지금 보이는 몫
            int barY = ly + 10, barH = lineH * fit, thumb = Math.Max(fs, barH * fit / _menu.Count), at = (barH - thumb) * _menuScroll / Math.Max(1, _menu.Count - fit);
            FillRect(x0 + W - 12, barY, 6, barH, 0x80000000);
            FillRect(x0 + W - 12, barY + at, 6, thumb, 0xE0FFE070);
        }
        var mode = T(_itemMode switch { ItemMode.Use => "사용", ItemMode.Give => "건네주기", ItemMode.Equip => "장비", _ => "버리기" }, 0xFFFFE070);
        DrawText(mode, x0 + W - mode.W - 16, ly + listH - mode.H - 8);
    }

    /// <summary>폰 세로 아이템 창의 사람 카드 — 얼굴 · 이름 · 직업 · 레벨 · 경험, HP · MP 막대, 능력 여섯 칸(한글 이름, 시안).</summary>
    private void DrawItemCard(Unit u, int x, int y, int w, int h)
    {
        double ui = _clientW / 390.0;
        int U(double v) => (int)Math.Round(v * ui);
        FillRect(x, y, w, h, 0xFF1C2850);
        FillRect(x, y, w, Math.Max(2, U(2)), 0xFFC8A040);
        int m = U(12), boxS = U(76), inner = x + m;
        FillRect(inner, y + m, boxS, boxS, 0xFF141A33);
        if (Face(u.Icon) is { Count: > 0 } faces)
        {
            var f = faces[0];
            double s = Math.Min((boxS - 4.0) / f.W, (boxS - 4.0) / f.H);
            int fw = (int)(f.W * s), fh = (int)(f.H * s);
            BlitFit(f.Px, f.W, f.H, inner + (boxS - fw) / 2, y + m + (boxS - fh) / 2, fw, fh);
        }
        int rx = inner + boxS + m, rw = x + w - m - rx;
        var name = NameImage(Battle.NameLine(u), Math.Max(1, U(18) / Font16.Size), 0xFFE8C870) ?? Text.Render(CharacterNames.Of(u.Icon).Split('-')[0], U(18), 0xFFE8C870);
        DrawText(name, rx, y + m);
        var cls = Text.Render($"{GameNames.Class(u.Class)}  Lv {u.Level}  경험 {u.Exp}/{_battle.LevelUpExp}", U(12), 0xFFC4CAE6, bold: false);
        DrawText(cls, rx, y + m + name.H + U(2));
        void Bar(string label, int now, int max, uint color, int by)
        {
            var l = Text.Render(label, U(12), 0xFFEEF0FF);
            var n = Text.Render($"{now}/{max}", U(12), 0xFFEEF0FF, bold: false);
            int bx = rx + l.W + U(6), bw = Math.Max(10, rw - l.W - n.W - U(12)), bh = U(8);
            DrawText(l, rx, by);
            FillRect(bx, by + (l.H - bh) / 2, bw, bh, 0xFF141A33);
            if (max > 0) FillRect(bx, by + (l.H - bh) / 2, bw * Math.Clamp(now, 0, max) / max, bh, color);
            DrawText(n, x + w - m - n.W, by);
        }
        int barY = y + m + boxS - 2 * U(18);
        Bar("HP", u.Hp, u.MaxHp, 0xFFF0D040, barY);
        Bar("MP", u.Mp, u.MaxMp, MpColor, barY + U(18));
        var cells = new (string Label, int Value)[] { ("공격", u.Atk), ("방어", u.Def), ("이동", u.Move), ("명중", u.Hit), ("회피", u.Evade), ("속도", u.Speed) };
        int gridY = y + m + boxS + U(8), gap = U(4), cw = (w - 2 * m - 2 * gap) / 3, ch = U(36);
        for (int k = 0; k < cells.Length; k++)
        {
            int cx = inner + k % 3 * (cw + gap), cy = gridY + k / 3 * (ch + gap);
            FillRect(cx, cy, cw, ch, 0xFF141A33);
            var l = Text.Render(cells[k].Label, U(12), 0xFFC4CAE6, bold: false);
            var v = Text.Render(cells[k].Value.ToString(), U(16), 0xFFEEF0FF);
            DrawText(l, cx + U(8), cy + (ch - l.H) / 2);
            DrawText(v, cx + cw - v.W - U(8), cy + (ch - v.H) / 2);
        }
    }

    private bool CanEquip(Unit u, ItemInfo it) => _battle.ClassOf(u) is not { } c || c.EquipKinds.Contains(it.Kind);

    /// <summary>장비 — 같은 쪽(무기 &lt; 128 · 옷 128~)에 끼던 것을 풀고 낀다.</summary>
    private void Equip(Unit u, int slot)
    {
        bool weapon = u.Bag[slot].Item < 128;
        for (int i = 0; i < u.Bag.Count; i++)
            if (u.Bag[i].Equipped && u.Bag[i].Item < 128 == weapon) u.Bag[i] = (u.Bag[i].Item, false);
        u.Bag[slot] = (u.Bag[slot].Item, true);
        _battle.Recompute(u);
    }

    /// <summary>쓸 수 있는 가운데 칸 — 범위 안에 대상이 하나라도 있는 칸.</summary>
    private List<(int X, int Y)> ItemCenters(Unit u, ItemInfo it)
    {
        var ai = new BattleAi(_battle);
        return ai.ItemCenters(u, it).Where(c => ai.ItemTargets(u, it, c).Count > 0).ToList();
    }

    /// <summary>「사용」 목록에 공격력 대신 보일 사용 효과 — 무기도 쓸 수 있다는 것이 보이게(w-225). 회복 · MP 는 원래 글(+HP · +MP), 못 쓰는 것은 null.</summary>
    private static string? SpellUse(ItemInfo it) => it.Use switch
    {
        5 or 13 => $"+HP {it.UseValue:000}",
        8 => $"역량 +{it.UseValue}",
        9 => $"내력 +{it.UseValue}",
        10 => $"속도 +{it.UseValue}",
        14 => SpellNames.Of(27),
        20 or 21 or 24 => SpellNames.Of(it.UseValue),
        22 => SpellNames.Of(22),
        23 => SpellNames.Of(23),
        _ => null,
    };

    private void BeginItemTarget(Unit u, int slot, MenuStage from)
    {
        if (_tables == null) return;
        _menuGlyphs.Clear(); _menuIcons.Clear();
        var it = _tables.Items[u.Bag[slot].Item];
        var cells = ItemCenters(u, it);
        if (cells.Count == 0) cells = new BattleAi(_battle).ItemCenters(u, it);   // 닿는 대상이 없다 — 쓰는 거리만 보여 준다
        BeginTarget(u, cells, -1, from);
        _pendingItem = slot;
    }

    /// <summary>
    /// 우리 편이 물건을 쓴다 — 회복 · 마법 물건은 컴퓨터와 같은 <see cref="UseItem"/>, 그 밖은 그 자리에서 대상마다 효과와 알림.
    /// </summary>
    private void UsePlayerItem(Unit u, int slot, (int X, int Y) center, Action after)
    {
        if (_tables == null || slot >= u.Bag.Count) { after(); return; }
        var it = _tables.Items[u.Bag[slot].Item];
        switch (it.Use)
        {
            case 5 or 13 or 20 or 21 or 24:
                _ai = new BattleAi(_battle);
                UseItem(u, slot, center, after);
                return;
            case 14 or 22:
                CastSpell(u, it.Use == 14 ? 27 : 22, center, after, fromItem: true);
                return;
        }
        var targets = new BattleAi(_battle).ItemTargets(u, it, center);
        var notes = new List<Notice>();
        int v = it.UseValue;
        foreach (var t in targets)
        {
            string? text = it.Use switch
            {
                6 => Cure(t, 3, " 독이 풀림"),
                7 => Cure(t, 4, " 마비가 풀림"),
                8 => Raise(() => t.BaseAtk += v, $" 역량 +{v}"),
                9 => Raise(() => t.BaseDef += v, $" 내력 +{v}"),
                10 => Raise(() => t.Speed += v, $" 속도 +{v}"),
                11 => Raise(() => t.Mp = Math.Min(t.MaxMp, t.Mp + v), $" MP {v} 회복"),
                12 => Raise(() => t.Status[2] = 2 + _battle.Rng.Next(4), " 속도 증가"),
                15 => Raise(() => t.Status[1] = 2 + _battle.Rng.Next(4), " 방어력 증가"),
                16 => Raise(() => t.Status[0] = 2 + _battle.Rng.Next(4), " 공격력 증가"),
                17 => Raise(() => Battle.RaiseMaxHp(t, v), $" 최대 HP +{v}"),
                18 => Raise(() => Battle.RaiseMaxMp(t, v), $" 최대 MP +{v}"),
                19 => Raise(() => t.Move += v, $" 이동력 +{v}"),
                _ => null,
            };
            _battle.Recompute(t);
            if (text != null) notes.Add(new Notice(text, Battle.NameLine(t)));
        }
        if (ConsumedItem(it.Use) && slot < u.Bag.Count) u.Bag.RemoveAt(slot);
        _battle.Recompute(u);
        ShowNotices(notes, after);

        static string Raise(Action a, string text) { a(); return text; }
        static string? Cure(Unit t, int k, string text) { if (t.Status[k] == 0) return null; t.Status[k] = 0; return text; }
    }
}

/// <summary>
/// 전송술(마법 23, sub_2218A · sub_22253) — 1단계 사거리 안 우리 편 한 명, 2단계 그 사람이 갈 빈 칸. MP 를 내고 옮긴 뒤 경험(대상 레벨' × 10).
/// </summary>
internal sealed partial class GameWindow
{
    private Unit? _teleportWho;

    /// <summary>전송법장(물건 쓰임 23)으로 옮기는 중 — MP 를 내지 않는다.</summary>
    private bool _teleportByItem;

    private void BeginTeleportDest(Unit caster, Unit who)
    {
        var cells = new List<(int X, int Y)>();
        for (int y = 0; y < _scene.Height; y++)
            for (int x = 0; x < _scene.Width; x++)
                if (_battle.CanWarpTo(who, x, y)) cells.Add((x, y));
        BeginTarget(caster, cells, 23, _targetFrom);
        _teleportWho = who;
    }

    private void Teleport(Unit caster, Unit who, (int X, int Y) to, Action after)
    {
        _teleportWho = null;
        if (!_teleportByItem) _battle.PayMp(caster, 23);
        _teleportByItem = false;
        // 편집기에서 바깥 이펙트를 짝지었으면 그것을, 아니면 원작 연출(sub_22253 — 떠나는 칸 · 갈 칸, w-221)
        if (SpellFxMap.For(_dir, 23) != null)
            PlaySpellFx(23, [(who.X, who.Y)], () => { (who.X, who.Y, who.FromX, who.FromY) = (to.X, to.Y, to.X, to.Y); Done(); });
        else PlayTeleport(who, to, both: true, Done);

        void Done()
        {
            var notes = new List<Notice> { new(" 전송", Battle.NameLine(who)) };
            notes.AddRange(_battle.GainExp(caster, _battle.SpellExp(caster, 23, [new SpellResult(who, true, 0, false)])));
            ShowNotices(notes, after);
        }
    }
}
