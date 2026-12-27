using System.Drawing;
using System.Windows.Forms;

namespace Fd2;

/// <summary>PC 의 버그 리포트 창 — 게임 꼴 창(<see cref="GameDialog"/>)에 여러 줄 글 칸(한글 IME · 붙여 넣기 · 여러 줄이 그대로 된다). 게임 창을 주인으로 뜬다.</summary>
internal sealed partial class GameWindow
{
    private partial void AskBugText(string summary, Action<string> send)
    {
        if (Offscreen) { Toast("화면 밖 시험에서는 버그 리포트 창을 띄우지 않습니다"); return; }
        using var dlg = new GameDialog("버그 리포트", 560);
        dlg.Content.Controls.Add(dlg.MakeLabel("무엇이 어떻게 잘못됐는지 적어 주세요(어디서 · 무엇을 했더니 · 어떻게 됐나).", wrap: 540));
        var box = new TextBox
        {
            Multiline = true, ScrollBars = ScrollBars.Vertical, AcceptsReturn = true, MaxLength = BugMaxText, Dock = DockStyle.Fill,
            BackColor = GameDialog.Panel, ForeColor = GameDialog.Ink, BorderStyle = BorderStyle.FixedSingle,
            Height = dlg.Px(200), Margin = new Padding(0, dlg.Px(6), 0, dlg.Px(6)),
        };
        dlg.Content.Controls.Add(box);
        // 함께 보내는 것 — 줄을 나눠 다 보이게(예전엔 높이를 정해 두어 잘렸다, 사용자 요청)
        dlg.Content.Controls.Add(dlg.MakeLabel(summary, dim: true, wrap: 540));
        bool ok = false;
        dlg.Footer.Controls.Add(dlg.MakeButton(MyBugsLabel, OpenMyBugs));   // 쓰던 글은 그대로 두고 위에 뜬다
        dlg.Footer.Controls.Add(dlg.MakeButton("취소", dlg.Close));
        dlg.Footer.Controls.Add(dlg.MakeButton("보내기", () => { ok = true; dlg.Close(); }));
        dlg.Shown += (_, _) => box.Focus();
        dlg.ShowOver(_hwnd);
        if (ok && box.Text.Trim().Length > 0) send(box.Text);
    }

    private partial void ShowMyBugs(Task<string> text)
    {
        using var dlg = new GameDialog("내 리포트", 620);
        var box = new TextBox
        {
            Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, Text = "불러오는 중…", TabStop = false,
            BackColor = GameDialog.Panel, ForeColor = GameDialog.Ink, BorderStyle = BorderStyle.FixedSingle, Height = dlg.Px(360),
        };
        dlg.Content.Controls.Add(box);
        dlg.Footer.Controls.Add(dlg.MakeButton("닫기", dlg.Close));
        dlg.Shown += async (_, _) =>
        {
            string got = await text;
            if (!box.IsDisposed) box.Text = got.Replace("\r\n", "\n").Replace("\n", "\r\n");
        };
        dlg.ShowOver(Form.ActiveForm?.Handle ?? _hwnd);
    }
}
