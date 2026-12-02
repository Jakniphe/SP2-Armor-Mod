using UnityEngine;
using UnityEngine.UI;

namespace ArmorFragments.UI
{
    // Put on a row with a typing box. A box made, or shown, inside a panel that was being laid out can keep a size and text from before the
    // layout (drawn too big) until something redraws it, such as the mouse passing over it. For the first frames after the row appears this
    // marks its layout and its graphics (text included) to be worked out again, so it is drawn at its real size at once.
    internal sealed class RedrawWhenShown : MonoBehaviour
    {
        private const int Frames = 2;
        private int left;

        public static void On(Component row)
        {
            if (row == null) return;
            GameObject target = row.gameObject;
            if (target.GetComponent<RedrawWhenShown>() == null) target.AddComponent<RedrawWhenShown>();
        }

        private void OnEnable()
        {
            left = Frames;
        }

        private void LateUpdate()
        {
            if (left <= 0) return;
            left--;
            RectTransform rect = transform as RectTransform;
            if (rect != null) LayoutRebuilder.MarkLayoutForRebuild(rect);
            foreach (Graphic graphic in GetComponentsInChildren<Graphic>(false))
                graphic.SetAllDirty();
            foreach (TMPro.TMP_Text text in GetComponentsInChildren<TMPro.TMP_Text>(false))
                text.ForceMeshUpdate();
        }
    }
}
