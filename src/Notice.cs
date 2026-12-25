using UnityEngine;
using UnityEngine.Events;

namespace BorrowMimic
{
    /// <summary>
    /// Asks once, in the main menu, whether the mimic may use this player's voice.
    /// Until the player has answered, nothing of the microphone is used.
    /// </summary>
    internal class Notice : MonoBehaviour
    {
        private const string TextEn = "A monster in this mod repeats what the players have said, in their own voices.\n\nShort recordings of what you say in a level go to the players in your room only. They are never saved and are gone when the match ends.\n\nMay it use your voice?";
        private const string TextTr = "Bu moddaki canavar, oyuncuların söylediklerini onların kendi sesiyle tekrarlar.\n\nBölümde söylediklerinden kısa kayıtlar yalnızca odandaki oyunculara gider. Diske kaydedilmez, maç bitince silinir.\n\nSenin sesini de kullanabilir mi?";

        private float _open;

        private void Update()
        {
            if (Plugin.NoticeAnswered.Value) { Destroy(this); return; }
            var menu = MenuManager.instance;
            var page = menu ? menu.currentMenuPage : null;
            bool ready = page && page.menuPageIndex == MenuPageIndex.Main && page.currentPageState == MenuPage.PageState.Active;
            _open = ready ? _open + Time.unscaledDeltaTime : 0f;
            if (_open < 1f) return;
            _open = float.NegativeInfinity; // asks again only if this page is left without an answer
            bool turkish = Application.systemLanguage == SystemLanguage.Turkish;
            var popUp = GetComponent<MenuButtonPopUp>() ?? gameObject.AddComponent<MenuButtonPopUp>();
            popUp.option1Event = new UnityEvent();
            popUp.option2Event = new UnityEvent();
            popUp.option1Event.AddListener(() => Answer(true));
            popUp.option2Event.AddListener(() => Answer(false)); // the Back key counts as no, too
            menu.PagePopUpTwoOptions(popUp, "BorrowMimic", null, new Color(1f, 0.55f, 0.1f), turkish ? TextTr : TextEn, null, turkish ? "Evet" : "Yes", null, turkish ? "Hayır" : "No", null, true);
        }

        private static void Answer(bool share)
        {
            Plugin.ShareMyVoice.Value = share;
            Plugin.NoticeAnswered.Value = true;
            Plugin.Log.LogInfo("The voice of this player may be used: " + share);
        }
    }
}
