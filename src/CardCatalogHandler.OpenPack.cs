using System;
using UnityEngine.UI;
using Il2CppYgomGame.CardList;

namespace DuelLinksAccess
{
    /// <summary>
    /// The card list after opening packs or a structure deck. It shares its
    /// class with the card pickers, but there is nothing to pick: the cards
    /// are only shown, and Enter moves on.
    ///
    /// With SR or UR cards in the packs the game hides its back button and
    /// offers a button to a list of only those cards; otherwise back is the
    /// way out.
    /// </summary>
    public partial class CardCatalogHandler
    {
        /// <summary>Whether the list shows cards just obtained.</summary>
        private bool IsObtainedList()
        {
            var mode = GetCurrentMode();
            return mode == CardListViewController.MODE.OpenPack
                || mode == CardListViewController.MODE.OpenPackRare
                || mode == CardListViewController.MODE.OpenStructure;
        }

        /// <summary>Opening line: what is listed and which keys apply.</summary>
        private string DescribeObtainedList()
        {
            string key = "catalog_entered_obtained";
            try
            {
                if (GetCurrentMode() == CardListViewController.MODE.OpenPackRare)
                    key = _vc.openPackRareType == CardListViewController.OP_RARE_TYPE.UR
                        ? "catalog_entered_obtained_ur" : "catalog_entered_obtained_sr";
            }
            catch (Exception ex)
            {
                DebugLogger.Log(LogCategory.Handler, "CardCatalog",
                    $"Obtained list type unknown: {ex.Message}");
            }
            return Loc.Get(key);
        }

        /// <summary>
        /// Moves on from the list: to the SR / UR list if there is one, to
        /// the buttons when the game asks to keep or redraw the result, and
        /// back to where the packs were opened otherwise.
        /// </summary>
        private void ContinueFromObtainedList()
        {
            try
            {
                bool next = _vc.isNextOpenPack();
                bool choice = !next && _vc.isGachaFooterNeeded();
                DebugLogger.Log(LogCategory.Handler, "CardCatalog",
                    $"Continue: mode={GetCurrentMode()}, next list={next}, redraw choice={choice}");

                if (choice)
                {
                    EnterMenuMode();
                    return;
                }

                ScreenReader.Say(Loc.Get("catalog_obtained_continue"));
                if (!next)
                {
                    GoBack();
                    return;
                }

                var button = _vc.openPackButton?.GetComponentInChildren<Button>(false);
                if (button != null && button.interactable) button.onClick.Invoke();
                else _vc.OpenPackRareClicked();
            }
            catch (Exception ex)
            {
                MelonLoader.MelonLogger.Msg($"[CardCatalog] Continue failed: {ex.Message}");
                ScreenReader.Say(Loc.Get("deck_operation_error"));
            }
        }

        /// <summary>Whether the card was not in the collection before.</summary>
        private bool IsNewCard(int mrk)
        {
            try { return _vc.newCard?.Contains(mrk) == true; }
            catch { return false; }
        }
    }
}
