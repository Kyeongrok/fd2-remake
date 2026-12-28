using Fd2.Data;

namespace Fd2;

/// <summary>
/// 전직 연출(sub_2FB2C) — 교회에서 전직하면 곡 16 과 함께, 움직이는 배경(BG.DAT 0 · 1 · 2) 앞에 전직 전 모습의 서기 모션이 오른쪽에서 미끄러져 들어와
/// 서 있다가 화면이 하얘지고, 전직 후 모습이 나타난다. 끝 연출(<see cref="Shot"/>)과 같은 320x200 한 장에 그린다. 누르면 통째로 건너뛴다.
/// </summary>
internal sealed partial class GameWindow
{
    /// <summary>전직 연출의 곡 — sub_2AA00 의 sub_25977(16, 1).</summary>
    private const int MusicClassChange = 16;

    /// <summary>미끄러져 들어오는 아홉 그림의 한 장 시간 — 원작은 기다림 없이 기계 빠르기로 그려서 짐작.</summary>
    private const double SlideStep = 0.04;

    /// <summary>전직 연출이 끝나면 할 일 — null 이면 지금 컷들은 끝 연출이다.</summary>
    private Action? _filmAfter;

    private void StartClassFilm(int before, int after, Action done)
    {
        var from = StandOf(CharacterNames.SpriteOf(before, _icons.RoyalsMoved));
        var to = StandOf(CharacterNames.SpriteOf(after, _icons.RoyalsMoved));
        if (from == null || to == null) { done(); return; }

        // 배경은 한 그림마다 다음 장(0 → 1 → 2 → 0), 사람은 컷마다 머무름 틱만큼 — sub_2FE14
        void Scene(Motion m, int back, double t, int dx = 0)
        {
            Clear();
            if (Back(back % 3) is { } bg) EBlit(bg, EW, bg.Length / EW, 0, 50);
            EMotion(m, MotionFrameAt(m, t, loop: true), dx);
        }
        const int Slide = 9, Stay = 16, White = 20, Show = 24;
        _shots =
        [
            new Shot(EFade, _ => Clear()),
            // 오른쪽 80 점 밖에서 열 점씩 제자리까지, 팔레트에서 48 · 42 … 0 을 빼며(점점 밝게)
            new Shot(Slide * SlideStep, t =>
            {
                int k = Slide - 1 - Math.Min(Slide - 1, (int)(t / SlideStep));
                Scene(from, Slide - 1 - k, 0, k * 10);
                _eLight = -6 * k / 63.0;
            }),
            new Shot(Stay * ETick, t => Scene(from, Slide + (int)(t / ETick), t)),
            // 마지막 그림이 멈춘 채 10ms 마다 팔레트에 3 씩 더해 하얘진다
            new Shot(White * 0.01, t =>
            {
                Scene(from, Slide + Stay - 1, (Stay - 1) * ETick);
                _eLight = Math.Min(White - 1, (int)(t / 0.01)) * 3 / 63.0;
            }),
            new Shot(Show * ETick, t => Scene(to, 1 + (int)(t / ETick), t)),
            new Shot(EFade, t => { Scene(to, Show, (Show - 1) * ETick); _eLight = -t / EFade; }),
        ];
        _filmAfter = done;
        _shot = -1;
        _screen = Screen.Ending;
        SetMusic(MusicClassChange);
        NextShot();
    }

    /// <summary>전직 연출이면 끝내고 교회로 돌아간다 — 끝 연출이면 아무 일 없이 false.</summary>
    private bool EndFilm()
    {
        if (_filmAfter is not { } done) return false;
        _filmAfter = null;
        _shots = null;
        _screen = Screen.Game;
        SetMusic(MusicChurch);
        done();
        return true;
    }
}
