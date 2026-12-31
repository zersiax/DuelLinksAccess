using System;
using System.Collections.Generic;
using UnityEngine;
using Il2CppYgomGame.CardList;
using Il2CppYgomGame.Deck;
using Il2CppYgomGame.Single;
using Il2CppYgomGame.Utility;

namespace DuelLinksAccess
{
    /// <summary>
    /// Keyboard-driven ticket exchange accessibility handler.
    /// Provides card browsing, selection, and exchange confirmation
    /// for CardGetterViewController (ticket exchange, card trader, etc.).
    /// </summary>
    public class TicketExchangeHandler
    {
        #region Fields

        private CardGetterViewController _vc;
        private bool _wasActive;
        private string _lastVcGoName = "";

        private int _focusIndex;

        // Card list from the exchange — stored as card IDs (mrk values)
        private readonly List<int> _cardIds = new();

        // Parallel to _cardIds: the Kirarity (rarity + kira treatment) of each
        // card, kept strictly in lockstep. Selecting a card MUST feed the game
        // the exact CardAndRarity it handed us — both Mrk AND Kirarity.
        // Reconstructing from the mrk alone leaves Kirarity=0; the exchange then
        // submits a malformed card and the game hard-resets to the title screen
        // ("An error has occurred") right after TRADE is confirmed.
        // cardExchangeList carries only mrk (no rarity), so entries from that
        // source store 0.
        private readonly List<long> _cardKirarities = new();

        // Cooldown
        private float _operationCooldown;
        private const float OperationCooldownTime = 0.5f;

        // Delayed initial scan
        private float _initialScanDelay;
        private bool _initialScanDone;
        private int _initialScanAttempts;

        // Post-exchange stale-list guard. DecideClicked()/exchangeButton open
        // a confirm dialog that DialogHandler drives entirely on its own —
        // this handler has no callback for when it resolves. Without this,
        // a just-traded card stays in _cardIds at its old index; selecting
        // it again feeds an already-consumed card into native game calls.
        // (2026-07-22 tester log: traded Needle Sunfish, the list still
        // showed it at the same position afterward, re-selecting it
        // preceded the app resetting to the Logo/Title screens.)
        private bool _awaitingExchangeResult;
        private bool _exchangeDialogSeen;

        // F: filter/sort menu; Ctrl+F: text search dialog.
        private readonly FilterSortMenu _filterMenu = new();
        private float _lastUpdateAt = -1f;
        private string _lastFilterStatus;

        #endregion

        #region Properties

        /// <summary>
        /// Whether the handler is actively managing a ticket exchange screen.
        /// </summary>
        public bool IsActive { get; private set; }

        #endregion

        #region Public Methods

        /// <summary>
        /// Called each frame from Main.UpdateHandlers().
        /// </summary>
        public void Update()
        {
            if (_operationCooldown > 0f)
                _operationCooldown -= Time.deltaTime;

            // CardGetterViewController can appear on various screens.
            // We detect it by trying to cast the top content VC.
            var vc = TryGetCardGetterVC();
            if (vc == null)
            {
                if (_wasActive) Deactivate();
                return;
            }

            string goName = vc.gameObject?.name ?? "";
            if (!_wasActive || goName != _lastVcGoName)
            {
                Activate(vc, goName);
            }

            if (!_initialScanDone)
            {
                _initialScanDelay -= Time.deltaTime;
                if (_initialScanDelay <= 0f)
                    DoInitialScan();
                return;
            }

            // A dialog (text search, filter, sort, or trade confirm) paused
            // this handler for >0.5s; refresh the filtered list on return.
            float now = Time.unscaledTime;
            if (_lastUpdateAt >= 0f && now - _lastUpdateAt > 0.5f)
                ResumeAfterDialog();
            _lastUpdateAt = now;

            if (_awaitingExchangeResult)
                CheckPostExchangeRefresh();

            ProcessInput();
        }

        #endregion

        #region Lifecycle

