using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace AaronJung.LanCast.UI
{
    public class LanCastDialogRow : MonoBehaviour
    {
        [SerializeField] private Image icon;
        [SerializeField] private TMP_Text text;

        public void Set(DialogRow row)
        {
            this.text.text = row.Text;

            this.icon.sprite = row.Icon;
            this.icon.enabled = row.Icon != null;
        }
    }
}
