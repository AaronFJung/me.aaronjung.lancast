using System.Collections.Generic;
using UnityEngine;

namespace AaronJung.LanCast
{
    // Buttons, selects, toggles and submenus for the browser's controls drawer. Every enabled menu that no other menu opens as a submenu
    // is shown at the top level, one after another. Enabling and disabling the GameObject shows and hides its controls, without touching
    // the cameras. A menu that another menu opens as a submenu only shows inside it, and its row is hidden while the menu is disabled.
    [AddComponentMenu("LAN Cast/LAN Cast Menu")]
    public class LanCastMenu : MonoBehaviour
    {
        [Tooltip("What its submenu's Back row says: Back to Title. Empty uses the GameObject's name.")]
        public string Title;

        public List<LanCastControl> Controls = new();

        internal string DisplayTitle => string.IsNullOrWhiteSpace(this.Title) ? this.gameObject.name : this.Title;

        // Call after changing Controls from code, so the pages get the new list.
        public void Refresh()
        {
            LanCast.MenusChanged();
        }

        private void OnEnable()
        {
            LanCast.AddMenu(this);
        }

        private void OnDisable()
        {
            LanCast.RemoveMenu(this);
        }

        // Edits in the inspector while playing reach the pages.
        private void OnValidate()
        {
            if (Application.isPlaying && this.isActiveAndEnabled)
            {
                LanCast.MenusChanged();
            }
        }
    }
}
