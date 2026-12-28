using System;
using System.Diagnostics;
using System.Threading;
using System.Windows;

namespace SkonDeck
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            // Claude Code 상태줄로 불렸을 때: 사용량 숫자만 저장하고 바로 끝낸다(화면 없음)
            if (Array.Exists(args, a => string.Equals(a, "--claude-statusline", StringComparison.OrdinalIgnoreCase)))
                return ClaudeUsage.RunStatusline();

            // WPF 자체 터치 처리를 끈다. 터치는 DeckWindow가 직접 받는다(커서가 움직이지 않게).
            AppContext.SetSwitch("Switch.System.Windows.Input.Stylus.DisableStylusAndTouchSupport", true);

            using var mutex = new Mutex(true, "skondeck-single-instance", out bool first);
            if (!first)
            {
                MessageBox.Show("skondeck이 이미 실행 중이에요. 작업 표시줄 오른쪽 아이콘에서 확인해 주세요.", "skondeck");
                return 0;
            }

            Log.Write($"시작 (버전 {typeof(Program).Assembly.GetName().Version})");
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.DispatcherUnhandledException += (_, e) =>
            {
                Log.Write("처리하지 못한 오류: " + e.Exception);
                e.Handled = true;
            };

            var window = new DeckWindow();
            var tray = new TrayIcon(window);
            app.Exit += (_, _) => { tray.Dispose(); Log.Write("종료"); };
            window.Show();
            Updater.StartAutoCheck();
            AutoStart.FixPath();
            app.Run();
            return 0;
        }
    }
}
