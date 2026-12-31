using System.Collections.Generic;

namespace DuelLinksAccess
{
    /// <summary>
    /// Centralized localization for the accessibility mod.
    /// English only for now, but all strings go through here for easy expansion.
    ///
    /// Usage:
    ///   Loc.Get("key")              â€” get string
    ///   Loc.Get("key", arg1, arg2)  â€” get string with placeholders {0}, {1}
    /// </summary>
    public static class Loc
    {
        #region Fields

        private static volatile bool _initialized = false;
        private static readonly object _initializeLock = new();
        private static readonly Dictionary<string, string> _english = new();

        #endregion

        #region Public Methods

        /// <summary>
        /// Initializes localization. Call once at mod startup.
        /// </summary>
        public static void Initialize()
        {
            if (_initialized) return;
            lock (_initializeLock)
            {
                if (_initialized) return;
                InitializeStrings();
                _initialized = true;
            }
        }

        /// <summary>
        /// Gets a localized string.
        /// </summary>
        public static string Get(string key)
        {
            if (!_initialized) Initialize();

            if (_english.TryGetValue(key, out string value))
                return value;

            // Fallback: return key itself (helps with debugging)
            return key;
        }

        /// <summary>
        /// True when a string exists for the key (for id-keyed label maps
        /// that need their own fallback).
        /// </summary>
        public static bool Has(string key)
        {
            if (!_initialized) Initialize();
            return _english.ContainsKey(key);
        }

        /// <summary>
        /// Gets a localized label for a shortcut panel key.
        /// Falls back to a cleaned-up version of the key if not mapped.
        /// </summary>
        public static string GetShortcutLabel(string key)
        {
            string locKey = "shortcut_" + key;
            if (!_initialized) Initialize();
            if (_english.TryGetValue(locKey, out string value))
                return value;
            return key;
        }

        /// <summary>
        /// Gets a localized string with placeholders.
        /// Uses {0}, {1}, {2} etc. as placeholders.
        /// </summary>
        public static string Get(string key, params object[] args)
        {
            string template = Get(key);
            try
            {
                return string.Format(template, args);
            }
            catch
            {
                return template;
            }
        }

        #endregion

        #region Private Methods