        private void Activate(CardGetterViewController vc, string goName)
        {
            _vc = vc;
            _lastVcGoName = goName;
            _wasActive = true;
            IsActive = true;
            _focusIndex = 0;
            _initialScanDone = false;
            _initialScanDelay = 1.0f;
            _initialScanAttempts = 0;
            _awaitingExchangeResult = false;
            _exchangeDialogSeen = false;
            _filterMenu.Close();
            _lastUpdateAt = -1f;
            _lastFilterStatus = null;

            DebugLogger.Log(LogCategory.Handler, "TicketExchange",
                $"Activated (mode={GetModeName()}), waiting for initial scan...");
        }

        private void ResumeAfterDialog()
        {
            int countBefore = _cardIds.Count;
            int prevMrk = (countBefore > 0 && _focusIndex >= 0 && _focusIndex < countBefore)
                ? _cardIds[_focusIndex] : -1;

            RefreshCardList();

            string status = FilterSortMenu.ReadStatus(_vc?.filterAndSort);
            bool statusChanged = _lastFilterStatus != null && status != _lastFilterStatus;
            _lastFilterStatus = status;

            DebugLogger.Log(LogCategory.Handler, "TicketExchange",
                $"Resumed after dialog: cards {countBefore} -> {_cardIds.Count}, statusChanged={statusChanged}");

            // If a trade confirmation dialog just closed, let CheckPostExchangeRefresh
            // handle its own announcement when the filter status didn't change.
            if (_awaitingExchangeResult && !statusChanged)
                return;

            if (_cardIds.Count != countBefore || statusChanged)
            {
                _focusIndex = 0;
                if (_cardIds.Count == 0)
                {
                    ScreenReader.Say(Loc.Get("ticket_no_cards"));
                    return;
                }

                ScreenReader.Say(FilterSummary());
                AnnounceCurrentCard(queued: true);
            }
            else if (_cardIds.Count > 0)
            {
                if (_focusIndex >= _cardIds.Count) _focusIndex = _cardIds.Count - 1;
                if (prevMrk >= 0 && _cardIds[_focusIndex] != prevMrk)
                    AnnounceCurrentCard(queued: true);
            }
        }

        /// <summary>
        /// Watches for the confirm dialog opened by ConfirmExchange() to
        /// appear and then close, then forces a fresh read of the exchange
        /// list. A card successfully traded away must never remain
        /// selectable at its old cached index.
        /// </summary>
        private void CheckPostExchangeRefresh()
        {
            if (GameStateTracker.CurrentScreen == GameScreen.Dialog)
            {
                _exchangeDialogSeen = true;
                return;
            }

            // Dialog hasn't appeared yet (still opening) — keep waiting
            // rather than refreshing prematurely and missing the real close.
            if (!_exchangeDialogSeen) return;

            _awaitingExchangeResult = false;
            _exchangeDialogSeen = false;

            int previousMrk = (_cardIds.Count > 0 && _focusIndex >= 0 && _focusIndex < _cardIds.Count)
                ? _cardIds[_focusIndex] : -1;

            RefreshCardList();

            if (_cardIds.Count == 0)
            {
                _focusIndex = 0;
                ScreenReader.Say(Loc.Get("ticket_no_cards"));
                return;
            }

            if (_focusIndex >= _cardIds.Count)
                _focusIndex = _cardIds.Count - 1;

            bool sameCard = previousMrk >= 0 && _cardIds[_focusIndex] == previousMrk;
            if (!sameCard)
                AnnounceCurrentCard(queued: true);

            DebugLogger.Log(LogCategory.Handler, "TicketExchange",
                $"Post-exchange refresh: {_cardIds.Count} cards, focus now " +
                $"{CardFormatter.GetName(_cardIds[_focusIndex])}");
        }

        private void DoInitialScan()
        {
            _initialScanAttempts++;
            RefreshCardList();

            DebugLogger.Log(LogCategory.Handler, "TicketExchange",
                $"Scan attempt {_initialScanAttempts}: {_cardIds.Count} cards, mode={GetModeName()}");

            if (_cardIds.Count == 0 && _initialScanAttempts < 8)
            {
                _initialScanDelay = 0.5f;
                return;
            }

            _initialScanDone = true;
            _lastUpdateAt = Time.unscaledTime;
            _lastFilterStatus = FilterSortMenu.ReadStatus(_vc?.filterAndSort);

            string modeName = GetModeName();
            if (_cardIds.Count > 0)
            {
                string introKey = TicketExchangePolicy.GetModeIntroLocKey(GetModeInt(), IsTraderMode());
                ScreenReader.Say(Loc.Get(introKey, _cardIds.Count));
                AnnounceCurrentCard(queued: true);
            }
            else
            {
                ScreenReader.Say(Loc.Get("ticket_no_cards"));
            }
        }

