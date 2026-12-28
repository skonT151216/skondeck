using System;
using System.Diagnostics;
using System.IO;
using WF = System.Windows.Forms;

namespace SkonDeck
{
    /// <summary>작업 표시줄 오른쪽(알림 영역) 아이콘과 메뉴.</summary>
    internal sealed class TrayIcon : IDisposable
    {
        private readonly WF.NotifyIcon _icon;

        public TrayIcon(DeckWindow window)
        {
            // 자주 쓰는 것만 둔다. 설정 내보내기·가져오기, 설정 폴더, 기록, 상태줄 연결 등은 편집 화면 "관리" 칸에 있다.
            var menu = new WF.ContextMenuStrip();
            menu.Items.Add("편집하기", null, (_, _) => window.Dispatcher.Invoke(() => window.OpenEditor(false)));
            menu.Items.Add("엣지 화면 다시 찾기", null, (_, _) => window.Dispatcher.Invoke(window.Reposition));
            var lockItem = new WF.ToolStripMenuItem("덱·칸 자리 잠그기");
            lockItem.Click += (_, _) => window.Dispatcher.Invoke(() => window.SetLocked(!window.IsLocked));
            menu.Items.Add(lockItem);
            var startItem = new WF.ToolStripMenuItem("Windows를 켤 때 skondeck 켜기");
            startItem.Click += (_, _) =>
            {
                bool on = !AutoStart.IsOn;
                string? err = AutoStart.Set(on);
                window.Dispatcher.Invoke(() => window.Toast(err ?? (on ? "이제 Windows를 켜면 skondeck도 켜져요." : "Windows를 켤 때 skondeck이 켜지지 않게 했어요.")));
            };
            menu.Items.Add(startItem);
            menu.Opening += (_, _) =>
            {
                lockItem.Checked = window.Dispatcher.Invoke(() => window.IsLocked);
                startItem.Checked = AutoStart.IsOn;
            };
            menu.Items.Add(new WF.ToolStripSeparator());
            menu.Items.Add($"업데이트 확인 (지금 {Updater.CurrentText})", null, (_, _) => window.Dispatcher.Invoke(async () => await Updater.CheckAndAskAsync(manual: true)));
            menu.Items.Add(new WF.ToolStripSeparator());
            menu.Items.Add("종료", null, (_, _) => window.Dispatcher.Invoke(() => System.Windows.Application.Current.Shutdown()));

            _icon = new WF.NotifyIcon
            {
                Icon = AppIcon.Tray(),
                Text = "skondeck",
                ContextMenuStrip = menu,
                Visible = true,
            };
            _icon.DoubleClick += (_, _) => window.Dispatcher.Invoke(() => window.OpenEditor(false));
        }

        internal static void ConnectClaude(DeckWindow window)
        {
            var answer = System.Windows.MessageBox.Show(
                "Claude Code 설정 파일(사용자 폴더\\.claude\\settings.json)에 skondeck 상태줄을 추가할까요?\n\n"
                + "바꾸기 전에 같은 폴더에 백업을 만들어요. 다른 상태줄이 이미 있으면 바꾸지 않아요.\n"
                + "예전 위치(zip 시험판)의 skondeck과 연결돼 있으면 지금 skondeck으로 고쳐요.",
                "skondeck", System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Question);
            if (answer != System.Windows.MessageBoxResult.Yes) return;
            string result = ClaudeCodeSetup.Connect();
            System.Windows.MessageBox.Show(result, "skondeck");
            window.RefreshClaude();
        }

        internal static void Open(string file, string args)
        {
            try { Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = true }); }
            catch (Exception ex) { Log.Write($"열기 실패: {file} {args}: {ex.Message}"); }
        }

        private static string Quote(string s) => $"\"{s}\"";

        public void Dispose()
        {
            _icon.Visible = false;
            _icon.Dispose();
        }
    }
}