        /// <summary>
        /// All translations defined here.
        /// Convention: [handler]_[action] for handler-specific strings.
        /// </summary>
        private static void InitializeStrings()
        {
            // ===== GENERAL =====
            _english["mod_loaded"] = "Duel Links Access loaded. F1 for help.";
            _english["help_text"] = "Key bindings: Up down arrows navigate items. Enter activate. Escape or Backspace go back. Space rescan screen. Tab re-read current item. During duel: Up down move between field rows. Left right move between columns. Zone hotkeys: C hand, M monsters, S spells, T field spell, G graveyard, B banished, D extra deck. Hold Shift for opponent zones. 1 2 3 monster slots. 4 5 left and right extra monster zones (shared row between players, no shift; also reachable via Up arrow from your monster row). L read life points. Enter open actions. V re-read card. F field summary. P advance phase. Draws happen automatically. Press Space during Draw Phase to retry a delayed draw. Space while animations play taps the screen to fast-forward them, like sighted players do; the PvP turn clock keeps draining during animations, so tap through them. I status. J event log. Control Q surrender the duel, then confirm Yes in the dialog. Declaring a card name: F search by name, D list the cards in your deck. After the duel: Enter to continue, up and down for more options such as Retry or Save replay. PvP matchmaking: Tab status, Escape cancel. Deck editor: Tab switch zones. Left right browse cards. Enter add or remove card. V read card details. I deck stats. S current skill. K change skill. U set as active deck. A deck accessories, card sleeve and game mat. B auto build. F filter and sort options for the collection. Control F text search. M deck menu. C copy deck. Control S save. In text fields: press Enter on the field, type, then Enter to confirm or Escape to cancel; Up arrow reads what you typed. Shop: Tab switch categories. Left right browse items. Enter purchase. G gem balance. C or I item details. Ticket Exchange: Left right browse cards. Enter select card. Space confirm exchange. G ticket count. Card Trader: Left right browse trades. Enter select and open the trade confirmation, then confirm in the dialog. C or I trade details. G gold balance. F list trader tabs, then a number key opens one, for example conversion or special processing. Space confirm a card-conversion list. Home / Duel World: Up down navigate destinations. Left right change area (or character on the character panel). Enter activate. G gem balance. B toggle browse-all mode if a button isn't in the curated list. F1 Help. F11 Activate tutorial arrow target (use only when the target isn't reachable via arrow keys; otherwise navigate to it and press Enter). F12 Toggle debug mode. Control R Repeat last announcement.";
            _english["debug_mode"] = "Debug mode {0}";
            _english["tutorial_arrow_activated"] = "Tutorial arrow activated";
            _english["tutorial_arrow_no_arrow"] = "No tutorial arrow active";
            _english["tutorial_arrow_no_target"] = "Arrow has no target";
            _english["hardware_click_no_window"] = "Hardware click failed: no game window";

            // ===== SETTINGS =====

            // ===== SCREEN CHANGES =====
            _english["screen_home"] = "Home screen";
            _english["screen_title"] = "Title screen";
            _english["title_press_enter"] = "Title screen. Press Enter to continue.";
            _english["screen_duel"] = "";
            _english["screen_deck"] = "Deck editor";
            _english["screen_shop"] = "Shop";
            _english["screen_dialog"] = "Dialog";
            _english["screen_card_detail"] = "Card detail";
            _english["screen_gate"] = "Gate";
            _english["screen_store"] = "Store";
            _english["screen_notices"] = "Notices";
            _english["screen_duel_trials"] = "Duel Trials";
            _english["duel_trials_banner_1"] = "Loaner Deck Duels";
            _english["duel_trials_banner_2"] = "Duel Quizzes";
            _english["duel_trials_banner_5"] = "Tutorial";
            _english["duel_trials_banner_unknown"] = "Duel Trials mode {0}";
            _english["duel_trials_banner_badge"] = "{0}, {1} new";
            _english["trials_reward"] = "reward {0}";
            _english["guide_message"] = "{0}: {1}";
            _english["no_repeat"] = "Nothing to repeat";

            // ===== DIALOGS =====
            _english["dialog_buttons"] = "{0} items. Up down to navigate, Enter to press, Left right for sliders.";
            _english["dialog_button_item"] = "{2}, {0} of {1}";
            _english["dialog_slider_item"] = "{5}, slider, value {2}, {0} of {1}, range {3} to {4}. Left right to adjust.";
            _english["dialog_slider_item_plain"] = "Slider, value {2}, {0} of {1}, range {3} to {4}. Left right to adjust.";
            _english["dialog_slider"] = "Slider: {0}";
            _english["dialog_no_buttons"] = "No interactive items found. Press Space to re-scan.";
            _english["dialog_click_error"] = "Could not press button";
            _english["dialog_button_enabled"] = "{0} now available";
            _english["debug_dump_done"] = "Dumped {0} objects to the log";
            _english["debug_dump_failed"] = "Dump failed";
            _english["item_with_count"] = "{0} ×{1}";
            _english["item_bonus"] = "bonus {0}";
            _english["item_received"] = "received";
            _english["mission_owner"] = "{0}: {1}";
            _english["mission_reward"] = "reward {0}";
            _english["label_card"] = "{0}, card";
            _english["label_card_owned"] = "{0}, you own {1}";
            _english["label_rule_switch"] = "Showing {0}. Press to switch format";
            _english["recipe_skill"] = "skill {0}";
            _english["recipe_completion"] = "required cards and skill {0} complete";
            _english["recipe_new"] = "new";
            _english["custom_show_list"] = "Show list of {0}";
            _english["custom_sleeve"] = "Card sleeve";
            _english["custom_mat"] = "Game mat";
            _english["custom_selected"] = "selected";
            _english["series_unknown"] = "World {0}";
            _english["series_switch_button"] = "Change duel world, current: {0}";
            _english["demo_list_intro"] = "Summoning Animation List, {0} cards. Up and down to browse, Enter to select a card, Enter again to view its animation, V for details, Tab for sort and filter.";
            _english["demo_list_count"] = "{0} cards";
            _english["demo_zone_menu"] = "Menu. Sort, filter and Speed or Rush. Tab to return to the cards.";
            _english["demo_playable"] = "animation viewable";
            _english["demo_not_playable"] = "animation locked";
            _english["demo_charas"] = "summoned by {0}";
            _english["demo_open_failed"] = "Could not open this card";
            _english["demo_selected"] = "Selected";
            _english["demo_selected_action"] = "Selected. Enter again: {0}";
            _english["demo_no_action"] = "No action available for this card";
            _english["dialog_row_action"] = "{0}, {1}";
            _english["dialog_heading_item"] = "{2} heading, {0} of {1}";
            _english["album_unlock_price"] = "unlock for {0} gold, you have {1}";
            _english["album_voiced"] = "voiced";
            _english["album_play"] = "play";
            _english["label_info_button"] = "Info";
            // Duel Studio menu banners, keyed by ListMenuBanner.BannerID
            _english["studio_banner_0"] = "Deck Editor";
            _english["studio_banner_1"] = "Card Catalog";
            _english["studio_banner_2"] = "Summoning Animation List";
            _english["studio_banner_4"] = "Customization";
            _english["studio_banner_7"] = "KC Report";
            _english["studio_banner_8"] = "Decklists";
            _english["studio_banner_9"] = "Skill List";
            _english["studio_banner_11"] = "Duel Column";
            _english["studio_banner_12"] = "Popularity Ranking";
            _english["studio_banner_15"] = "Scene Album";
            _english["studio_banner_16"] = "Chronicle Card";
            _english["studio_banner_unknown"] = "Menu option {0}";
            _english["seek_first"] = "First page";
            _english["seek_previous"] = "Previous page";
            _english["seek_next"] = "Next page";
            _english["seek_last"] = "Last page";
            _english["seek_page"] = "page {0} of {1}";
            _english["seek_with_page"] = "{0}, {1}";
            _english["screen_tab_selected"] = "{0}, selected tab";
            _english["screen_tab"] = "{0}, tab";
            _english["dialog_toggle_on"] = "on";
            _english["dialog_toggle_off"] = "off";
            _english["settings_muted"] = "mute button, muted";
            _english["settings_not_muted"] = "mute button, sound on";
            _english["screen_heading"] = "{0}, heading";

            // ===== PLAYER PROFILE =====
            _english["profile_icon"] = "Change profile icon";
            _english["profile_name"] = "{0}, change name";
            _english["profile_stat"] = "{0}: {1}";
            _english["profile_rank_none"] = "no data";
            _english["profile_past_ranks"] = "Past seasons: {0}";
            _english["screen_no_details"] = "No details";
            _english["screen_items_added"] = "{0} new items";
            _english["label_selected"] = "selected";

            // ===== GATE =====
            _english["gate_prev"] = "Previous duelist";
            _english["gate_next"] = "Next duelist";
            _english["gate_chara_list"] = "{0}, duelist list";
            _english["gate_world"] = "World: {0}";
            _english["gate_duel_cost"] = "{0}, costs {1}";
            _english["gate_cost_item"] = "{1} {0}, you have {2}";
            _english["gate_cost_short"] = "{0}, not enough";
            _english["gate_item_unknown"] = "item";
            _english["gate_duelist_unknown"] = "Duelist";
            _english["gate_summary"] = "{0}, {1}";

            // ===== SIDE PANE CARD LIST =====
            _english["pane_cards_title"] = "Cards";
            _english["pane_cards_heading"] = "{0}, {1} cards";
            _english["pane_card_owned"] = "you own {0}";
            _english["pane_card_not_owned"] = "not owned";
            _english["rarity_n"] = "Normal";
            _english["rarity_r"] = "Rare";
            _english["rarity_sr"] = "Super Rare";
            _english["rarity_ur"] = "Ultra Rare";
            _english["pane_deck_info"] = "Deck Info: {0}";
            _english["pane_deck_skill"] = "skill {0}";
            _english["pane_deck_main"] = "Main Deck {0}";
            _english["pane_deck_extra"] = "Extra Deck {0}";

            // ===== PVP ARENA =====
            // Keys follow the banner title art: GUI_T_ModeSelect_PVPTitle<id>
            _english["pvp_banner_0"] = "Casual Duels";
            _english["pvp_banner_1"] = "Friend Duels";
            _english["pvp_banner_2"] = "Replays";
            _english["pvp_banner_2_2"] = "Favorite Replays";
            _english["pvp_banner_3"] = "Duel Room";
            _english["pvp_banner_4"] = "Ranked Duels";
            _english["pvp_banner_8"] = "PvP Results by Region";
            _english["pvp_banner_11"] = "KC Cup Points";
            _english["pvp_banner_13"] = "Character Deck Duels";
            _english["pvp_banner_unknown"] = "PvP mode {0}";
            _english["pvp_deck"] = "Deck: {0}";
            _english["pvp_deck_ace"] = "Deck: {0}, {1}";
            _english["pvp_deck_unknown"] = "deck";
            _english["pvp_region_total"] = "{0}, Number of Duels: {1}";
            _english["pvp_region_country"] = "{0}: {1}";
            _english["pvp_kc_no_score"] = "no score";
            _english["pvp_kc_tab"] = "From rank {0}";
            _english["label_page_continue"] = "Continue";
            _english["dialog_row_info"] = "{0}, more info";
            _english["friend_last_login"] = "last login {0}";
            _english["friend_row_action"] = "{0}, {1}";
            _english["dialog_table_row"] = "{0}: {1}";
            _english["dialog_table_cell"] = "{0} {1}";
            _english["dialog_table_empty"] = "no results";
            _english["dialog_text_mode"] = "Press Enter or Space to continue.";

            // ===== AGE VERIFICATION =====
            _english["ageverify_prompt"] = "Age verification. Select your birth year and month. Year: {0}. Month: {1}.";
            _english["ageverify_year"] = "Year: {0}";
            _english["ageverify_month"] = "Month: {0}";

            // ===== SCREEN BUTTONS =====
            _english["screen_buttons"] = "{0} items. Up down to navigate, Enter to press.";
            _english["screen_button_item"] = "{2}, {0} of {1}";
            _english["screen_slider_item"] = "{2}, value {3}, {0} of {1}, range {4} to {5}. Left right to adjust.";
            _english["screen_slider"] = "Slider: {0}";
            _english["screen_rescan"] = "Rescanning";
            _english["screen_click_error"] = "Could not press button";
            _english["screen_back"] = "Back";
            _english["transfer_entered"] = "Select the card to exchange. Left and Right to browse, Enter to choose a card, T to trade, Escape to cancel.";
            _english["transfer_entered_info"] = "{0}. Left and Right to browse, Enter to choose a card, T to trade, Escape to cancel.";
            _english["transfer_trading"] = "Trading.";
            _english["transfer_pos"] = "{0}, {1} of {2}";
            _english["transfer_state_selected"] = "chosen";
            _english["transfer_state_unavailable"] = "not available";
            _english["transfer_chose"] = "Chosen. {0} selected.";
            _english["transfer_removed"] = "Removed. {0} selected.";
            _english["transfer_not_selectable"] = "This card can't be exchanged.";
            _english["transfer_need_selection"] = "Choose at least one card to exchange first.";
            _english["transfer_empty"] = "No cards available to exchange.";
            _english["transfer_list_default"] = "Exchangeable Cards";
            _english["transfer_list_hint"] = "Press L for {0}.";
            _english["transfer_list_unavailable"] = "No card list button on this screen.";
            _english["catalog_entered_obtained"] = "Cards you got. Left right to browse, C for description, Enter to continue.";
            _english["catalog_entered_obtained_sr"] = "The SR cards you got. Left right to browse, C for description, Enter to continue.";
            _english["catalog_entered_obtained_ur"] = "The UR cards you got. Left right to browse, C for description, Enter to continue.";
            _english["catalog_obtained_count"] = "{0} cards";
            _english["catalog_obtained_continue"] = "Continue";
            _english["catalog_entered_select"] = "Card list. Left right to browse, C for description, Tab for filters and menu.";
            _english["catalog_entered_readonly"] = "Card list, view only. Left right to browse, Enter or C for description, Tab for filters and menu.";
            _english["catalog_readonly_hint"] = "This is a view-only card list. Press Escape to go back.";
            _english["transfer_loading"] = "Loading exchange cards, please wait.";
            _english["transfer_load_failed"] = "The exchange list didn't load. Press Escape and try again.";
            _english["transfer_cost_shortage"] = "You own {1} of {0}, but this exchange needs {2}. You can't make this trade. Press Escape to go back.";
            _english["screen_cutscene"] = "Cutscene. Press Enter or Space to advance.";
            _english["scenario_no_reaction"] = "The game shows nothing here and does not react. If it stays this way, restart the game.";
            _english["screen_download_complete"] = "Download complete. {0}. Press Enter.";
            _english["screen_no_text"] = "No page text";

            // ===== DUEL WORLD MAP =====
            // Named after the facility each area holds (internal MapArea
            // names Street / Alley / Park are not shown in game).
            _english["map_area_street"] = "PvP Arena area";
            _english["map_area_alley"] = "Duel Studio area";
            _english["map_area_park"] = "Gate area";
            _english["map_area_shop"] = "Shop area";
            _english["map_npc_challenge"] = "Challenge Duelist";
            _english["map_npc_standard"] = "Standard Duelist";
            _english["map_npc_legendary"] = "Legendary Duelist";
            _english["map_gift"] = "Gift";
            _english["map_card_trader"] = "Card Trader";
            _english["map_npc_trainer"] = "Trainer";
            _english["map_character"] = "Duel World character";
            _english["map_event_object"] = "Event object";
            _english["map_event_ranked"] = "Ranked Duels";
            _english["map_event_bingo"] = "Bingo event";
            _english["map_event_bingo_missions"] = "Bingo Missions";
            _english["map_event_scramble"] = "Scramble event";
            _english["map_event_chara_deck"] = "Character Deck Duel";
            _english["map_event_replays"] = "Replays";
            _english["map_event_named"] = "{0} event";

            // ===== CARD TRADER =====
            _english["trader_entered"] = "Card Trader";
            _english["trader_items"] = "Card Trader: {0} items";
            _english["trader_no_items"] = "No trade items available";
            _english["trader_selected"] = "Selected: {0}";
            _english["trader_can_trade"] = "can trade";
            _english["trader_cannot_trade"] = "cannot trade";
            _english["trader_opens_picker"] = "trade a card for this";
            _english["trader_changecard_ok"] = "give {0} {1}, you own {2}";
            _english["trader_changecard_short"] = "needs {0} {1}, you own {2}, cannot trade";
            _english["card_rush_tag"] = "Rush Duel card";
            _english["trader_cost_gold"] = "{0} gold";
            _english["trader_cost_gold_poss"] = "{0} gold (have {1})";
            _english["trader_cost_card"] = "{1} ×{0}";
            _english["trader_cost_card_poss"] = "{1} ×{0} (have {2})";
            _english["trader_cost_item"] = "{0} ×{1}";
            _english["trader_cost_item_poss"] = "{0} ×{1} (have {2})";
            _english["trader_stock"] = "Stock: {0}";
            _english["trader_gold"] = "Gold: {0}";
            _english["trader_gold_unknown"] = "Gold balance unavailable";
            _english["trader_goto_catalog"] = "Opening conversion catalog";
            _english["trader_rarity_list"] = "{0} card list";
            _english["trader_list_regular"] = "Regular Inventory";
            _english["trader_list_glossy"] = "Upgrade to Glossy";
            _english["trader_list_prismatic"] = "Upgrade to Prismatic";
            _english["trader_chroniclizer"] = "Chroniclizer";
            _english["trader_process"] = "Card Process";
            _english["trader_change_skill"] = "Change Skill";
            _english["trader_sold_out"] = "Sold Out";
            _english["trader_skill_ticket"] = "Skill Ticket";
            _english["trader_ex_item"] = "Special item";
            _english["trader_pack"] = "Card Pack";
            _english["trader_box_chip"] = "Box Chip";
            _english["trader_respect_orb"] = "Respect Orb";
            _english["trader_exchange_for"] = "Exchange {0} cards for this";
            _english["trader_press_space_to_trade"] = "Press space to trade";
            _english["trader_confirm_prompt"] = "Trade for {0}? Press Enter again to confirm, or arrow keys to cancel.";
            _english["trader_trading"] = "Trading for {0}";
            _english["trader_actual_selected"] = "Trader selected: {0}";
            _english["trader_drift_abort"] = "Trade aborted: trader switched from {0} to {1}. Try again.";
            _english["trader_drift_warn"] = "Warning: trader switched from {0} to {1}. Read the dialog before confirming.";
            _english["trader_footer_tabs"] = "Trader tabs: {0}. Press the number to open one.";
            _english["trader_footer_none"] = "No trader tabs available";
            _english["trader_footer_activated"] = "Opening {0}";
            _english["trader_footer_invalid"] = "No tab there";
            _english["trader_footer_unnamed"] = "Tab {0}";
            _english["trader_select_failed"] = "Could not select {0}. Try again.";
            _english["map_npc_bonus"] = "Bonus Duelist";
            _english["map_school"] = "Duel Trials";

            // ===== HOME / DUEL WORLD HANDLER =====
            _english["home_items"] = "Home screen: {0} items";
            // Label first â€” position info is secondary for navigation efficiency
            _english["home_item"] = "{2}, {0} of {1}";
            _english["home_area_selector"] = "Map: {0}";
            _english["home_area_changed"] = "Now in {0}";
            _english["home_map_loaded"] = "Map loaded, {0} items";
            _english["home_area_left"] = "Previous area";
            _english["home_area_right"] = "Next area";
            _english["home_area_unknown"] = "Area {0}";
            _english["home_gate"] = "Gate";
            _english["home_shop"] = "Shop";
            _english["home_colosseum"] = "PvP Arena";
            _english["home_labo"] = "Labo";
            _english["home_events"] = "Events";
            _english["home_gifts"] = "Gifts";
            _english["home_info"] = "Info";
            _english["home_user_info"] = "Player Info";
            _english["home_option"] = "Options";
            _english["home_neuron_code"] = "Standard Duelists";
            _english["home_duelist_gauge"] = "Standard Duelists: {0} of {1}";
            _english["home_duelist_boost"] = "boost active";
            _english["home_duelist_boost_time"] = "boost active, {0}";
            _english["home_master_key_active"] = "Master Gate Key active";
            _english["home_duelist_items"] = "press for items";
            _english["home_character"] = "Character: {0}";
            _english["home_character_unknown"] = "Unknown character";
            _english["home_deck_select"] = "Select Deck";
            _english["home_deck_edit"] = "Edit Deck";
            _english["home_missions"] = "Missions";
            _english["home_missions_stage"] = "Missions: {0}";
            _english["home_duel_center"] = "Duel Center";
            _english["home_chara_selector"] = "Character: {0}";
            _english["home_chara_exp_up"] = "Level up {0}";
            _english["deck_panel"] = "Deck: {0}";
            _english["deck_panel_skill"] = "Deck: {0}, skill {1}";
            _english["deck_panel_empty"] = "Select deck";
            _english["deck_panel_warning"] = "deck is not valid";
            _english["alt_style_missions"] = "Alt Style Missions";
            _english["home_chara_deck"] = "{0}'s deck";
            _english["home_chara_change_series"] = "Change series";
            _english["home_chara_change_style"] = "Change style";
            _english["home_chara_style"] = "Style {0}";
            _english["home_chara_list"] = "Open character list";
            _english["home_chara_mission"] = "Character missions";
            _english["home_browse_all"] = "Browse all mode. Showing every UI element.";
            _english["home_curated"] = "Curated mode. Showing main destinations.";
            _english["home_shortcut"] = "Shortcut panel";
            _english["home_menu_settings"] = "Menu and settings";
            _english["home_character_button"] = "Open character panel";
            _english["home_duel_shortcut"] = "Quick duel";
            _english["home_series"] = "Change duel world";
            _english["home_map_object_gone"] = "{0} is not on the map right now";
            _english["home_map_object_failed"] = "The game did not respond to this. Press Space to refresh the list.";
            _english["home_series_failed"] = "The world list did not open";
            _english["home_series_option"] = "World: {0}";
            _english["home_series_cancel"] = "Cancel world change";
            _english["home_series_rush"] = "Rush Duel";
            _english["home_series_current"] = "current";
            _english["home_series_locked"] = "locked";
            _english["map_card_portal"] = "Card Portal";
            _english["map_alley_gomibako"] = "Trash";
            _english["map_event_panel"] = "Event";
            _english["map_treasure_chest"] = "Treasure Chest";

            // ===== SHORTCUT PANEL =====
            _english["shortcut_trader"] = "Card Trader";
            _english["shortcut_duelchallenge"] = "Duel Trials";
            _english["shortcut_traderEx"] = "Card Trader EX";
            _english["shortcut_replay"] = "Replay";
            _english["shortcut_cardlist"] = "Card List";
            _english["shortcut_cardchronicle"] = "Card Chronicle";
            _english["shortcut_skilllist"] = "Skill List";
            _english["shortcut_ranking"] = "Ranking";
            _english["shortcut_eve1004"] = "Event";

            // ===== DUEL: GENERAL =====
            _english["duel_started"] = "Duel started";
            _english["duel_ended"] = "Duel ended";
            _english["duel_result_screen_options"] = "{0}. Press Enter to continue, or up and down for more options";
            _english["duel_result_next"] = "OK";
            _english["duel_result_retry"] = "Retry the duel";
            _english["duel_result_save_replay"] = "Save replay";
            _english["duel_result_good"] = "Send a like";
            _english["duel_result_button"] = "Press Enter: {0}";
            _english["duel_result_screen"] = "{0}. Press Enter to continue";
            _english["duel_result_win"] = "You win";
            _english["duel_result_lose"] = "You lose";
            _english["duel_result_draw"] = "Draw";
            _english["duel_result_turns"] = "{0} turns";
            _english["duel_result_lp"] = "Your LP: {0}, Opponent LP: {1}";
            _english["duel_result_finisher"] = "Finished by {0}";
            _english["duel_not_in_duel"] = "Not in a duel";
            _english["duel_status"] = "Turn {0}, {1}. {2}. Your LP: {3}. Opponent LP: {4}";
            _english["duel_status_error"] = "Could not read duel status";

            // ===== RESULT PAGES AND MATCHMAKING =====
            _english["result_rewards"] = "Rewards: {0}";
            _english["result_next_reward"] = "Next reward at level {0}: {1}";
            _english["pvp_matching_opened"] = "Matchmaking. Escape to cancel, Tab for status.";
            _english["pvp_matching_elapsed"] = "Searching for {0} seconds";
            _english["pvp_matching_cancelling"] = "Cancelling";

            // ===== DUEL: TURNS AND PHASES =====
            _english["duel_turn"] = "Turn {0}. {1}";
            _english["duel_your_turn"] = "Your turn";
            _english["duel_opponent_turn"] = "Opponent's turn";
            _english["surrender_opening"] = "Surrender. Confirm in the dialog.";
            _english["surrender_unavailable"] = "You cannot surrender right now.";
            _english["surrender_error"] = "Surrender failed.";
            _english["duel_time_low"] = "{0} seconds remaining";
            _english["duel_abandon_warning"] = "Inactivity warning! Press Space to stay in the duel.";
            _english["duel_abandon_warning_timed"] = "Inactivity warning! Press Space within {0} seconds to stay in the duel.";
            _english["duel_abandon_cleared"] = "Inactivity warning cleared.";
            _english["duel_phase_draw"] = "Draw Phase";
            _english["duel_phase_standby"] = "Standby Phase";
            _english["duel_phase_main1"] = "Main Phase";
            _english["duel_phase_battle"] = "Battle Phase";
            _english["duel_phase_main2"] = "Main Phase 2";
            _english["duel_phase_end"] = "End Phase";
            _english["duel_phase_unknown"] = "Unknown Phase";
            _english["duel_phase_cutscene"] = "Cutscene";

            // ===== DUEL: LIFE POINTS =====
            _english["duel_you"] = "You";
            _english["duel_opponent"] = "Opponent";
            _english["duel_lp_damage"] = "{0} took {1} damage. LP: {2}";
            _english["duel_lp_recover"] = "{0} recovered {1} LP. LP: {2}";
            _english["duel_lp_update"] = "{0} LP: {1}";

            // ===== DUEL: CARD EVENTS =====
            _english["duel_a_card"] = "A card";
            _english["duel_a_monster"] = "A monster";
            // Own cards are named plainly, opposing ones are always marked
            _english["duel_subject_opponent"] = "Opponent's {0}";
            _english["duel_subject_opponent_unknown"] = "An opponent's card";
            _english["duel_summoned_mine"] = "{0} {1}";
            _english["duel_summoned_opponent"] = "Opponent {1} {0}";
            _english["duel_summon_normal"] = "summoned";
            _english["duel_summon_special"] = "special summoned";
            _english["duel_summon_fusion"] = "fusion summoned";
            _english["duel_summon_synchro"] = "synchro summoned";
            _english["duel_summon_ritual"] = "ritual summoned";
            _english["duel_summon_xyz"] = "Xyz summoned";
            _english["duel_summon_pendulum"] = "pendulum summoned";
            _english["duel_summon_link"] = "link summoned";
            _english["duel_summon_maximum"] = "maximum summoned";
            _english["duel_flip_summoned"] = "{0} flip summoned";
            _english["duel_card_set"] = "A card was set";
            _english["duel_set_named"] = "{0} set";
            _english["duel_opponent_set_monster"] = "Opponent set a monster";
            _english["duel_opponent_set_spell"] = "Opponent set a spell or trap";
            _english["duel_activated"] = "{0} activated";
            _english["duel_activated_opponent"] = "Opponent activated {0}";
            _english["duel_destroyed"] = "{0} destroyed";
            _english["duel_targeted"] = "{0} targeted";
            _english["duel_flipped"] = "{0} flipped face up";
            _english["duel_flipped_down"] = "{0} turned face down";
            _english["duel_drew_card"] = "Drew a card";
            _english["duel_drew_named"] = "Drew {0}";
            _english["duel_opponent_drew"] = "Opponent drew a card";
            _english["duel_opponent_drew_count"] = "Opponent drew {0} cards";
            _english["duel_move_added"] = "{0} added to hand";
            _english["duel_move_to_hand"] = "{0} returned to hand";
            _english["duel_move_to_deck"] = "{0} returned to deck";
            _english["duel_move_discarded"] = "{0} sent from hand to graveyard";
            _english["duel_move_deck_to_grave"] = "{0} sent from deck to graveyard";
            _english["duel_move_to_grave"] = "{0} sent to graveyard";
            _english["duel_move_tributed"] = "{0} tributed";
            _english["duel_move_banished"] = "{0} banished";
            _english["duel_move_banished_face_down"] = "{0} banished face-down";
            _english["duel_control_mine"] = "You take control of {0}";
            _english["duel_control_opponent"] = "Opponent takes control of {0}";
            _english["duel_coin_toss"] = "Coin toss: {0}";
            _english["duel_coin_heads"] = "heads";
            _english["duel_coin_tails"] = "tails";
            _english["duel_dice_mine"] = "You rolled {0}";
            _english["duel_dice_opponent"] = "Opponent rolled {0}";

            // ===== DUEL: ACTIONS =====
            _english["duel_your_move"] = "Your move";
            _english["duel_opponent_thinking"] = "Opponent is thinking";
            _english["duel_attack_declared"] = "{0} attacks";
            _english["duel_attack_direct"] = "{0} attacks directly";
            _english["duel_attack_target"] = "{0} attacks {1}";
            _english["duel_attack_face_down"] = "a face-down monster";
            _english["duel_command_available"] = "Select an action";
            _english["duel_dialog"] = "Duel prompt";
            _english["duel_select_card"] = "Select a card";
            _english["duel_chain_link"] = "Chain link {0}";
            _english["duel_chain_resolving"] = "Resolving chain link {0}";
            _english["duel_chain_resolving_named"] = "Resolving chain link {0}: {1}";

            // ===== DUEL: FIELD NAVIGATION =====
            _english["duel_nav_hint"] = "Press an arrow key or zone hotkey to start navigating";
            _english["duel_nav_closed"] = "Navigation closed";
            _english["duel_no_cards"] = "No cards on the field";
            _english["duel_zone_empty"] = "Zone is empty";
            _english["duel_zone_entered"] = "{0}, {1} cards";
            _english["duel_zone_hand"] = "Hand";
            _english["duel_zone_my_monsters"] = "Your monsters";
            _english["duel_zone_my_spells"] = "Your spells and traps";
            _english["duel_zone_my_grave"] = "Your graveyard";
            _english["duel_zone_my_extra"] = "Your extra deck";
            _english["duel_zone_opp_monsters"] = "Opponent monsters";
            _english["duel_zone_opp_spells"] = "Opponent spells and traps";
            _english["duel_zone_opp_grave"] = "Opponent graveyard";
            _english["duel_zone_opp_extra"] = "Opponent extra deck";
            _english["duel_zone_my_field_spell"] = "Your field spell";
            _english["duel_zone_opp_field_spell"] = "Opponent field spell";
            _english["duel_zone_my_banished"] = "Your banished";
            _english["duel_zone_opp_banished"] = "Opponent banished";
            _english["duel_zone_emz"] = "Extra monster zones";
            _english["duel_card_opponent_owned"] = "{0}, opponent's";
            _english["duel_position_changed"] = "Switched to {0}: {1}";
            _english["duel_position_changed_opponent"] = "Opponent switched to {0}: {1}";
            _english["duel_position_changed_generic"] = "Position changed: {0}";
            _english["duel_position_changed_opponent_generic"] = "Opponent changed position: {0}";
            _english["duel_lp_read"] = "Your LP: {0}. Opponent LP: {1}";
            _english["duel_empty_slot_named"] = "Slot {0}: Empty";
            _english["duel_grid_edge_top"] = "Top of field";
            _english["duel_grid_edge_bottom"] = "Bottom of field";
            _english["duel_card_position"] = "{2}, {0} of {1}";
            _english["duel_empty_slot"] = "Empty";
            _english["duel_face_up"] = "Face up";
            _english["duel_face_down"] = "Face down";
            _english["duel_face_down_card"] = "Face-down card";
            _english["duel_attack_position"] = "Attack position";
            _english["duel_defense_position"] = "Defense position";
            _english["duel_card_stats"] = "ATK {0}, DEF {1}";
            _english["duel_card_original_stats"] = "Original ATK {0}, DEF {1}";
            _english["duel_available_actions"] = "Actions: {0}";
            _english["duel_unknown_card"] = "Unknown card";
            _english["duel_card_read_error"] = "Could not read card";

            // ===== DUEL: FIELD SUMMARY =====
            _english["duel_field_summary"] = "Hand {0}. Your field: {1} monsters, {2} spells. Your grave {3}. Opponent: {4} monsters, {5} spells. Opponent grave {6}, hand {7}.";
            _english["duel_field_summary_banished"] = "Banished: yours {0}, opponent {1}.";
            _english["duel_field_summary_error"] = "Could not read field";

            // ===== DUEL: CARD ACTIONS =====
            _english["duel_no_card_selected"] = "No card selected";
            _english["duel_no_actions"] = "No actions available";
            _english["duel_opening_actions"] = "Actions: {0}";
            _english["duel_action_error"] = "Action failed";
            _english["duel_cmd_summon"] = "Summon";
            _english["duel_cmd_special_summon"] = "Special summon";
            _english["duel_cmd_set_monster"] = "Set monster";
            _english["duel_cmd_set"] = "Set";
            _english["duel_cmd_activate"] = "Activate";
            _english["duel_cmd_attack"] = "Attack";
            _english["duel_cmd_flip_summon"] = "Flip summon";
            _english["duel_cmd_to_attack"] = "Change to attack";
            _english["duel_cmd_to_defense"] = "Change to defense";
            _english["duel_cmd_pendulum"] = "Pendulum summon";
            _english["duel_cmd_select"] = "Select";
            _english["duel_cmd_unknown"] = "Action";

            // ===== DUEL: TARGET SELECTION =====
            _english["duel_select_target"] = "Select attack target";
            _english["duel_target_cancelled"] = "Attack cancelled";

            // ===== DUEL: CARD SELECTION (tribute, material, etc.) =====
            _english["duel_card_select_prompt"] = "{0}. {1} choices. Left right to navigate, Enter to select.";
            _english["duel_card_select_item"] = "{2}, {0} of {1}";
            _english["duel_card_selected"] = "Selected";
            _english["duel_card_picked"] = "Selected: {0}";
            _english["duel_card_select_cancelled"] = "Selection cancelled";

            // ===== DUEL: EMOTIONAL LIST (card list selection) =====
            _english["duel_emo_list_single"] = "Select a card. {0} choices. Left right to navigate, Enter to select.";
            _english["duel_emo_list_multi"] = "Select cards. {0} choices, pick up to {1}. Left right to navigate, Enter to toggle, Space to confirm.";
            _english["duel_emo_list_view"] = "Card list, {0} cards. Left right to review, Enter to choose a card to add, Space to continue.";
            _english["duel_emo_list_changed"] = "{0} cards";
            _english["duel_emo_list_confirmed"] = "Confirmed";
            _english["duel_emo_list_toggled"] = "{0} selected of {1}";
            _english["duel_emo_list_need_more"] = "Need at least {0} selected";
            _english["duel_emo_list_choose_action"] = "{0}. Choose an action. Up down to change, Enter to confirm, Escape to go back.";
            _english["duel_emo_list_command_item"] = "{0}, {1} of {2}";
            _english["duel_emo_list_command_done"] = "{0}: {1}";
            _english["duel_emo_list_back_to_cards"] = "Back to card list";
            _english["duel_action_cancelled"] = "Cancelled";
            _english["duel_cannot_cancel"] = "Cannot cancel";

            // ===== DUEL: BATTLE POSITION =====
            _english["duel_battle_position"] = "Choose position. Enter or 1 for Attack, 2 for Defense, Escape to cancel.";
            _english["duel_atk_position"] = "Attack position";
            _english["duel_def_position"] = "Defense position";

            // ===== DUEL: YES/NO DIALOG =====
            _english["duel_yesno_prompt"] = "{0} Enter for Yes, Escape for No.";
            _english["duel_yesno_generic"] = "Confirm? Enter for Yes, Escape for No.";
            _english["duel_yes"] = "Yes";
            _english["duel_no"] = "No";

            // ===== DUEL: SELECT-EFFECT DIALOG (multi-effect picker) =====
            _english["duel_effect_intro"] = "{0} Effect {1} of {2}. {3} Up and down to choose, Enter to confirm, Escape to cancel.";
            _english["duel_effect_item"] = "Effect {0} of {1}. {2}";
            _english["duel_effect_single"] = "{0} {1} Enter to confirm, Escape to cancel.";
            _english["duel_effect_confirmed"] = "Effect confirmed";
            _english["duel_effect_cancelled"] = "Cancelled";

            // ===== DUEL: MAXIMUM MONSTER, DECLARATION, SELECTION COUNTERS =====
            _english["duel_max_effect_intro"] = "{0} Left and right to choose, Enter to confirm, Escape to cancel.";
            _english["duel_max_effect_item"] = "{0}, {1} of {2}. {3}";
            _english["duel_max_effect_unavailable"] = "This effect cannot be used now.";
            _english["duel_declare_intro"] = "{0} Press F to search by name, or D for the cards in your deck.";
            _english["duel_declare_field"] = "Card name";
            _english["duel_declare_deck"] = "Cards in your deck";
            _english["duel_declare_no_results"] = "No cards found. Press F to search again.";
            _english["duel_ritual_level"] = "{0} Level total {1} of {2}.";
            _english["duel_ritual_atk"] = "{0} ATK total {1} of {2}.";

            // ===== DUEL: PHASE ADVANCEMENT =====
            _english["duel_advancing_phase"] = "Moving to {0}";
            _english["duel_cant_advance_phase"] = "Cannot advance phase";
            _english["duel_phase_error"] = "Phase change failed";

            // ===== DUEL: TUTORIAL =====
            _english["duel_tutorial_arrow"] = "Press Space to continue tutorial";
            _english["duel_tutorial_arrow_pointing"] = "Tutorial arrow active. Navigate to its target with arrow keys and press Enter, or press F11 if the target isn't reachable.";
            _english["tutorial_arrow_target_named"] = "Tutorial: press F11 to activate {0}, or navigate to it and press Enter";
            _english["tutorial_arrow_back"] = "Tutorial: navigate back to find the target button.";
            _english["tutorial_arrow_back_named"] = "Tutorial: press Escape to go back, then navigate to {0}.";

            // ===== DECK EDITOR =====
            _english["deck_edit_entered"] = "Deck editor. {0} in main deck, {1} in extra deck, {2} in collection. Tab to switch zones, Left right to browse cards.";
            _english["deck_zone"] = "{0}, {1} cards";
            _english["deck_zone_main_name"] = "Main deck";
            _english["deck_zone_extra_name"] = "Extra deck";
            _english["deck_zone_collection_name"] = "Collection";
            _english["deck_zone_empty"] = "No cards in this zone";
            _english["deck_card_position"] = "{2}, {0} of {1}";
            _english["deck_card_added"] = "{0} added to deck";
            _english["deck_card_added_zone_count"] = "{0} added. {1}: {2}";
            _english["deck_card_removed"] = "{0} removed from deck";
            _english["deck_card_removed_zone_count"] = "{0} removed. {1}: {2}";
            _english["deck_card_not_addible"] = "Cannot add {0}";
            _english["deck_card_not_addible_reason"] = "Cannot add {0}: {1}";
            _english["deck_card_in_deck"] = "{0} copies in deck";
            _english["deck_stats"] = "Main deck: {0} of {1}. Extra deck: {2} of {3}.";
            _english["deck_edit_owner"] = "This deck belongs to {0}.";
            _english["deck_chara_group"] = "{0}, deck group";
            _english["deck_slot_owner"] = "{0}: {1}";
            _english["deck_slot_empty"] = "Empty deck slot";
            _english["deck_slot_new"] = "New deck";
            _english["deck_structure_group"] = "Structure Decks";
            _english["deck_tag_chara_deck"] = "Character Deck";
            _english["deck_tag_in_use"] = "in use";
            _english["deck_tag_invalid"] = "can't be used in duels";
            _english["deck_tag_locked"] = "locked";
            _english["deck_tag_not_owned"] = "not owned";
            _english["card_kind_spell"] = "Spell";
            _english["card_kind_trap"] = "Trap";
            _english["deck_tag_favorite"] = "favorite";
            _english["deck_saved"] = "Deck saved";
            _english["deck_operation_error"] = "Operation failed";
            _english["deck_level"] = "Level";
            _english["deck_rank"] = "Rank";
            _english["deck_link"] = "Link";
            _english["deck_skill"] = "Skill: {0}. Press K to change.";
            _english["deck_no_skill"] = "No skill set. Press K to select.";
            _english["deck_use_deck_pressed"] = "Setting as your active deck";
            _english["deck_already_active"] = "Already your active deck";
            _english["deck_reason_full"] = "deck full, maximum {0}";
            _english["deck_reason_limit"] = "already have {0} copies";
            _english["deck_reason_no_copies"] = "no more copies available";
            _english["deck_reason_unknown"] = "not allowed";

            // ===== AUTO DECK BUILD =====
            _english["deck_auto_opening"] = "Opening auto deck build";
            _english["deck_auto_selected"] = "{0}, selected";
            _english["deck_auto_not_selected"] = "{0}, not selected";
            _english["deck_auto_unavailable"] = "{0}. {1}";
            _english["deck_auto_expanded"] = "{0}, expanded";
            _english["deck_auto_collapsed"] = "{0}, collapsed";
            _english["deck_auto_advanced"] = "Advanced options";
            _english["deck_auto_size"] = "Deck size: {0} cards, range {1} to {2}";

            // ===== DECK ACCESSORIES (sleeve / mat / ace card) =====
            _english["deck_edit_accessories_opening"] = "Opening deck accessories";
            _english["deck_copy_unavailable"] = "This deck can't be copied";

            // Text fields (TextEntry): typed with the mod, written on Enter
            _english["text_entry_start"] = "{0}, edit text. Type, then Enter to confirm, Escape to cancel.";
            _english["text_entry_start_value"] = "{0}, edit text, current text {1}. Type, then Enter to confirm, Escape to cancel, Backspace deletes.";
            _english["text_entry_cancelled"] = "Edit cancelled";
            _english["text_entry_deleted"] = "{0} deleted";
            _english["text_entry_full"] = "Maximum length reached";
            _english["text_entry_empty"] = "empty";
            _english["text_entry_space"] = "space";
            _english["text_entry_done"] = "Text set: {0}";
            _english["text_entry_done_empty"] = "Text cleared";
            _english["text_entry_failed"] = "Could not set the text";
            _english["dialog_field"] = "{0}, text field, {1}";

            // Card filter dialog and the deck editor's filter and sort list
            // Home events pane (HomeHandler.Events.cs)
            _english["home_events_pane"] = "Events: {0} items. Backspace returns to the map.";
            _english["home_events_closed"] = "Back to the map";
            _english["home_events_back"] = "Back to the map";
            _english["home_events_tab_badge"] = "{0}, {1} new";
            _english["home_events_kind_event"] = "Event";
            _english["home_events_kind_campaign"] = "Campaign";

            // Login card pick (LoginCardTurnHandler)
            _english["logincard_intro"] = "Pick a card: {0} face-down cards. Left and right to choose, Enter to turn it over.";
            _english["logincard_card"] = "Card {0} of {1}, face down";
            _english["logincard_turning"] = "Turning card {0}";
            _english["logincard_result"] = "{0}. Press Enter to continue.";

            // Pack opening (OpenPackHandler)
            _english["openpack_intro"] = "Pack opening. Enter taps the screen: opens the pack, then shows the next card. S skips to the list of all cards. V card details, L cards so far.";
            _english["openpack_card"] = "Card {0} of {1}: {2}";
            _english["openpack_new"] = "new";
            _english["openpack_done"] = "All cards revealed. Press Enter to continue.";
            _english["openpack_tap_no_effect"] = "Nothing happened. Press Enter again, or S to skip to the card list.";
            _english["openpack_no_card"] = "No card shown yet";
            _english["openpack_skipping"] = "Skipping to the card list";
            _english["openpack_revealed"] = "{0} cards: {1}";

            _english["selkira_placed"] = "{0}, place {1}";
            _english["selkira_unplaced"] = "{0}, not placed yet";
            _english["filter_item_checked"] = "{0}, checked";
            _english["filter_item_unchecked"] = "{0}, not checked";
            _english["filter_atk_min"] = "ATK minimum";
            _english["filter_atk_max"] = "ATK maximum";
            _english["filter_def_min"] = "DEF minimum";
            _english["filter_def_max"] = "DEF maximum";
            _english["filter_menu_open"] = "Filter and sort, F or Backspace to close. {0}";
            _english["filter_menu_closed"] = "Filter and sort closed";
            _english["filter_menu_detailed"] = "Detailed filter";
            _english["filter_menu_search"] = "Text search";
            _english["filter_menu_order_asc"] = "Order: ascending";
            _english["filter_menu_order_desc"] = "Order: descending";
            _english["filter_menu_clear"] = "Clear all filters";
            _english["filter_menu_clear_none"] = "Clear all filters, no filters set";
            _english["accessory_sleeve"] = "Card sleeve: {0}";
            _english["accessory_mat"] = "Game mat: {0}";
            _english["accessory_ace"] = "Ace card: {0}";
            _english["accessory_none"] = "none";
            _english["accessory_preview"] = "{0}, preview";
            _english["accessory_current"] = "{0}, current";
            _english["accessory_new"] = "{0}, new";
            _english["accessory_confirm_sleeve_toggle"] = "Apply card sleeve, checkbox {0}";
            _english["accessory_confirm_mat_toggle"] = "Apply game mat, checkbox {0}";
            _english["accessory_checked"] = "checked";
            _english["accessory_unchecked"] = "unchecked";
            _english["accessory_confirm_yes"] = "OK";
            _english["accessory_confirm_nochange"] = "Don't change";

            // ===== DUEL: EVENT LOG =====
            _english["duel_log_entry"] = "{2}, {0} of {1}";
            _english["duel_log_empty"] = "Event log is empty";
            _english["duel_log_opened"] = "Event log. {0} entries. Up down to browse, Escape to close.";
            _english["duel_log_closed"] = "Event log closed";

            // ===== SHOP =====
            _english["shop_entered"] = "Shop. {0}. {1}, {2} items. Tab to switch categories.";
            _english["shop_entered_empty"] = "Shop. {0}. Loading items.";
            _english["shop_category"] = "{0}, {1} items";
            _english["shop_item_position"] = "{2}, {0} of {1}";
            _english["shop_gems"] = "Gems";
            _english["shop_crystals"] = "Crystals";
            _english["shop_balance_unknown"] = "Balance unknown";
            _english["shop_bonus"] = "bonus";
            _english["shop_no_items"] = "No items in this category";
            _english["shop_unknown_item"] = "Unknown item";
            _english["shop_item_loading"] = "Loading";
            _english["shop_item_sold_out"] = "Sold out";
            _english["shop_item_sale"] = "On sale";
            _english["shop_item_sale_date"] = "Sale ends {0}";
            _english["shop_item_limit"] = "Limit: {0}";
            _english["shop_activate_error"] = "Could not activate item";
            _english["shop_card_pack"] = "Card Pack";
            _english["shop_remaining"] = "{0} remaining";
            _english["shop_packs_label"] = "packs";
            _english["shop_contains_cards"] = "{0} cards included";
            _english["shop_category_cards"] = "Card Packs";
            _english["shop_category_structure"] = "Structure Decks";
            _english["shop_category_etc"] = "Other Items";
            _english["shop_category_bundle"] = "Bundles";
            _english["shop_category_dpass"] = "Duel Pass";
            _english["shop_category_accessories"] = "Accessories";
            _english["shop_category_homebg"] = "Home Backgrounds";

            // ===== CARD CATALOG (CONVERSION) =====
            _english["catalog_entered"] = "Card catalog. Left right to browse, C for description, Tab for filters and menu, B to open batch conversion.";
            // Skill List (Duel Studio)
            _english["skill_list_intro"] = "Skill list, {0} skills. Up down to browse, V for characters, Enter for details, Tab for sort and filter.";
            _english["skill_list_count"] = "{0} skills";
            _english["skill_zone_menu"] = "Menu. Sort and filter. Tab to return to skills.";
            _english["skill_unknown"] = "Skill {0}";
            _english["skill_tag_speed"] = "Speed Duel";
            _english["skill_tag_rush"] = "Rush Duel";
            _english["skill_tag_both"] = "Speed and Rush Duel";
            _english["skill_owned"] = "owned";
            _english["skill_not_owned"] = "not owned";
            _english["skill_charas"] = "used by {0}";
            _english["skill_charas_none"] = "no character";
            _english["skill_open_failed"] = "Could not open the skill details";
            _english["catalog_zone_menu"] = "Menu. Filters, sort and search. Tab to return to cards.";
            _english["catalog_card_count"] = "{0} cards in catalog";
            _english["catalog_no_cards"] = "No cards in catalog";
            _english["chronicle_empty_slot"] = "Empty slot {0}";
            _english["chronicle_add_slots"] = "Add storage slots";
            _english["chronicle_slot_count"] = "{0} of {1} storage slots used";
            _english["chronicle_add_failed"] = "Could not open the add slots dialog";
            _english["catalog_own_count"] = "you have {0}";
            _english["catalog_convertible"] = "can be converted";
            _english["catalog_not_convertible"] = "not convertible";
            _english["catalog_detail_mode"] = "{0}: waiting for conversion info. Tab to re-read, Escape to cancel.";
            _english["catalog_detail_ready"] = "Ready to convert. Press Enter to confirm.";
            _english["catalog_detail_not_available"] = "Individual conversion not available for this card. Use B for batch conversion.";
            _english["catalog_detail_not_convertible"] = "{0}: not convertible. Escape to go back.";
            _english["catalog_converting"] = "Converting card";
            _english["catalog_converting_not_ready"] = "Conversion not ready yet, try again in a moment.";
            _english["catalog_not_convertible_card"] = "This card cannot be converted.";
            _english["catalog_changecard_pending"] = "Selecting a card here isn't supported yet.";
            _english["catalog_selectable"] = "can be used";
            _english["catalog_not_selectable"] = "cannot be used";
            _english["catalog_card_selected"] = "Selected {0}";
            _english["catalog_card_not_selectable"] = "This card can't be used here.";
            _english["catalog_process_selected"] = "Selected {0}. Press Enter again to confirm.";
            _english["catalog_process_confirming"] = "Confirming.";
            _english["catalog_trade_confirm_opening"] = "Opening exchange confirmation for {0}.";
            _english["catalog_batch_convert"] = "Opening batch conversion";
            _english["catalog_batch_not_available"] = "Batch convert not available";

            // ===== TICKET EXCHANGE =====
            _english["screen_ticket_exchange"] = "Ticket Exchange";
            _english["ticket_entered"] = "Ticket Exchange. {0} cards available. Left right to browse, Enter to select.";
            _english["ticket_trader_entered"] = "Card Trader list. {0} cards available. Left right to browse, Enter to select, Space to confirm.";
            _english["ticket_trader_regular_entered"] = "Regular Inventory. {0} cards available. Left right to browse, F filter, Control F search, Enter to select, Space to confirm.";
            _english["ticket_trader_glossy_entered"] = "Upgrade to Glossy. {0} cards available. Left right to browse, Enter to select, Space to confirm.";
            _english["ticket_trader_prismatic_entered"] = "Upgrade to Prismatic. {0} cards available. Left right to browse, Enter to select, Space to confirm.";
            _english["ticket_boxchip_entered"] = "BOX Chip Exchange. {0} cards available. Left right to browse, F filter, Control F search, Enter to select, Space to confirm.";
            _english["ticket_respectorb_entered"] = "Respect Orb Exchange. {0} cards available. Left right to browse, F filter, Control F search, Enter to select, Space to confirm.";
            _english["ticket_filter_count"] = "{0} cards";
            _english["ticket_card_position"] = "{2}, {0} of {1}";
            _english["ticket_count"] = "{0} tickets remaining";
            _english["ticket_no_cards"] = "No cards available for exchange";
            _english["ticket_selected"] = "{0} selected";
            _english["ticket_selected_cannot_confirm"] = "{0} selected, not enough materials to trade";
            _english["ticket_deselected"] = "{0} deselected";
            _english["ticket_select_same"] = "{0} is already selected. Press Space to confirm.";
            _english["ticket_select_limit"] = "Selection limit reached. Press Space to confirm.";
            _english["ticket_select_cost_short"] = "Not enough materials to trade for {0}.";
            _english["ticket_select_poss_limit"] = "You already own the maximum copies of {0}.";
            _english["ticket_exchange_confirm"] = "Exchange confirmed";
            _english["ticket_activate_error"] = "Could not complete exchange";
            _english["ticket_nothing_to_exchange"] = "Nothing to confirm yet. Select a card first.";
            _english["ticket_cannot_confirm_selected"] = "Cannot confirm exchange. You may not have enough materials for the selected card.";
        }

        #endregion
    }
}