        private void Deactivate()
        {
            _wasActive = false;
            IsActive = false;
            _vc = null;
            _cardIds.Clear();
            _cardKirarities.Clear();
            _awaitingExchangeResult = false;
            _exchangeDialogSeen = false;
            _filterMenu.Close();
            _lastUpdateAt = -1f;
            _lastFilterStatus = null;

            DebugLogger.Log(LogCategory.Handler, "TicketExchange", "Deactivated");
        }

        #endregion

        #region VC Detection

        /// <summary>
        /// Attempts to find CardGetterViewController as the top content VC.
        /// </summary>
        private CardGetterViewController TryGetCardGetterVC()
        {
            try
            {
                var namedMgr = Il2CppYgomSystem.UI.ViewControllerManager.namedManager;
                if (namedMgr == null) return null;

                Il2CppYgomSystem.UI.ViewControllerManager contentMgr;
                if (!namedMgr.TryGetValue("content", out contentMgr) || contentMgr == null)
                    return null;

                var topVc = contentMgr.GetStackTopViewController();
                if (topVc == null) return null;

                return topVc.TryCast<CardGetterViewController>();
            }
            catch (Exception ex)
            {
                DebugLogger.Log(LogCategory.Handler, "TicketExchange",
                    $"TryGetCardGetterVC error: {ex.Message}");
                return null;
            }
        }

        #endregion

        #region Data Access

        /// <summary>
        /// Refreshes the available card list from the VC.
        /// </summary>
        private void RefreshCardList()
        {
            _cardIds.Clear();
            _cardKirarities.Clear();

            try
            {
                if (_vc == null) return;

                // Prefer mainChoiceData first: it holds the live filtered and
                // sorted CardAndRarity list across CardTicket, CardTrader,
                // TrChgKira2/3, BoxChip, and RespectOrb modes, so text search
                // (Ctrl+F) and filters (F) are always reflected immediately.
                var choiceData = _vc.mainChoiceData;
                if (choiceData != null)
                {
                    int n = choiceData.GetListNum();
                    if (n > 0)
                    {
                        for (int i = 0; i < n; i++)
                        {
                            var car = choiceData.GetListItem(i);
                            if (car.Mrk <= 0) continue;
                            _cardIds.Add(car.Mrk);
                            _cardKirarities.Add(car.Kirarity);
                        }

                        if (_cardIds.Count > 0)
                        {
                            DebugLogger.Log(LogCategory.Handler, "TicketExchange",
                                $"Loaded {_cardIds.Count} cards from mainChoiceData");
                            return;
                        }
                    }
                    else if (TicketExchangePolicy.ShouldKeepEmptyFilteredResult(
                        hasChoiceData: true,
                        choiceDataCount: 0,
                        initialScanDone: _initialScanDone,
                        hasFilterBar: _vc.filterAndSort != null))
                    {
                        DebugLogger.Log(LogCategory.Handler, "TicketExchange",
                            "mainChoiceData has 0 cards (active filter/search matched none)");
                        return;
                    }
                }

                // Fallback: cardExchangeList (List<int> of card IDs for ticket
                // exchange). This source carries only the mrk — no rarity — so
                // stored Kirarity is 0 for these entries.
                var exchangeList = _vc.cardExchangeList;
                if (exchangeList != null && exchangeList.Count > 0)
                {
                    for (int i = 0; i < exchangeList.Count; i++)
                    {
                        _cardIds.Add(exchangeList[i]);
                        _cardKirarities.Add(0L);
                    }

                    DebugLogger.Log(LogCategory.Handler, "TicketExchange",
                        $"Loaded {_cardIds.Count} cards from cardExchangeList");
                    return;
                }

                // Fallback: try exchangeList (List<CardAndRarity>) — keep the
                // real Kirarity so the exchange submits the exact card.
                var carList = _vc.exchangeList;
                if (carList != null && carList.Count > 0)
                {
                    for (int i = 0; i < carList.Count; i++)
                    {
                        var car = carList[i];
                        _cardIds.Add(car.Mrk);
                        _cardKirarities.Add(car.Kirarity);
                    }

                    DebugLogger.Log(LogCategory.Handler, "TicketExchange",
                        $"Loaded {_cardIds.Count} cards from exchangeList");
                    return;
                }

                // Another fallback: try choiceList (List<CardAndRarity>).
                var choiceList = _vc.choiceList;
                if (choiceList != null && choiceList.Count > 0)
                {
                    for (int i = 0; i < choiceList.Count; i++)
                    {
                        var car = choiceList[i];
                        _cardIds.Add(car.Mrk);
                        _cardKirarities.Add(car.Kirarity);
                    }

                    DebugLogger.Log(LogCategory.Handler, "TicketExchange",
                        $"Loaded {_cardIds.Count} cards from choiceList");
                }
            }
            catch (Exception ex)
            {
                DebugLogger.Log(LogCategory.Handler, "TicketExchange",
                    $"RefreshCardList error: {ex.Message}");
            }
        }

