using System;
using QuadVitals.Core;

namespace QuadVitals.Settings
{
    internal sealed partial class SettingsWindow
    {
        /// <summary>
        /// A second launch asked for a page or a panel while this window was already open. Page
        /// requests close whatever panel is on top; otherwise the requested page would stay hidden
        /// behind it and the click would look ignored.
        /// </summary>
        public void ApplyIntent(DashboardIntentKind kind)
        {
            switch (kind)
            {
                case DashboardIntentKind.None:
                    return;
                case DashboardIntentKind.Overview:
                    ShowPageOverPanel("overview");
                    return;
                case DashboardIntentKind.Elements:
                    ShowPageOverPanel("elements");
                    return;
                case DashboardIntentKind.About:
                    ShowPageOverPanel("about");
                    return;
                case DashboardIntentKind.Feedback:
                    ShowPanelOverCurrent(ShowFeedback);
                    return;
                case DashboardIntentKind.General:
                    ShowPanelOverCurrent(ShowGeneralSettings);
                    return;
                case DashboardIntentKind.AgentStatus:
                    ShowPanelOverCurrent(ShowAgentStatus);
                    return;
                case DashboardIntentKind.Close:
                    // 托盘退出要求整个软件退出：窗口关闭就是进程结束（ShutdownMode=OnMainWindowClose）。
                    Close();
                    return;
            }
        }

        private void ShowPageOverPanel(string key)
        {
            if (IsOverlayOpen) CloseOverlay();
            ShowPage(key);
        }

        private void ShowPanelOverCurrent(Action show)
        {
            if (IsOverlayOpen) CloseOverlay();
            show();
        }

    }
}
