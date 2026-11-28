// authoritative 任务-tab selection signal.
//
// CustomUI's tab system activates exactly one tab page content object. A MonoBehaviour on that
// object therefore receives OnEnable when the player selects 任务 and OnDisable when they leave it,
// regardless of whether the tab header button's listener survives CustomUI's own rewiring. The
// component holds no state and no GameItem/GameInventory reference: it forwards the transition to
// TerminalWindow, which owns the jobs-page flag and the refresh.
using UnityEngine;

namespace AE2DeepSpace.UI
{
    internal sealed class JobsPageActivator : MonoBehaviour
    {
        private void OnEnable()
        {
            TerminalWindow.NotifyJobsPageActive(true);
        }

        private void OnDisable()
        {
            TerminalWindow.NotifyJobsPageActive(false);
        }
    }
}