        #endregion

        #region Input Processing

        private void ProcessInput()
        {
            if (_filterMenu.IsOpen)
            {
                if (!_filterMenu.Update())
                {
                    _lastFilterStatus = FilterSortMenu.ReadStatus(_vc?.filterAndSort);
                    RefreshCardList();
                    if (_cardIds.Count > 0)
                        _focusIndex = Mathf.Clamp(_focusIndex, 0, _cardIds.Count - 1);
                    else
                        _focusIndex = 0;
                }
                return;
            }

            bool ctrl = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);

            // Ctrl+F — text search dialog; F — filter and sort options
            if (InputManager.TryConsumeKeyDown(KeyCode.F))
            {
                if (ctrl) OpenTextSearch();
                else OpenFilterMenu();
                return;
            }

            // Left / Right — navigate cards
            if (InputManager.TryConsumeKeyDownOrRepeat(KeyCode.LeftArrow))
            {
                NavigateBy(-1);
                return;
            }
            if (InputManager.TryConsumeKeyDownOrRepeat(KeyCode.RightArrow))
            {
                NavigateBy(1);
                return;
            }

            // Up / Down — page jump (10 cards)
            if (InputManager.TryConsumeKeyDownOrRepeat(KeyCode.UpArrow))
            {
                NavigateBy(-10);
                return;
            }
            if (InputManager.TryConsumeKeyDownOrRepeat(KeyCode.DownArrow))
            {
                NavigateBy(10);
                return;
            }

            // Home / End
            if (InputManager.TryConsumeKeyDown(KeyCode.Home))
            {
                if (_cardIds.Count > 0)
                {
                    _focusIndex = 0;
                    AnnounceCurrentCard();
                }
                return;
            }
            if (InputManager.TryConsumeKeyDown(KeyCode.End))
            {
                if (_cardIds.Count > 0)
                {
                    _focusIndex = _cardIds.Count - 1;
                    AnnounceCurrentCard();
                }
                return;
            }

            // Enter — select/add current card
            if (InputManager.TryConsumeKeyDown(KeyCode.Return)
                || InputManager.TryConsumeKeyDown(KeyCode.KeypadEnter))
            {
                SelectCurrentCard();
                return;
            }

            // C or I — verbose card reading
            if (InputManager.TryConsumeKeyDown(KeyCode.C) || InputManager.TryConsumeKeyDown(KeyCode.I))
            {
                AnnounceCurrentCard(verbose: true);
                return;
            }

            // Space — confirm exchange (DecideClicked)
            if (InputManager.TryConsumeKeyDown(KeyCode.Space))
            {
                ConfirmExchange();
                return;
            }

            // G — announce ticket/exchange info
            if (InputManager.TryConsumeKeyDown(KeyCode.G))
            {
                AnnounceExchangeInfo();
                return;
            }

