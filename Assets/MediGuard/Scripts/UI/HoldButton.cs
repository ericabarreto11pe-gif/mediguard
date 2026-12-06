using UnityEngine;
using UnityEngine.EventSystems;

namespace MediGuard.UI
{
    /// <summary>
    /// Press-and-hold button (manual driving pad): <see cref="IsHeld"/> stays true while the
    /// pointer is down on the element.
    /// </summary>
    public class HoldButton : MonoBehaviour, IPointerDownHandler, IPointerUpHandler, IPointerExitHandler
    {
        public bool IsHeld { get; private set; }

        public void OnPointerDown(PointerEventData e) => IsHeld = true;
        public void OnPointerUp(PointerEventData e) => IsHeld = false;
        public void OnPointerExit(PointerEventData e) => IsHeld = false;
        private void OnDisable() => IsHeld = false;
    }
}