            // Tab — rescan card list
            if (InputManager.TryConsumeKeyDown(KeyCode.Tab))
            {
                RefreshCardList();
                string introKey = TicketExchangePolicy.GetModeIntroLocKey(GetModeInt(), IsTraderMode());
                ScreenReader.Say(Loc.Get(introKey, _cardIds.Count));
                if (_cardIds.Count > 0)
                    AnnounceCurrentCard(queued: true);
                return;
            }

            // Escape / Backspace — go back
            if (InputManager.TryConsumeKeyDown(KeyCode.Escape)
                || InputManager.TryConsumeKeyDown(KeyCode.Backspace))
            {
                GoBack();
                return;
            }
        }

        #endregion

        #region Navigation

        private void NavigateBy(int delta)
        {
            if (_cardIds.Count == 0)
            {
                ScreenReader.Say(Loc.Get("ticket_no_cards"));
                return;
            }

            _focusIndex += delta;
            if (_focusIndex < 0) _focusIndex = 0;
            if (_focusIndex >= _cardIds.Count) _focusIndex = _cardIds.Count - 1;

            AnnounceCurrentCard();
        }

        #endregion

        #region Card Operations

        private void SelectCurrentCard()
        {
            if (_operationCooldown > 0f) return;
            if (_cardIds.Count == 0 || _focusIndex < 0 || _focusIndex >= _cardIds.Count) return;

            int mrk = _cardIds[_focusIndex];
            long kirarity = (_focusIndex < _cardKirarities.Count) ? _cardKirarities[_focusIndex] : 0L;
            string name = CardFormatter.GetName(mrk);

            try
            {
                // Feed the game the exact card it gave us, Kirarity included.
                // A card built from the mrk alone has Kirarity=0, which the
                // exchange later rejects and the game hard-resets to title.
                var car = new CardAndRarity(mrk, kirarity);

                // Check why a card can or cannot be added so the user gets
                // specific feedback (already selected, insufficient materials,
                // selection limit, max copies) instead of a generic error.
                var addibility = CardGetterViewController.ADDIBILITY.Addible;
                bool checkedViaEnum = false;
                try
                {
                    addibility = _vc.checkAddibility(car);
                    checkedViaEnum = true;
                }
                catch { }

                bool canAdd = checkedViaEnum
                    ? addibility == CardGetterViewController.ADDIBILITY.Addible
                    : _vc.isAddible(car);

                int maxSel = 0;
                try { maxSel = _vc.selNum; } catch { }

                var selAction = TicketExchangePolicy.ChooseSelectionAction(
                    canAdd,
                    checkedViaEnum && addibility == CardGetterViewController.ADDIBILITY.Same,
                    checkedViaEnum && addibility == CardGetterViewController.ADDIBILITY.SelNum,
                    maxSel);

                switch (selAction)
                {
                    case TicketSelectionAction.Add:
                        AddAndAnnounceSelection(car, mrk, kirarity, name);
                        break;

                    case TicketSelectionAction.Deselect:
                    {
                        bool removed = false;
                        try { removed = _vc.delFromRewardView(car); } catch { }
                        if (removed)
                        {
                            ScreenReader.Say(Loc.Get("ticket_deselected", name));
                            DebugLogger.Log(LogCategory.Handler, "TicketExchange",
                                $"Deselected card mrk={mrk} ({name}) mode={GetModeName()}");
                        }
                        else
                        {
                            ScreenReader.Say(Loc.Get("ticket_select_same", name));
                        }
                        break;
                    }

                    case TicketSelectionAction.ReplaceSingle:
                    {
                        try { _vc.ClearClicked(); } catch { }
                        AddAndAnnounceSelection(car, mrk, kirarity, name);
                        break;
                    }

                    default:
                    {
                        string reasonMsg = addibility switch
                        {
                            CardGetterViewController.ADDIBILITY.Same => Loc.Get("ticket_select_same", name),
                            CardGetterViewController.ADDIBILITY.SelNum => Loc.Get("ticket_select_limit"),
                            CardGetterViewController.ADDIBILITY.Cost => Loc.Get("ticket_select_cost_short", name),
                            CardGetterViewController.ADDIBILITY.Poss => Loc.Get("ticket_select_poss_limit", name),
                            _ => Loc.Get("ticket_activate_error"),
                        };
                        DebugLogger.Log(LogCategory.Handler, "TicketExchange",
                            $"Card not addible: mrk={mrk} ({name}) mode={GetModeName()} addibility={addibility}");
                        ScreenReader.Say(reasonMsg);
                        break;
                    }
                }

                _operationCooldown = OperationCooldownTime;
            }
            catch (Exception ex)
            {
                DebugLogger.Log(LogCategory.Handler, "TicketExchange",
                    $"SelectCurrentCard error: {ex.Message}");
                ScreenReader.Say(Loc.Get("ticket_activate_error"));
            }
        }

        private void ConfirmExchange()
        {
            if (_operationCooldown > 0f) return;

            try
            {
                // The CardGetter has two possible confirm controls. The ticket /
                // dream-ticket / choice flow confirms through decideButton (driven
                // by the game's setDecideButton()); card-trader-style modes use
                // exchangeButton. Whichever the active mode uses, its interactable
                // flag is the game's own "a valid selection can be submitted now"
                // gate. Never bypass it: DecideClicked() with an empty or already-
                // consumed selection hard-errors the game to the title screen.
                var decideBtn = _vc?.decideButton;
                var exchangeBtn = _vc?.exchangeButton;

                bool decidePresent = decideBtn != null;
                bool decideActive = decidePresent && decideBtn.gameObject?.activeInHierarchy == true;
                bool decideInteractable = decideActive && decideBtn.interactable;

                bool exchangePresent = exchangeBtn != null;
                bool exchangeActive = exchangePresent && exchangeBtn.gameObject?.activeInHierarchy == true;
                bool exchangeInteractable = exchangeActive && exchangeBtn.interactable;

                var action = TicketExchangePolicy.ChooseAction(
                    decidePresent, decideActive, decideInteractable,
                    exchangePresent, exchangeActive, exchangeInteractable);

                switch (action)
                {
                    case TicketExchangeAction.ConfirmViaDecide:
                        _vc.DecideClicked();
                        DebugLogger.Log(LogCategory.Handler, "TicketExchange",
                            $"Confirmed via decideButton (DecideClicked), mode={GetModeName()}");
                        _awaitingExchangeResult = true;
                        _exchangeDialogSeen = false;
                        break;

                    case TicketExchangeAction.InvokeExchangeButton:
                        exchangeBtn.onClick.Invoke();
                        DebugLogger.Log(LogCategory.Handler, "TicketExchange",
                            $"Confirmed via exchangeButton, mode={GetModeName()}");
                        _awaitingExchangeResult = true;
                        _exchangeDialogSeen = false;
                        break;

                    default: // Reject
                    {
                        int selCount = GetSelectedCount();
                        DebugLogger.Log(LogCategory.Handler, "TicketExchange",
                            $"Confirm rejected (mode={GetModeName()}, selected={selCount}): "
                            + $"decide(present={decidePresent}, active={decideActive}, interactable={decideInteractable}) "
                            + $"exchange(present={exchangePresent}, active={exchangeActive}, interactable={exchangeInteractable})");
                        ScreenReader.Say(Loc.Get(selCount > 0
                            ? "ticket_cannot_confirm_selected"
                            : "ticket_nothing_to_exchange"));
                        break;
                    }
                }

                _operationCooldown = OperationCooldownTime;
            }
            catch (Exception ex)
            {
                DebugLogger.Log(LogCategory.Handler, "TicketExchange",
                    $"ConfirmExchange error: {ex.Message}");
                ScreenReader.Say(Loc.Get("ticket_activate_error"));
            }
        }

        private void AnnounceExchangeInfo()
        {
            try
            {
                // Try to read exchange info text
                string info = _vc?.cardExchangeInfo;
                if (!string.IsNullOrEmpty(info))
                {
                    ScreenReader.Say(info);
                    return;
                }

                // Try reading the item number text
                var itemNumText = _vc?.itemNum;
                if (itemNumText != null && !string.IsNullOrEmpty(itemNumText.text))
                {
                    ScreenReader.Say(Loc.Get("ticket_count", itemNumText.text));
                    return;
                }

                // Fallback: just announce card count
                ScreenReader.Say(Loc.Get("ticket_entered", _cardIds.Count));
            }
            catch (Exception ex)
            {
                DebugLogger.Log(LogCategory.Handler, "TicketExchange",
                    $"AnnounceExchangeInfo error: {ex.Message}");
            }
        }

        private void GoBack()
        {
            try
            {
                var namedMgr = Il2CppYgomSystem.UI.ViewControllerManager.namedManager;
                if (namedMgr == null) return;

                Il2CppYgomSystem.UI.ViewControllerManager contentMgr;
                if (!namedMgr.TryGetValue("content", out contentMgr) || contentMgr == null)
                    return;

                var topVc = contentMgr.GetStackTopViewController();
                topVc?.SendBack();
            }
            catch (Exception ex)
            {
                DebugLogger.Log(LogCategory.Handler, "TicketExchange",
                    $"GoBack error: {ex.Message}");
            }
        }

        #endregion

        #region Announcements

        private void AnnounceCurrentCard(bool verbose = false, bool queued = false)
        {
            if (_cardIds.Count == 0)
            {
                ScreenReader.Say(Loc.Get("ticket_no_cards"));
                return;
            }

            if (_focusIndex < 0 || _focusIndex >= _cardIds.Count)
                _focusIndex = 0;

            int mrk = _cardIds[_focusIndex];
            int pos = _focusIndex + 1;
            int total = _cardIds.Count;

            string cardText = verbose ? CardFormatter.FormatVerbose(mrk) : CardFormatter.FormatCompact(mrk);
            int owned = GetOwnedCount(mrk);
            if (owned > 0)
                cardText += ", " + Loc.Get("catalog_own_count", owned);
            if (IsTraderMode())
            {
                string costText = FormatTraderCardCost(mrk, verbose);
                if (!string.IsNullOrEmpty(costText))
                    cardText += ", " + costText;
            }
            string announcement = Loc.Get("ticket_card_position", pos, total, cardText);

            if (queued)
                ScreenReader.SayQueued(announcement);
            else
                ScreenReader.Say(announcement);
        }

        #endregion

        #region Utilities

        private void AddAndAnnounceSelection(CardAndRarity car, int mrk, long kirarity, string name)
        {
            bool result = _vc.addToRewardView(car);
            if (!result)
            {
                ScreenReader.Say(Loc.Get("ticket_activate_error"));
                return;
            }

            var dBtn = _vc?.decideButton;
            var eBtn = _vc?.exchangeButton;
            bool dPresent = dBtn != null;
            bool dActive = dPresent && dBtn.gameObject?.activeInHierarchy == true;
            bool dInteract = dActive && dBtn.interactable;
            bool ePresent = eBtn != null;
            bool eActive = ePresent && eBtn.gameObject?.activeInHierarchy == true;
            bool eInteract = eActive && eBtn.interactable;

            var confirmAction = TicketExchangePolicy.ChooseAction(
                dPresent, dActive, dInteract,
                ePresent, eActive, eInteract);

            bool cannotConfirmTrader = IsTraderMode() && confirmAction == TicketExchangeAction.Reject;
            ScreenReader.Say(Loc.Get(cannotConfirmTrader
                ? "ticket_selected_cannot_confirm"
                : "ticket_selected", name));

            DebugLogger.Log(LogCategory.Handler, "TicketExchange",
                $"Selected card mrk={mrk} kirarity={kirarity} ({name}) mode={GetModeName()} "
                + $"decide=(p={dPresent},a={dActive},i={dInteract}) "
                + $"exchange=(p={ePresent},a={eActive},i={eInteract})");
        }

        private int GetSelectedCount()
        {
            try { return _vc?.selList?.Count ?? 0; }
            catch { return 0; }
        }

        private int GetModeInt()
        {
            try { return _vc != null ? (int)_vc.Mode : -1; }
            catch { return -1; }
        }

        private string GetModeName()
        {
            try
            {
                if (_vc == null) return "Unknown";
                return _vc.Mode.ToString();
            }
            catch { return "Unknown"; }
        }

        private void OpenFilterMenu()
        {
            if (!_filterMenu.Open(_vc?.filterAndSort, () =>
            {
                RefreshCardList();
                _focusIndex = 0;
                return FilterSummary();
            }))
            {
                ScreenReader.Say(Loc.Get("deck_operation_error"));
            }
        }

        private void OpenTextSearch()
        {
            try
            {
                var fs = _vc?.filterAndSort;
                if (fs == null)
                {
                    ScreenReader.Say(Loc.Get("deck_operation_error"));
                    return;
                }
                fs.SearchSettingClicked(true);
                DebugLogger.Log(LogCategory.Handler, "TicketExchange", "SearchSettingClicked(true) invoked");
            }
            catch (Exception ex)
            {
                DebugLogger.Log(LogCategory.Handler, "TicketExchange", $"OpenTextSearch error: {ex.Message}");
                ScreenReader.Say(Loc.Get("deck_operation_error"));
            }
        }

        private string FilterSummary()
        {
            string status = FilterSortMenu.ReadStatus(_vc?.filterAndSort);
            string count = Loc.Get("ticket_filter_count", _cardIds.Count);
            return string.IsNullOrEmpty(status) ? count : count + ". " + status;
        }

        private int GetOwnedCount(int mrk)
        {
            try { return _vc?.mainChoiceData?.GetPossessNum(mrk) ?? 0; }
            catch { return 0; }
        }

        private bool IsTraderMode()
        {
            try { return _vc != null && _vc.isTraderMode(); }
            catch { return false; }
        }

        private string FormatTraderCardCost(int mrk, bool verbose)
        {
            try
            {
                CardTraderInfoBase info = null;
                try { info = _vc?.mainChoiceData?.GetCardTraderInfo(mrk); } catch { }
                if (info == null && GetModeInt() == TicketExchangePolicy.ModeBoxChip)
                {
                    try { info = CardGetterChoiceData.GetBoxChipInfo(mrk); } catch { }
                    if (info == null)
                    {
                        try { info = _vc?.infoBase; } catch { }
                    }
                }
                if (info == null && GetModeInt() == TicketExchangePolicy.ModeRespectOrb)
                {
                    try { info = _vc?.mainChoiceData?.GetRespectOrbCardInfo(mrk); } catch { }
                }
                if (info == null)
                {
                    try { info = CardGetterViewController.createInfoBase(mrk); } catch { }
                }
                if (info == null) return "";

                var parts = new List<string>();
                bool goldShort = false, itemShort = false, cardShort = false;
                try { goldShort = info.IsGoldShort(); } catch { }
                try { itemShort = info.IsItemShort(); } catch { }
                try { cardShort = info.IsCardShort() == CardTraderInfoBase.CardShortage.Shortage; } catch { }
                bool canTrade = !goldShort && !itemShort && !cardShort;
                parts.Add(canTrade ? Loc.Get("trader_can_trade") : Loc.Get("trader_cannot_trade"));

                if (info.goldUse > 0)
                {
                    if (verbose)
                    {
                        int goldPoss = 0;
                        try { goldPoss = info.GoldPoss(); } catch { }
                        parts.Add(Loc.Get("trader_cost_gold_poss", info.goldUse, goldPoss));
                    }
                    else
                    {
                        parts.Add(Loc.Get("trader_cost_gold", info.goldUse));
                    }
                }

                var ip = info.itemParam;
                if (ip != null && ip.Length > 0)
                {
                    for (int i = 0; i < ip.Length; i++)
                    {
                        var entry = ip[i];
                        if (entry == null || entry.Length < 2) continue;
                        int itemId = entry[0];
                        int itemUse = entry[1];
                        if (itemId <= 0 || itemUse <= 0) continue;

                        string itemName = "";
                        try { itemName = ItemUtil.GetName(itemId) ?? ""; } catch { }
                        if (string.IsNullOrWhiteSpace(itemName)) itemName = $"item {itemId}";

                        if (verbose)
                        {
                            int itemPoss = 0;
                            try { itemPoss = ItemUtil.GetNum(itemId); } catch { }
                            parts.Add(Loc.Get("trader_cost_item_poss", itemName, itemUse, itemPoss));
                        }
                        else
                        {
                            parts.Add(Loc.Get("trader_cost_item", itemName, itemUse));
                        }
                    }
                }

                return string.Join(", ", parts);
            }
            catch
            {
                return "";
            }
        }

        #endregion
    }
}
